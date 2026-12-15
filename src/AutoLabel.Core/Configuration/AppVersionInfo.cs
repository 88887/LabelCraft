using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using AutoLabel.Core.Models;

namespace AutoLabel.Core.Configuration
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
        public string ProductName { get; set; } = "AutoLabel";
        public string DisplayVersion { get; set; } = "1.0.0";
        public string FileVersion { get; set; } = "1.0.0.0";
        public string AssemblyVersion { get; set; } = "1.0.0.0";
        public int TemplateSchemaVersion { get; set; } = TemplateManifest.MaxSupportedSchemaVersion;
        public string FrameworkDescription { get; set; } = string.Empty;
        public string OsDescription { get; set; } = string.Empty;
        public string ProcessArchitecture { get; set; } = string.Empty;
        public List<ComponentVersionEntry> Components { get; set; } = new List<ComponentVersionEntry>();

        public string ShortTag => $"v{DisplayVersion}";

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
                lines.Add($"  - {c.Name}: v{c.Version}");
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
                product = "AutoLabel";
            }

            var displayVersion = ReadDisplayVersion(primary);
            var fileVersion = primary.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? $"{displayVersion}.0";
            var assemblyVersion = primary.GetName().Version?.ToString() ?? $"{displayVersion}.0";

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
                return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
            }

            return "1.0.0";
        }
    }
}
