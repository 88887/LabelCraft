using System;
using System.IO;
using LabelCraft.Core.Configuration;
using Xunit;

namespace LabelCraft.Core.Tests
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
            var ex = Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() => svc.Load());
            Assert.Equal(LabelCraft.Core.Errors.LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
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

        [Fact]
        public void TC_MCP_10_McpConfigDefaults_Persistence_LegacyCompat_AndPortValidation()
        {
            // 1. Fresh path (no config.json) defaults to disabled, AutoStart=false, Port=18765, WorkspaceRoot=""
            var freshPath = Path.Combine(_tempRoot, "fresh-mcp-config.json");
            var freshSvc = new LocalAppConfigService(freshPath);
            var freshCfg = freshSvc.Load();
            Assert.NotNull(freshCfg.Mcp);
            Assert.False(freshCfg.Mcp.Enabled);
            Assert.False(freshCfg.Mcp.AutoStart);
            Assert.Equal(McpServerSettings.DefaultPort, freshCfg.Mcp.Port);
            Assert.Equal(string.Empty, freshCfg.Mcp.WorkspaceRoot);

            // 2. Legacy config.json without "mcp" node (and with legacy password fields) loads cleanly with default disabled MCP
            var legacyPath = Path.Combine(_tempRoot, "legacy-no-mcp.json");
            File.WriteAllText(legacyPath, @"{
  ""templatePrinterBindings"": { ""tpl-1"": ""Zebra ZT410"" },
  ""recentTemplates"": [ ""D:\\Labels\\A.albl"" ],
  ""designPasswordSaltBase64"": ""AAAA"",
  ""designPasswordHashBase64"": ""BBBB"",
  ""passwordIterations"": 100000
}");
            var legacySvc = new LocalAppConfigService(legacyPath);
            var legacyCfg = legacySvc.Load();
            Assert.Equal("Zebra ZT410", legacyCfg.TemplatePrinterBindings["tpl-1"]);
            Assert.Single(legacyCfg.RecentTemplates);
            Assert.NotNull(legacyCfg.Mcp);
            Assert.False(legacyCfg.Mcp.Enabled);
            Assert.False(legacyCfg.Mcp.AutoStart);
            Assert.Equal(18765, legacyCfg.Mcp.Port);
            Assert.Equal(string.Empty, legacyCfg.Mcp.WorkspaceRoot);

            // 3. Persist MCP settings atomically and verify RememberPrinterForTemplate / RecordRecentTemplate preserve them
            legacySvc.SaveMcpSettings(new McpServerSettings
            {
                Enabled = true,
                AutoStart = true,
                Port = 19876,
                WorkspaceRoot = @"D:\LabelTemplates"
            });

            legacySvc.RememberPrinterForTemplate("tpl-2", "TSC TTP-244 Pro");
            legacySvc.RecordRecentTemplate(@"D:\Labels\B.albl");

            var reloaded = legacySvc.Load();
            Assert.True(reloaded.Mcp.Enabled);
            Assert.True(reloaded.Mcp.AutoStart);
            Assert.Equal(19876, reloaded.Mcp.Port);
            Assert.Equal(@"D:\LabelTemplates", reloaded.Mcp.WorkspaceRoot);
            Assert.Equal("Zebra ZT410", reloaded.TemplatePrinterBindings["tpl-1"]);
            Assert.Equal("TSC TTP-244 Pro", reloaded.TemplatePrinterBindings["tpl-2"]);
            Assert.Equal(2, reloaded.RecentTemplates.Count);

            // 4. Out-of-range ports (0, 80, 1023, 65536, 70000) are rejected with InvalidArgument
            foreach (var invalidPort in new[] { 0, 80, 1023, 65536, 70000 })
            {
                Assert.False(McpServerSettings.IsValidPort(invalidPort));
                var ex = Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() =>
                    legacySvc.SaveMcpSettings(new McpServerSettings
                    {
                        Enabled = true,
                        AutoStart = false,
                        Port = invalidPort,
                        WorkspaceRoot = @"D:\LabelTemplates"
                    }));
                Assert.Equal(LabelCraft.Core.Errors.LabelCraftErrorCode.InvalidArgument, ex.ErrorCode);
            }

            // 5. Corrupted JSON remains fail-closed with TemplateCorrupted and sanitized message
            File.WriteAllText(legacyPath, "{ INVALID_JSON");
            var corruptEx = Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() => legacySvc.Load());
            Assert.Equal(LabelCraft.Core.Errors.LabelCraftErrorCode.TemplateCorrupted, corruptEx.ErrorCode);
            Assert.DoesNotContain(_tempRoot, corruptEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("legacy-no-mcp.json", corruptEx.Message, StringComparison.OrdinalIgnoreCase);
        }
    }
}
