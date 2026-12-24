using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AutoLabel.Desktop.Services
{
    public sealed class ShellAssociationResult
    {
        public bool Succeeded { get; init; }
        public bool ThumbnailHandlerRegistered { get; init; }
        public string Message { get; init; } = string.Empty;
    }

    /// <summary>
    /// 当前用户级（HKCU\Software\Classes，免管理员权限）.albl 文件关联与缩略图 COM 扩展注册服务（T2.23-c / REQ-SHL-01 / REQ-SHL-04）。
    /// </summary>
    public static class WindowsShellAssociationService
    {
        public const string DefaultClassesRootSubKey = @"Software\Classes";
        public const string FileExtension = ".albl";
        public const string ProgId = "AutoLabel.Template";
        public const string FriendlyTypeName = "AutoLabel 标签模板";
        public const string ContentType = "application/vnd.autolabel.template";
        public const string ThumbnailHandlerShellExGuid = "{e357fccd-a995-4576-b01f-234630154e96}";
        public const string ThumbnailProviderClsid = "{8B4F2C1E-7A3D-4E91-9C65-2F1A8D3E4B70}";
        public const string ThumbnailProviderDisplayName = "AutoLabel .albl Thumbnail Provider";
        public const string ShellExtDllFileName = "AutoLabel.ShellExt.dll";
        public const string TemplateFileIconFileName = "AutoLabelTemplate.ico";

        private const uint SHCNE_ASSOCCHANGED = 0x08000000;
        private const uint SHCNF_IDLIST = 0x0000;

        [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = false)]
        private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static string ResolveDefaultExecutablePath()
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) &&
                processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(processPath);
            }

            return Path.Combine(AppContext.BaseDirectory, "AutoLabel.Desktop.exe");
        }

        public static string? ResolveDefaultShellExtDllPath(string? executablePath = null)
        {
            var baseDir = !string.IsNullOrWhiteSpace(executablePath)
                ? Path.GetDirectoryName(Path.GetFullPath(executablePath))
                : AppContext.BaseDirectory;

            if (string.IsNullOrWhiteSpace(baseDir))
            {
                return null;
            }

            var candidate = Path.Combine(baseDir, ShellExtDllFileName);
            return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
        }

        public static string? ResolveDefaultTemplateIconPath(string? executablePath = null)
        {
            var baseDir = !string.IsNullOrWhiteSpace(executablePath)
                ? Path.GetDirectoryName(Path.GetFullPath(executablePath))
                : AppContext.BaseDirectory;

            if (string.IsNullOrWhiteSpace(baseDir))
            {
                return null;
            }

            var candidate = Path.Combine(baseDir, TemplateFileIconFileName);
            return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
        }

        public static ShellAssociationResult RegisterCurrentUser(
            string? executablePath = null,
            string? shellExtDllPath = null,
            string classesRootSubKey = DefaultClassesRootSubKey,
            bool notifyShell = true,
            string? templateIconPath = null)
        {
            if (string.IsNullOrWhiteSpace(classesRootSubKey))
            {
                return new ShellAssociationResult
                {
                    Succeeded = false,
                    Message = "注册表根路径无效。"
                };
            }

            var resolvedExe = string.IsNullOrWhiteSpace(executablePath)
                ? ResolveDefaultExecutablePath()
                : Path.GetFullPath(executablePath);

            if (string.IsNullOrWhiteSpace(resolvedExe))
            {
                return new ShellAssociationResult
                {
                    Succeeded = false,
                    Message = "无法定位 AutoLabel.Desktop 可执行文件路径。"
                };
            }

            var resolvedDll = !string.IsNullOrWhiteSpace(shellExtDllPath)
                ? Path.GetFullPath(shellExtDllPath)
                : ResolveDefaultShellExtDllPath(resolvedExe);
            var hasDll = !string.IsNullOrWhiteSpace(resolvedDll) && File.Exists(resolvedDll);

            var resolvedIcon = !string.IsNullOrWhiteSpace(templateIconPath)
                ? Path.GetFullPath(templateIconPath)
                : ResolveDefaultTemplateIconPath(resolvedExe);
            var defaultIconValue = !string.IsNullOrWhiteSpace(resolvedIcon) && File.Exists(resolvedIcon)
                ? $"\"{resolvedIcon}\",0"
                : $"\"{resolvedExe}\",0";

            try
            {
                using var classesRoot = Registry.CurrentUser.CreateSubKey(classesRootSubKey, writable: true);
                if (classesRoot == null)
                {
                    return new ShellAssociationResult
                    {
                        Succeeded = false,
                        Message = "无法写入当前用户注册表键。"
                    };
                }

                // 1. .albl 扩展名关联
                using (var extKey = classesRoot.CreateSubKey(FileExtension, writable: true))
                {
                    extKey.SetValue(null, ProgId, RegistryValueKind.String);
                    extKey.SetValue("Content Type", ContentType, RegistryValueKind.String);
                    extKey.SetValue("PerceivedType", "document", RegistryValueKind.String);

                    using (var openWith = extKey.CreateSubKey("OpenWithProgids", writable: true))
                    {
                        openWith.SetValue(ProgId, string.Empty, RegistryValueKind.String);
                    }

                    if (hasDll)
                    {
                        using var shellExKey = extKey.CreateSubKey($@"ShellEx\{ThumbnailHandlerShellExGuid}", writable: true);
                        shellExKey.SetValue(null, ThumbnailProviderClsid, RegistryValueKind.String);
                    }
                    else
                    {
                        TryDeleteSubKeyIfOwned(extKey, $@"ShellEx\{ThumbnailHandlerShellExGuid}", ThumbnailProviderClsid);
                    }
                }

                // 2. ProgID（图标与双击打开命令）
                using (var progKey = classesRoot.CreateSubKey(ProgId, writable: true))
                {
                    progKey.SetValue(null, FriendlyTypeName, RegistryValueKind.String);
                    progKey.SetValue("FriendlyTypeName", FriendlyTypeName, RegistryValueKind.String);

                    using (var iconKey = progKey.CreateSubKey("DefaultIcon", writable: true))
                    {
                        iconKey.SetValue(null, defaultIconValue, RegistryValueKind.String);
                    }

                    using (var cmdKey = progKey.CreateSubKey(@"shell\open\command", writable: true))
                    {
                        cmdKey.SetValue(null, $"\"{resolvedExe}\" \"%1\"", RegistryValueKind.String);
                    }
                }

                // 3. 原生 COM 缩略图扩展 CLSID（InprocServer32）
                if (hasDll && resolvedDll != null)
                {
                    using var clsidKey = classesRoot.CreateSubKey($@"CLSID\{ThumbnailProviderClsid}", writable: true);
                    clsidKey.SetValue(null, ThumbnailProviderDisplayName, RegistryValueKind.String);

                    using var inprocKey = clsidKey.CreateSubKey("InprocServer32", writable: true);
                    inprocKey.SetValue(null, resolvedDll, RegistryValueKind.String);
                    inprocKey.SetValue("ThreadingModel", "Apartment", RegistryValueKind.String);
                }
                else
                {
                    classesRoot.DeleteSubKeyTree($@"CLSID\{ThumbnailProviderClsid}", throwOnMissingSubKey: false);
                }

                if (notifyShell)
                {
                    NotifyShellAssociationChanged();
                }

                return new ShellAssociationResult
                {
                    Succeeded = true,
                    ThumbnailHandlerRegistered = hasDll,
                    Message = hasDll
                        ? "已完成 .albl 文件关联与资源管理器缩略图扩展注册（当前用户）。"
                        : "已完成 .albl 文件关联注册（当前用户）；未检测到缩略图扩展组件，资源管理器将显示 .albl 图标。"
                };
            }
            catch
            {
                return new ShellAssociationResult
                {
                    Succeeded = false,
                    ThumbnailHandlerRegistered = false,
                    Message = "注册 .albl 文件关联失败，请检查当前用户注册表权限。"
                };
            }
        }

        public static ShellAssociationResult UnregisterCurrentUser(
            string classesRootSubKey = DefaultClassesRootSubKey,
            bool notifyShell = true)
        {
            if (string.IsNullOrWhiteSpace(classesRootSubKey))
            {
                return new ShellAssociationResult
                {
                    Succeeded = false,
                    Message = "注册表根路径无效。"
                };
            }

            try
            {
                using var classesRoot = Registry.CurrentUser.OpenSubKey(classesRootSubKey, writable: true);
                if (classesRoot != null)
                {
                    using (var extKey = classesRoot.OpenSubKey(FileExtension, writable: true))
                    {
                        if (extKey != null)
                        {
                            var currentDefault = extKey.GetValue(null) as string;
                            var isOwnedByAutoLabel = string.Equals(currentDefault, ProgId, StringComparison.OrdinalIgnoreCase);
                            var hasThirdPartyOwner = !string.IsNullOrWhiteSpace(currentDefault) && !isOwnedByAutoLabel;

                            if (isOwnedByAutoLabel)
                            {
                                extKey.DeleteValue(string.Empty, throwOnMissingValue: false);
                            }

                            if (!hasThirdPartyOwner)
                            {
                                var currentContentType = extKey.GetValue("Content Type") as string;
                                if (string.Equals(currentContentType, ContentType, StringComparison.OrdinalIgnoreCase))
                                {
                                    extKey.DeleteValue("Content Type", throwOnMissingValue: false);
                                }

                                var currentPerceivedType = extKey.GetValue("PerceivedType") as string;
                                if (string.Equals(currentPerceivedType, "document", StringComparison.OrdinalIgnoreCase))
                                {
                                    extKey.DeleteValue("PerceivedType", throwOnMissingValue: false);
                                }
                            }

                            using (var openWith = extKey.OpenSubKey("OpenWithProgids", writable: true))
                            {
                                openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
                            }

                            TryDeleteSubKeyIfOwned(extKey, $@"ShellEx\{ThumbnailHandlerShellExGuid}", ThumbnailProviderClsid);
                            TryDeleteIfEmpty(extKey, "OpenWithProgids");
                            TryDeleteIfEmpty(extKey, "ShellEx");
                        }
                    }

                    TryDeleteIfEmpty(classesRoot, FileExtension);
                    classesRoot.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
                    classesRoot.DeleteSubKeyTree($@"CLSID\{ThumbnailProviderClsid}", throwOnMissingSubKey: false);
                }

                if (notifyShell)
                {
                    NotifyShellAssociationChanged();
                }

                return new ShellAssociationResult
                {
                    Succeeded = true,
                    ThumbnailHandlerRegistered = false,
                    Message = "已取消当前用户的 .albl 文件关联与缩略图扩展注册。"
                };
            }
            catch
            {
                return new ShellAssociationResult
                {
                    Succeeded = false,
                    ThumbnailHandlerRegistered = false,
                    Message = "取消 .albl 文件关联失败，请检查当前用户注册表权限。"
                };
            }
        }

        public static void NotifyShellAssociationChanged()
        {
            try
            {
                SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
            }
            catch
            {
                // Best-effort shell notification
            }
        }

        private static void TryDeleteSubKeyIfOwned(RegistryKey parent, string subKeyPath, string expectedDefaultValue)
        {
            using var sub = parent.OpenSubKey(subKeyPath, writable: false);
            if (sub == null)
            {
                return;
            }

            var currentValue = sub.GetValue(null) as string;
            if (string.Equals(currentValue, expectedDefaultValue, StringComparison.OrdinalIgnoreCase))
            {
                parent.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
            }
        }

        private static void TryDeleteIfEmpty(RegistryKey parent, string subKeyName)
        {
            using var sub = parent.OpenSubKey(subKeyName, writable: false);
            if (sub != null && sub.SubKeyCount == 0 && sub.ValueCount == 0)
            {
                parent.DeleteSubKey(subKeyName, throwOnMissingSubKey: false);
            }
        }
    }
}
