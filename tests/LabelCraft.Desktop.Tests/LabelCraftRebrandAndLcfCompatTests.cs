using System;
using System.IO;
using System.Threading.Tasks;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using Microsoft.Win32;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class LabelCraftRebrandAndLcfCompatTests
    {
        [Fact]
        public async Task TC_BRD_02_LcfPrimary_And_AlblLegacy_RoundTrip_And_DropSupport()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Brd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();
                var template = new LabelTemplate
                {
                    Name = "ShippingLabel",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 }
                };

                var lcfPath = Path.Combine(tempDir, "shipping.lcf");
                var alblPath = Path.Combine(tempDir, "legacy.albl");

                var loaded = new LoadedTemplate
                {
                    Template = template,
                    RuntimeState = new TemplateRuntimeState()
                };
                await repo.SaveTemplateAsync(lcfPath, loaded, ct: TestContext.Current.CancellationToken);
                await repo.SaveTemplateAsync(alblPath, loaded, ct: TestContext.Current.CancellationToken);

                var loadedLcf = await repo.LoadAsync(lcfPath, TestContext.Current.CancellationToken);
                var loadedAlbl = await repo.LoadAsync(alblPath, TestContext.Current.CancellationToken);
                Assert.Equal("ShippingLabel", loadedLcf.Template.Name);
                Assert.Equal("ShippingLabel", loadedAlbl.Template.Name);

                Assert.True(TemplateFileExtensions.IsSupportedTemplatePath(lcfPath));
                Assert.True(TemplateFileExtensions.IsSupportedTemplatePath(alblPath));
                Assert.False(TemplateFileExtensions.IsSupportedTemplatePath(Path.Combine(tempDir, "notes.txt")));
                Assert.Equal("demo.lcf", TemplateFileExtensions.EnsurePrimaryExtension("demo"));
                Assert.Equal("legacy.albl", TemplateFileExtensions.EnsurePrimaryExtension("legacy.albl"));

                // Drag-and-drop extracts both .lcf and .albl
                var extracted = TemplateFileDropService.ExtractTemplateFiles(new[]
                {
                    lcfPath,
                    alblPath,
                    Path.Combine(tempDir, "ignore.txt")
                });
                Assert.Equal(2, extracted.Count);
                Assert.Contains(lcfPath, extracted);
                Assert.Contains(alblPath, extracted);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_BRD_03_LegacyAutoLabelConfigMigration_CopiesReadOnlyWithoutDeletingSource()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Mig-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var legacyPath = Path.Combine(tempDir, "AutoLabel", "config.json");
                var targetPath = Path.Combine(tempDir, "LabelCraft", "config.json");
                Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
                const string legacyContent = "{\"recentTemplates\":[\"D:\\\\demo.albl\"]}";
                File.WriteAllText(legacyPath, legacyContent);

                Assert.True(TemplateFileExtensions.TryMigrateLegacyFileIfNeeded(targetPath, legacyPath));
                Assert.True(File.Exists(targetPath));
                Assert.True(File.Exists(legacyPath));
                Assert.Equal(legacyContent, File.ReadAllText(targetPath));
                Assert.Equal(legacyContent, File.ReadAllText(legacyPath));

                // Second call is a no-op when target already exists
                File.WriteAllText(targetPath, "{\"recentTemplates\":[\"D:\\\\new.lcf\"]}");
                Assert.False(TemplateFileExtensions.TryMigrateLegacyFileIfNeeded(targetPath, legacyPath));
                Assert.Contains("new.lcf", File.ReadAllText(targetPath));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_BRD_04_DualExtensionShellRegistration_RegistersAndCleansBothLcfAndAlbl()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Shl-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var classesRoot = $@"Software\LabelCraftTestClasses\{Guid.NewGuid():N}";
            try
            {
                var fakeExe = Path.Combine(tempDir, "LabelCraft.Desktop.exe");
                var fakeDll = Path.Combine(tempDir, "LabelCraft.ShellExt.dll");
                var fakeIcon = Path.Combine(tempDir, WindowsShellAssociationService.TemplateFileIconFileName);
                File.WriteAllBytes(fakeExe, new byte[] { 0x4D, 0x5A });
                File.WriteAllBytes(fakeDll, new byte[] { 0x4D, 0x5A });
                File.WriteAllBytes(fakeIcon, new byte[] { 0, 0, 1, 0 });

                var reg = WindowsShellAssociationService.RegisterCurrentUser(
                    fakeExe, fakeDll, classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(reg.Succeeded);
                Assert.True(reg.ThumbnailHandlerRegistered);

                foreach (var ext in new[] { ".lcf", ".albl" })
                {
                    using var extKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{ext}");
                    Assert.Equal(WindowsShellAssociationService.ProgId, extKey?.GetValue(null));
                    using var thumbKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{ext}\ShellEx\{WindowsShellAssociationService.ThumbnailHandlerShellExGuid}");
                    Assert.Equal(WindowsShellAssociationService.ThumbnailProviderClsid, thumbKey?.GetValue(null));
                }

                using (var iconKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}\DefaultIcon"))
                {
                    Assert.Equal($"\"{fakeIcon}\",0", iconKey?.GetValue(null));
                }

                var unreg = WindowsShellAssociationService.UnregisterCurrentUser(classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(unreg.Succeeded);
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\.lcf"));
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\.albl"));
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}"));
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(classesRoot, throwOnMissingSubKey: false); } catch { }
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_BRD_05_BrandingMetadata_And_DefaultUpdateRepo_AreLabelCraft()
        {
            Assert.Equal("https://github.com/88887/LabelCraft", AppUpdateSettings.DefaultGitHubRepositoryUrl);
            Assert.Equal("LabelCraft.Template", WindowsShellAssociationService.ProgId);
            Assert.Equal(".lcf", WindowsShellAssociationService.FileExtension);
            Assert.Equal(".albl", WindowsShellAssociationService.LegacyFileExtension);
            Assert.Equal("LabelCraftTemplate.ico", WindowsShellAssociationService.TemplateFileIconFileName);

            var snapshot = AppVersionInfo.GetSnapshot(typeof(AppUpdateService).Assembly);
            Assert.Equal("LabelCraft", snapshot.ProductName);
        }

        [Fact]
        public void R1_01_CrossVersionLockDirectory_StaysStableForLegacyAutoLabelMutualExclusion()
        {
            var expected = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AutoLabel",
                "locks");
            var lockDir = CrossProcessTemplateLockProvider.GetDefaultLockDirectory();
            Assert.Equal(expected, lockDir);
        }

        [Fact]
        public void R1_02_LegacyMigrationFailure_FailsClosedInsteadOfSilentEmptyFallback()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-MigFail-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var legacyPath = Path.Combine(tempDir, "AutoLabel", "config.json");
                Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
                File.WriteAllText(legacyPath, "{\"recentTemplates\":[\"D:\\\\old.albl\"]}");

                // Create a regular file at the target parent directory path so Directory.CreateDirectory fails
                var blockingFile = Path.Combine(tempDir, "LabelCraft");
                File.WriteAllText(blockingFile, "not-a-directory");
                var targetPath = Path.Combine(blockingFile, "config.json");

                var ex = Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() =>
                    TemplateFileExtensions.TryMigrateLegacyFileIfNeeded(targetPath, legacyPath));
                Assert.Equal(LabelCraft.Core.Errors.LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
                Assert.True(File.Exists(legacyPath));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void R2_01_LegacyFileLockedOrUnreadable_FailsClosedInsteadOfSilentEmptyFallback()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-MigLock-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var legacyPath = Path.Combine(tempDir, "AutoLabel", "config.json");
                var targetPath = Path.Combine(tempDir, "LabelCraft", "config.json");
                Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
                File.WriteAllText(legacyPath, "{\"recentTemplates\":[\"D:\\\\locked.albl\"]}");

                // Exclusively lock legacy file (FileShare.None) so opening for read throws IOException
                using (var exclusiveLock = new FileStream(legacyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var ex = Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() =>
                        TemplateFileExtensions.TryMigrateLegacyFileIfNeeded(targetPath, legacyPath));
                    Assert.Equal(LabelCraft.Core.Errors.LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
                    Assert.False(File.Exists(targetPath));
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void R1_03_LegacyDefaultGitHubUpdateUrl_MigratesToLabelCraft_WhilePreservingCustomRepos()
        {
            var migrated = AppUpdateSettings.Sanitize(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.GitHub,
                GitHubRepositoryUrl = "https://github.com/88887/AutoLabel/"
            });
            Assert.Equal("https://github.com/88887/LabelCraft", migrated.GitHubRepositoryUrl);
            var resolved = AppUpdateService.ResolveSource(migrated);
            Assert.True(resolved.IsValid);

            var custom = AppUpdateSettings.Sanitize(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.GitHub,
                GitHubRepositoryUrl = "https://github.com/corp/CustomFork"
            });
            Assert.Equal("https://github.com/corp/CustomFork", custom.GitHubRepositoryUrl);
        }
    }
}
