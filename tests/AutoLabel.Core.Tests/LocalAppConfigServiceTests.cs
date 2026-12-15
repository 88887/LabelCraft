using System;
using System.IO;
using AutoLabel.Core.Configuration;
using Xunit;

namespace AutoLabel.Core.Tests
{
    public sealed class LocalAppConfigServiceTests : IDisposable
    {
        private readonly string _tempRoot;

        public LocalAppConfigServiceTests()
        {
            _tempRoot = Path.Combine(AppContext.BaseDirectory, "test-scratch", "T2_1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
            {
                try { Directory.Delete(_tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_UI_09a_LegacyConfigWithPasswordFields_LoadsCleanly_RewritesWithoutPassword_AndCorruptedFailClosed()
        {
            var cfgPath = Path.Combine(_tempRoot, "config.json");
            var svc = new LocalAppConfigService(cfgPath);

            // 1. Legacy config.json containing historical password fields + bindings + recent templates
            var legacyJson = @"{
  ""templatePrinterBindings"": {
    ""tpl-legacy-1"": ""Zebra ZT410 (203 dpi)""
  },
  ""recentTemplates"": [
    ""D:\\Templates\\Legacy_A.albl"",
    ""D:\\Templates\\Legacy_B.albl""
  ],
  ""designPasswordSaltBase64"": ""AAAAAAAAAAAAAAAAAAAAAA=="",
  ""designPasswordHashBase64"": ""BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB="",
  ""passwordIterations"": 100000
}";
            File.WriteAllText(cfgPath, legacyJson);

            var loadedLegacy = svc.Load();
            Assert.Equal("Zebra ZT410 (203 dpi)", loadedLegacy.TemplatePrinterBindings["tpl-legacy-1"]);
            Assert.Equal(2, loadedLegacy.RecentTemplates.Count);
            Assert.Equal(@"D:\Templates\Legacy_A.albl", loadedLegacy.RecentTemplates[0]);

            // Add/update a printer binding and Save -> password fields are naturally omitted
            svc.RememberPrinterForTemplate("tpl-legacy-2", "TSC TTP-244 Pro");
            var rewrittenJson = File.ReadAllText(cfgPath);
            Assert.DoesNotContain("designPassword", rewrittenJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("passwordIterations", rewrittenJson, StringComparison.OrdinalIgnoreCase);

            var reloaded = svc.Load();
            Assert.Equal("Zebra ZT410 (203 dpi)", reloaded.TemplatePrinterBindings["tpl-legacy-1"]);
            Assert.Equal("TSC TTP-244 Pro", reloaded.TemplatePrinterBindings["tpl-legacy-2"]);
            Assert.Equal(2, reloaded.RecentTemplates.Count);

            // 2. Fresh path Load() + Save() contains no password fields
            var freshPath = Path.Combine(_tempRoot, "fresh-config.json");
            var freshSvc = new LocalAppConfigService(freshPath);
            var freshCfg = freshSvc.Load();
            Assert.Empty(freshCfg.TemplatePrinterBindings);
            Assert.Empty(freshCfg.RecentTemplates);
            freshSvc.Save(freshCfg);
            var freshJson = File.ReadAllText(freshPath);
            Assert.DoesNotContain("designPassword", freshJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("passwordIterations", freshJson, StringComparison.OrdinalIgnoreCase);

            // 3. Corrupted config.json remains fail-closed without exposing file path or password reset wording
            File.WriteAllText(cfgPath, "{ CORRUPTED JSON");
            var ex = Assert.Throws<AutoLabel.Core.Errors.AutoLabelException>(() => svc.Load());
            Assert.Equal(AutoLabel.Core.Errors.AutoLabelErrorCode.TemplateCorrupted, ex.ErrorCode);
            Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("config.json", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("密码", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("重置", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void TC_FILE_07_LocalPrinterBinding_AndRecentTemplates_IndependentOfTemplateFile()
        {
            var cfgPath = Path.Combine(_tempRoot, "config.json");
            var svc = new LocalAppConfigService(cfgPath);

            svc.RememberPrinterForTemplate("tpl-guid-1", "Zebra ZT410 (203 dpi)");
            svc.RecordRecentTemplate(@"D:\Templates\Y00001_33.albl");
            svc.RecordRecentTemplate(@"D:\Templates\M00001_15.albl");

            Assert.Equal("Zebra ZT410 (203 dpi)", svc.GetRememberedPrinter("tpl-guid-1"));
            var loaded = svc.Load();
            Assert.Equal(2, loaded.RecentTemplates.Count);
            Assert.Equal(@"D:\Templates\M00001_15.albl", loaded.RecentTemplates[0]);
        }
    }
}
