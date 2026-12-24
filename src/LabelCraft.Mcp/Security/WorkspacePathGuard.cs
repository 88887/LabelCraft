using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using LabelCraft.Core.Errors;
using Microsoft.Win32.SafeHandles;

namespace LabelCraft.Mcp.Security
{
    public interface IWorkspacePathGuard
    {
        bool IsConfigured { get; }
        string? CanonicalRoot { get; }
        string ResolveAndValidatePath(string? requestedPath, bool requireExistingFile = false);
        FileStream OpenVerifiedReadOnlySource(string? requestedPath, out string verifiedCanonicalPath);
    }

    /// <summary>
    /// Enforces workspace root whitelist, local fixed NTFS requirement, canonical long path resolution,
    /// reparse-point / symlink rejection, sibling-prefix bypass protection, and hard-link rejection (REQ-MCP-04, §2.2).
    /// </summary>
    public sealed class WorkspacePathGuard : IWorkspacePathGuard
    {
        private readonly string? _canonicalRoot;
        private readonly string? _canonicalRootWithSeparator;
        private readonly LabelCraftErrorCode _initErrorCode;
        private readonly string _initErrorMessage;

        public WorkspacePathGuard(string? workspaceRoot)
        {
            if (string.IsNullOrWhiteSpace(workspaceRoot))
            {
                _initErrorCode = LabelCraftErrorCode.InvalidArgument;
                _initErrorMessage = "未配置工作区根目录，已拒绝文件操作（请通过 --workspace-root 或 LABELCRAFT_MCP_ROOT 指定本机固定 NTFS 目录）。";
                return;
            }

            try
            {
                var trimmed = workspaceRoot!.Trim();
                ValidateRawPathSyntax(trimmed, isRoot: true);

                var fullRoot = Path.GetFullPath(trimmed);
                if (!Directory.Exists(fullRoot))
                {
                    _initErrorCode = LabelCraftErrorCode.InvalidArgument;
                    _initErrorMessage = "工作区根目录不存在或不可访问，已拒绝文件操作。";
                    return;
                }

                ValidateNoReparsePointsInChain(fullRoot);
                ValidateLocalFixedNtfs(fullRoot);

                var canonical = ResolveLongPath(fullRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (canonical.Length == 2 && canonical[1] == ':')
                {
                    canonical += Path.DirectorySeparatorChar;
                }

                _canonicalRoot = canonical;
                _canonicalRootWithSeparator = canonical.EndsWith(Path.DirectorySeparatorChar)
                    ? canonical
                    : canonical + Path.DirectorySeparatorChar;
                _initErrorCode = LabelCraftErrorCode.None;
                _initErrorMessage = string.Empty;
            }
            catch (LabelCraftException ex)
            {
                _initErrorCode = ex.ErrorCode;
                _initErrorMessage = McpErrorSanitizer.SanitizeMessage(ex.Message, "工作区根目录配置非法，已拒绝文件操作。");
            }
            catch
            {
                _initErrorCode = LabelCraftErrorCode.InvalidArgument;
                _initErrorMessage = "工作区根目录配置非法，已拒绝文件操作。";
            }
        }

        public bool IsConfigured => !string.IsNullOrEmpty(_canonicalRootWithSeparator);

        public string? CanonicalRoot => _canonicalRoot;

        public string? InitErrorMessage => IsConfigured ? null : _initErrorMessage;

        public string ResolveAndValidatePath(string? requestedPath, bool requireExistingFile = false)
        {
            if (!IsConfigured || _canonicalRoot == null || _canonicalRootWithSeparator == null)
            {
                throw new LabelCraftException(_initErrorCode, _initErrorMessage);
            }

            if (string.IsNullOrWhiteSpace(requestedPath))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "模板路径不能为空。");
            }

            var trimmed = requestedPath!.Trim();
            ValidateRawPathSyntax(trimmed, isRoot: false);

            string combined;
            try
            {
                combined = Path.IsPathRooted(trimmed)
                    ? Path.GetFullPath(trimmed)
                    : Path.GetFullPath(Path.Combine(_canonicalRoot, trimmed));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "模板路径格式非法。");
            }

