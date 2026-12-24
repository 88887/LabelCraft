using System;
using System.IO;
using System.Text;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Localization;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class CoreLocalizationAndConfigTests
    {
        [Fact]
        public void TC_I18N_01_LocalAppConfig_UiLanguage_RoundTrip_LegacyCompat_AndFallback()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_i18n_cfg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var cfgPath = Path.Combine(tempDir, "config.json");

            try
            {
                var svc = new LocalAppConfigService(cfgPath);

                // 1. Legacy config without uiLanguage field loads cleanly with null UiLanguage
                File.WriteAllText(cfgPath, "{\"recentTemplates\":[\"demo.albl\"]}", new UTF8Encoding(false));
                var legacyCfg = svc.Load();
                Assert.Null(legacyCfg.UiLanguage);
                Assert.Null(svc.TryGetUiLanguage());
                Assert.Single(legacyCfg.RecentTemplates);

                // 2. Round-trip zh-CN, en-US, vi-VN without losing other settings
                foreach (var lang in new[] { "en-US", "vi-VN", "zh-CN" })
                {
                    svc.SaveUiLanguage(lang);
                    Assert.Equal(lang, svc.TryGetUiLanguage());
                    var reloaded = svc.Load();
                    Assert.Equal(lang, reloaded.UiLanguage);
                    Assert.Single(reloaded.RecentTemplates);
                }

                // 3. Invalid value in JSON safely normalizes to null (falls back to zh-CN via ResolveOrDefault)
                File.WriteAllText(cfgPath, "{\"uiLanguage\":\"fr-FR\"}", new UTF8Encoding(false));
                Assert.Null(svc.TryGetUiLanguage());
                Assert.Equal(CoreLocalization.DefaultLanguage, CoreLocalization.ResolveOrDefault(svc.TryGetUiLanguage()));

                // 4. SaveUiLanguage rejects unsupported code with InvalidArgument
                var ex = Assert.Throws<LabelCraftException>(() => svc.SaveUiLanguage("ja-JP"));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, ex.ErrorCode);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_I18N_06_CoreLocalization_AllErrorCodes_HaveDistinctSanitizedTriLingualMessages()
        {
            foreach (LabelCraftErrorCode code in Enum.GetValues(typeof(LabelCraftErrorCode)))
            {
                if (code == LabelCraftErrorCode.None) continue;

                var zhTitle = CoreLocalization.GetErrorCodeTitle(code, CoreLocalization.ChineseSimplified);
                var enTitle = CoreLocalization.GetErrorCodeTitle(code, CoreLocalization.EnglishUs);
                var viTitle = CoreLocalization.GetErrorCodeTitle(code, CoreLocalization.VietnameseVn);

                Assert.False(string.IsNullOrWhiteSpace(zhTitle), $"zh-CN title missing for {code}");
                Assert.False(string.IsNullOrWhiteSpace(enTitle), $"en-US title missing for {code}");
                Assert.False(string.IsNullOrWhiteSpace(viTitle), $"vi-VN title missing for {code}");

                var issue = new ValidationIssue
                {
                    ErrorCode = code,
                    Message = "原始中文测试消息",
                    FieldName = "LOT_NO",
                    ElementId = "el-1"
                };

                var zhMsg = CoreLocalization.LocalizeIssue(issue, CoreLocalization.ChineseSimplified);
                var enMsg = CoreLocalization.LocalizeIssue(issue, CoreLocalization.EnglishUs);
                var viMsg = CoreLocalization.LocalizeIssue(issue, CoreLocalization.VietnameseVn);

                Assert.False(string.IsNullOrWhiteSpace(zhMsg));
                Assert.False(string.IsNullOrWhiteSpace(enMsg));
                Assert.False(string.IsNullOrWhiteSpace(viMsg));
                Assert.Contains("LOT_NO", enMsg);
                Assert.Contains("LOT_NO", viMsg);
                Assert.DoesNotContain("C:\\", enMsg, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("C:\\", viMsg, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void TC_I18N_01_NormalizeLanguageCode_HandlesAliasesAndInvalidInputs()
        {
            Assert.Equal("zh-CN", CoreLocalization.NormalizeLanguageCode("zh"));
            Assert.Equal("zh-CN", CoreLocalization.NormalizeLanguageCode("zh_CN"));
            Assert.Equal("zh-CN", CoreLocalization.NormalizeLanguageCode("zh-Hans"));
            Assert.Equal("en-US", CoreLocalization.NormalizeLanguageCode("en"));
            Assert.Equal("en-US", CoreLocalization.NormalizeLanguageCode("en-GB"));
            Assert.Equal("vi-VN", CoreLocalization.NormalizeLanguageCode("vi"));
            Assert.Equal("vi-VN", CoreLocalization.NormalizeLanguageCode("vi_VN"));
            Assert.Null(CoreLocalization.NormalizeLanguageCode(""));
            Assert.Null(CoreLocalization.NormalizeLanguageCode("ko-KR"));
        }
    }
}
