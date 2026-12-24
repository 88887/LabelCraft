using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Configuration
{
    public sealed class ComponentVersionEntry
    {
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
    }

    /// <summary>
    /// Centralized software & component version metadata read from compiled assembly attributes
    /// (single source of truth: Directory.Build.props).
    /// </summary>
    public sealed class AppVersionSnapshot
    {
        public string ProductName { get; set; } = "LabelCraft";
        public string DisplayVersion { get; set; } = "0.8.0.0";
        public string FileVersion { get; set; } = "0.8.0.0";
        public string AssemblyVersion { get; set; } = "0.8.0.0";
        public int TemplateSchemaVersion { get; set; } = TemplateManifest.MaxSupportedSchemaVersion;
        public string FrameworkDescription { get; set; } = string.Empty;
        public string OsDescription { get; set; } = string.Empty;
        public string ProcessArchitecture { get; set; } = string.Empty;
        public List<ComponentVersionEntry> Components { get; set; } = new List<ComponentVersionEntry>();

        public string ShortTag => DisplayVersion;

        public string ToClipboardSummary()
        {
            var lines = new List<string>
            {
                $"{ProductName} {ShortTag}",
                $"文件版本: {FileVersion}",
                $"程序集版本: {AssemblyVersion}",
                $"模板格式版本: .albl Schema v{TemplateSchemaVersion}",
                $"运行环境: {FrameworkDescription} ({ProcessArchitecture})",
                $"操作系统: {OsDescription}",
                "组件版本:"
            };

            foreach (var c in Components)
            {
                lines.Add($"  - {c.Name}: {c.Version}");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    public static class AppVersionInfo
    {
        public static AppVersionSnapshot GetSnapshot(Assembly? entryAssembly = null, IEnumerable<Assembly>? componentAssemblies = null)
        {
            var primary = entryAssembly ?? Assembly.GetEntryAssembly() ?? typeof(AppVersionInfo).Assembly;
            var product = primary.GetCustomAttribute<AssemblyProductAttribute>()?.Product;
            if (string.IsNullOrWhiteSpace(product))
            {
                product = "LabelCraft";
            }

            var displayVersion = ReadDisplayVersion(primary);
            var fallbackFourPart = NormalizeFourPartVersion(displayVersion);
            var fileVersion = primary.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? fallbackFourPart;
            var assemblyVersion = primary.GetName().Version?.ToString() ?? fallbackFourPart;

            var snapshot = new AppVersionSnapshot
            {
                ProductName = product!,
                DisplayVersion = displayVersion,
                FileVersion = fileVersion,
                AssemblyVersion = assemblyVersion,
                TemplateSchemaVersion = TemplateManifest.MaxSupportedSchemaVersion,
                FrameworkDescription = RuntimeInformation.FrameworkDescription,
                OsDescription = RuntimeInformation.OSDescription,
                ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString()
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddAssembly(Assembly? asm)
            {
                if (asm == null) return;
                var name = asm.GetName().Name;
                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name!)) return;
                snapshot.Components.Add(new ComponentVersionEntry
                {
                    Name = name!,
                    Version = ReadDisplayVersion(asm)
                });
            }

            AddAssembly(primary);
            if (componentAssemblies != null)
            {
                foreach (var asm in componentAssemblies)
                {
                    AddAssembly(asm);
                }
            }
            AddAssembly(typeof(AppVersionInfo).Assembly);

            return snapshot;
        }

        public static string ReadDisplayVersion(Assembly assembly)
        {
            var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plusIdx = info!.IndexOf('+');
                return plusIdx > 0 ? info.Substring(0, plusIdx) : info;
            }

            var v = assembly.GetName().Version;
            if (v != null)
            {
                return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}.{Math.Max(0, v.Revision)}";
            }

            return "0.8.0.0";
        }

        private static string NormalizeFourPartVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return "0.8.0.0";
            var dashIdx = version.IndexOf('-');
            var core = dashIdx > 0 ? version.Substring(0, dashIdx) : version;
            var parts = core.Split('.');
            if (parts.Length >= 4) return $"{parts[0]}.{parts[1]}.{parts[2]}.{parts[3]}";
            if (parts.Length == 3) return $"{parts[0]}.{parts[1]}.{parts[2]}.0";
            if (parts.Length == 2) return $"{parts[0]}.{parts[1]}.0.0";
            return $"{parts[0]}.0.0.0";
        }
    }
}