            if (combined.StartsWith(@"\\", StringComparison.Ordinal))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "拒绝访问网络共享或扩展设备路径。");
            }

            // Re-validate root itself in case root was replaced with a symlink after startup.
            if (!Directory.Exists(_canonicalRoot))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "工作区根目录不存在或不可访问。");
            }
            ValidateNoReparsePointsInChain(_canonicalRoot);

            // Validate no reparse points on any existing component of the target path BEFORE canonicalizing or accessing.
            ValidateNoReparsePointsInChain(combined);

            var canonicalCandidate = ResolveLongPathWithNonExistentTail(combined);
            ValidateNoReparsePointsInChain(canonicalCandidate);

            if (string.Equals(
                    canonicalCandidate.TrimEnd(Path.DirectorySeparatorChar),
                    _canonicalRoot.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase) ||
                !canonicalCandidate.StartsWith(_canonicalRootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "目标路径超出允许的工作区根目录范围，已拒绝访问。");
            }

            ValidateLocalFixedNtfs(canonicalCandidate);

            if (Directory.Exists(canonicalCandidate))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "目标路径指向目录而非模板文件。");
            }

            if (File.Exists(canonicalCandidate))
            {
                ValidateNotHardLinked(canonicalCandidate);
            }
            else if (requireExistingFile)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateNotFound,
                    "模板文件不存在或无法访问。");
            }

            return canonicalCandidate;
        }

        /// <summary>
        /// Opens an existing source file in handle-bound read-only mode (GENERIC_READ, FILE_SHARE_READ only —
        /// excluding FILE_SHARE_WRITE and FILE_SHARE_DELETE — with FILE_FLAG_OPEN_REPARSE_POINT),
        /// then validates on the opened handle itself that it is a regular non-reparse file with NumberOfLinks <= 1
        /// whose final normalized path remains strictly inside the canonical NTFS workspace root.
        /// Eliminates the post-validation TOCTOU window between path verification and file read.
        /// </summary>
        public FileStream OpenVerifiedReadOnlySource(string? requestedPath, out string verifiedCanonicalPath)
        {
            var safePath = ResolveAndValidatePath(requestedPath, requireExistingFile: true);
            if (_canonicalRoot == null || _canonicalRootWithSeparator == null)
            {
                throw new LabelCraftException(_initErrorCode, _initErrorMessage);
            }

            var handle = CreateFileW(
                safePath,
                GENERIC_READ,
                FILE_SHARE_READ,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                var err = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateNotFound,
                        "模板文件不存在或无法访问。");
                }

                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法以只读受保护方式打开源文件，已拒绝访问。");
            }

            try
            {
                if (!GetFileInformationByHandle(handle, out var info))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "无法确认已打开源文件的属性与硬链接状态，已拒绝访问。");
                }

                if ((info.FileAttributes & (uint)FileAttributes.Directory) != 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "目标路径指向目录而非文件。");
                }

                if ((info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "拒绝访问符号链接或重解析点文件。");
                }

                if (info.NumberOfLinks > 1)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "拒绝访问存在多个硬链接的源文件。");
                }

                var finalPath = ResolveFinalPathByHandle(handle);

                // Re-verify root and final path chain for reparse points, whitelist membership, and fixed NTFS.
                if (!Directory.Exists(_canonicalRoot))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "工作区根目录不存在或不可访问。");
                }
                ValidateNoReparsePointsInChain(_canonicalRoot);
                ValidateNoReparsePointsInChain(finalPath);

                if (string.Equals(
                        finalPath.TrimEnd(Path.DirectorySeparatorChar),
                        _canonicalRoot.TrimEnd(Path.DirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase) ||
                    !finalPath.StartsWith(_canonicalRootWithSeparator, StringComparison.OrdinalIgnoreCase))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "已打开源文件的最终路径超出允许的工作区根目录范围，已拒绝访问。");
                }

                ValidateLocalFixedNtfs(finalPath);

                verifiedCanonicalPath = finalPath;
                return new FileStream(handle, FileAccess.Read);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private static string ResolveFinalPathByHandle(SafeFileHandle handle)
        {
            var sb = new StringBuilder(512);
            var len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
            if (len == 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法确认已打开源文件的最终规范路径，已拒绝访问。");
            }

            if (len >= sb.Capacity)
            {
                sb.EnsureCapacity((int)len + 2);
                len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
                if (len == 0 || len >= sb.Capacity)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "无法确认已打开源文件的最终规范路径，已拒绝访问。");
                }
            }

            var raw = sb.ToString(0, (int)len);
            if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "拒绝访问网络共享或非本机驱动器卷路径。");
            }

            if (raw.StartsWith(@"\\?\", StringComparison.Ordinal) &&
                raw.Length >= 6 &&
                char.IsLetter(raw[4]) &&
                raw[5] == ':')
            {
                raw = raw.Substring(4);
            }

            return Path.GetFullPath(raw);
        }

        private static void ValidateRawPathSyntax(string path, bool isRoot)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    isRoot ? "工作区根目录不支持 UNC 或扩展设备路径。" : "模板路径不支持 UNC 或扩展设备路径。");
            }

            for (var i = 0; i < path.Length; i++)
            {
                var ch = path[i];
                if (char.IsControl(ch) || ch == '\0')
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "路径包含非法控制字符。");
                }
            }

            // Reject drive-relative paths like "C:foo.albl" (missing directory separator after ':')
            // and NTFS alternate data streams like "file.albl:stream".
            var firstColon = path.IndexOf(':');
            if (firstColon >= 0)
            {
                if (firstColon != 1 || !char.IsLetter(path[0]))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "路径包含非法的冒号或备用数据流语法。");
                }

                if (path.IndexOf(':', firstColon + 1) >= 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "路径包含非法的备用数据流语法。");
                }

                if (path.Length < 3 || (path[2] != '\\' && path[2] != '/'))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.InvalidArgument,
                        "不支持驱动器相对路径，请使用工作区相对路径或完整路径。");
                }
            }

            var invalidPathChars = Path.GetInvalidPathChars();
            if (path.IndexOfAny(invalidPathChars) >= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "路径包含非法字符。");
            }
        }

        private static void ValidateNoReparsePointsInChain(string fullPath)
        {
            var current = fullPath;
            while (!string.IsNullOrEmpty(current))
            {
                var attrs = GetFileAttributesW(current);
                if (attrs != INVALID_FILE_ATTRIBUTES)
                {
                    if ((attrs & (uint)FileAttributes.ReparsePoint) != 0)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.InvalidArgument,
                            "拒绝访问包含符号链接、目录联接或重解析点的路径。");
                    }
                }
                else
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != ERROR_FILE_NOT_FOUND && err != ERROR_PATH_NOT_FOUND)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            "无法校验目标路径属性，已拒绝访问。");
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                {
                    break;
                }
                current = parent;
            }
        }

        private static void ValidateLocalFixedNtfs(string fullPath)
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "仅支持本机固定磁盘 NTFS 工作区路径。");
            }

            try
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed ||
                    !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        "仅支持本机固定磁盘 NTFS 工作区路径，已拒绝非固定磁盘或非 NTFS 路径。");
                }
            }
            catch (LabelCraftException)
            {
                throw;
            }
            catch
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法确认目标磁盘类型与文件系统，已拒绝访问。");
            }
        }

        private static void ValidateNotHardLinked(string filePath)
        {
            using var handle = CreateFileW(
                filePath,
                FILE_READ_ATTRIBUTES,
                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法校验模板文件链接状态，已拒绝访问。");
            }

            if (!GetFileInformationByHandle(handle, out var info))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "无法确认模板文件硬链接数量，已拒绝访问。");
            }

            if ((info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.InvalidArgument,
                    "拒绝访问符号链接或重解析点文件。");
            }

            if (info.NumberOfLinks > 1)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialStateWriteFailed,
                    "拒绝访问存在多个硬链接的模板文件。");
            }
        }

        private static string ResolveLongPathWithNonExistentTail(string fullPath)
        {
            var existing = fullPath;
            var tailSegments = new System.Collections.Generic.Stack<string>();

            while (!string.IsNullOrEmpty(existing) && !File.Exists(existing) && !Directory.Exists(existing))
            {
                var fileName = Path.GetFileName(existing);
                var parent = Path.GetDirectoryName(existing);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, existing, StringComparison.Ordinal))
                {
                    break;
                }

                if (!string.IsNullOrEmpty(fileName))
                {
                    tailSegments.Push(fileName);
                }
                existing = parent;
            }

            var resolved = File.Exists(existing) || Directory.Exists(existing)
                ? ResolveLongPath(existing)
                : existing;

            while (tailSegments.Count > 0)
            {
                resolved = Path.Combine(resolved, tailSegments.Pop());
            }

            return Path.GetFullPath(resolved);
        }

        private static string ResolveLongPath(string existingPath)
        {
            var capacity = Math.Max(260, existingPath.Length + 64);
            var sb = new StringBuilder(capacity);
            var len = GetLongPathNameW(existingPath, sb, sb.Capacity);
            if (len > sb.Capacity)
            {
                sb.EnsureCapacity((int)len + 1);
                len = GetLongPathNameW(existingPath, sb, sb.Capacity);
            }

            return len > 0 ? sb.ToString(0, (int)len) : existingPath;
        }

        private const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
        private const int ERROR_FILE_NOT_FOUND = 2;
        private const int ERROR_PATH_NOT_FOUND = 3;
        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_READ_ATTRIBUTES = 0x0080;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint FILE_SHARE_DELETE = 0x00000004;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        private const uint FILE_NAME_NORMALIZED = 0x0;
        private const uint VOLUME_NAME_DOS = 0x0;

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public FILETIME CreationTime;
            public FILETIME LastAccessTime;
            public FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathNameW(string lpszShortPath, StringBuilder lpszLongPath, int cchBuffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(
            SafeFileHandle hFile,
            out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);
    }
}
