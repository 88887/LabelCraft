using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class GlobalDataSourceAndVersioningTests : IDisposable
    {
        private readonly string _tempDir;

        public GlobalDataSourceAndVersioningTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_GdsCore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
            }
            catch { }
        }

        [Fact]
        public void TC_GDS_09_FourPartVersion_MatchesMaxSupportedSchemaVersion()
        {
            var coreAsm = typeof(TemplateManifest).Assembly;
            var asmVer = coreAsm.GetName().Version;
            Assert.NotNull(asmVer);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, asmVer!.Minor);
            Assert.Equal(TemplateManifest.TypographyV14SchemaVersion, TemplateManifest.MaxSupportedSchemaVersion);
            Assert.Equal(new Version(0, TemplateManifest.MaxSupportedSchemaVersion, 0, 0), asmVer);

            var expectedDisplayVer = $"0.{TemplateManifest.MaxSupportedSchemaVersion}.0";
            var expectedPeVer = $"0.{TemplateManifest.MaxSupportedSchemaVersion}.0.0";
            var fileVer = coreAsm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            Assert.Equal(expectedPeVer, fileVer);

            var snapshot = AppVersionInfo.GetSnapshot(coreAsm);
            Assert.Equal(expectedDisplayVer, snapshot.DisplayVersion);
            Assert.Equal(expectedDisplayVer, snapshot.ShortTag);
            Assert.False(snapshot.ShortTag.StartsWith("v", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(expectedPeVer, snapshot.FileVersion);
            Assert.Equal(expectedPeVer, snapshot.AssemblyVersion);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, snapshot.TemplateSchemaVersion);
            Assert.Contains($"LabelCraft {expectedDisplayVer}", snapshot.ToClipboardSummary());
            Assert.DoesNotContain($": v{expectedDisplayVer}", snapshot.ToClipboardSummary());
        }

        [Fact]
        public async Task TC_GDS_01_GlobalStore_CrudAndPathIsolation()
        {
            var storePathA = Path.Combine(_tempDir, "storeA.json");
            var storePathB = Path.Combine(_tempDir, "storeB.json");
            var store = new FileGlobalDataSourceStore();

            var doc = new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "g_comp",
                        DisplayName = "公司名称",
                        SdkFieldName = "公司名称",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "LabelCraft Corp"
                    },
                    new TemplateField
                    {
                        Id = "g_date",
                        DisplayName = "产线日期",
                        SourceType = FieldSourceType.CurrentDate,
                        DateTimeFormat = "yyyyMMdd"
                    },
                    new TemplateField
                    {
                        Id = "g_sn",
                        DisplayName = "全厂流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "GL-", DigitLength = 4, InitialStart = 1 }
                    }
                }
            };

            await store.SaveAsync(doc, storePathA);
            var reloadedA = await store.LoadAsync(storePathA);
            var reloadedB = await store.LoadAsync(storePathB);

            Assert.Equal(3, reloadedA.DataSources.Count);
            Assert.Equal("LabelCraft Corp", reloadedA.DataSources[0].DefaultValue);
            Assert.Empty(reloadedB.DataSources);
        }

        [Fact]
        public async Task TC_GDS_02_GlobalStore_CorruptedAndHigherVersion_FailClosed()
        {
            var corruptedPath = Path.Combine(_tempDir, "corrupted.json");
            File.WriteAllText(corruptedPath, "{ not valid json");

            var futurePath = Path.Combine(_tempDir, "future.json");
            File.WriteAllText(futurePath, "{\"schemaVersion\": 2, \"dataSources\": []}");

            var store = new FileGlobalDataSourceStore();

            var ex1 = await Assert.ThrowsAsync<LabelCraftException>(() => store.LoadAsync(corruptedPath));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex1.ErrorCode);

            var ex2 = await Assert.ThrowsAsync<LabelCraftException>(() => store.LoadAsync(futurePath));
            Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex2.ErrorCode);

            // R2 P1 regression: JSON missing required dataSources array must fail-closed (not treated as empty store) and leave bytes untouched
            var missingNodePath = Path.Combine(_tempDir, "missing_ds.json");
            File.WriteAllText(missingNodePath, "{\"schemaVersion\": 1}");
            var missingBytesBefore = File.ReadAllBytes(missingNodePath);
            var exMissing = await Assert.ThrowsAsync<LabelCraftException>(() => store.LoadAsync(missingNodePath));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exMissing.ErrorCode);
            Assert.Equal(missingBytesBefore, File.ReadAllBytes(missingNodePath));

            // Concurrent updates must not lose updates
            var concurrentPath = Path.Combine(_tempDir, "concurrent.json");
            var tasks = Enumerable.Range(1, 8).Select(i =>
                store.UpdateAsync(d =>
                {
                    d.DataSources.Add(new TemplateField
                    {
                        Id = $"g_{i}",
                        DisplayName = $"Item{i}",
                        SdkFieldName = $"Item{i}",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = $"V{i}"
                    });
                    return d;
                }, concurrentPath));
            await Task.WhenAll(tasks);

            var finalDoc = await store.LoadAsync(concurrentPath);
            Assert.Equal(8, finalDoc.DataSources.Count);
        }

        [Fact]
        public async Task TC_GDS_03_ExportDefaultAndWithRuntime_InvalidImportFailClosed()
        {
            var storePath = Path.Combine(_tempDir, "store.json");
            var store = new FileGlobalDataSourceStore();

            var doc = new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField { Id = "g_v", DisplayName = "客户", SdkFieldName = "客户", SourceType = FieldSourceType.ManualInput, DefaultValue = "A" },
                    new TemplateField { Id = "g_s", DisplayName = "全局号", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1 } }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    LastManualValues = { ["g_v"] = "上次输入值" },
                    SerialProgressMap = { ["g_s"] = new SerialProgress { LastUsedNumber = 88, RuleDigitLengthSnapshot = 4 } }
                }
            };
            await store.SaveAsync(doc, storePath);

            // Default export must NOT contain runtime state
            var defaultJson = await store.ExportToJsonAsync(includeRuntimeState: false, storePath: storePath);
            var defaultPkg = FileGlobalDataSourceStore.ParseAndValidateExchangePackage(defaultJson);
            Assert.False(defaultPkg.IncludesRuntimeState);
            Assert.Null(defaultPkg.RuntimeState);

            // Explicit runtime export includes progress and last manual values
            var fullJson = await store.ExportToJsonAsync(includeRuntimeState: true, storePath: storePath);
            var fullPkg = FileGlobalDataSourceStore.ParseAndValidateExchangePackage(fullJson);
            Assert.True(fullPkg.IncludesRuntimeState);
            Assert.NotNull(fullPkg.RuntimeState);
            Assert.Equal(88, fullPkg.RuntimeState!.SerialProgressMap["g_s"].LastUsedNumber);
            Assert.Equal("上次输入值", fullPkg.RuntimeState.LastManualValues["g_v"]);

            // R2 P1 regression: exporting onto the active global store file path itself must be rejected with bytes unchanged
            var storeBytesBeforeExport = File.ReadAllBytes(storePath);
            var exSamePath = await Assert.ThrowsAsync<LabelCraftException>(() =>
                store.ExportToFileAsync(storePath, includeRuntimeState: false, storePath: storePath));
            Assert.Equal(LabelCraftErrorCode.InvalidArgument, exSamePath.ErrorCode);
            Assert.Equal(storeBytesBeforeExport, File.ReadAllBytes(storePath));

            // Invalid/future/missing-packageKind/partial-invalid/invalid-runtime import must fail-closed with zero writes
            var targetPath = Path.Combine(_tempDir, "target.json");
            await Assert.ThrowsAsync<LabelCraftException>(() => store.ImportFromJsonAsync("{\"packageKind\":\"LabelCraft.GlobalDataSources\",\"schemaVersion\":99,\"dataSources\":[]}", storePath: targetPath));
            await Assert.ThrowsAsync<LabelCraftException>(() => store.ImportFromJsonAsync("{\"schemaVersion\":1,\"dataSources\":[{\"id\":\"ok\",\"displayName\":\"OK\",\"sourceType\":\"ManualInput\"}]}", storePath: targetPath));
            await Assert.ThrowsAsync<LabelCraftException>(() => store.ImportFromJsonAsync(
                "{\"packageKind\":\"LabelCraft.GlobalDataSources\",\"schemaVersion\":1,\"dataSources\":[{\"id\":\"ok\",\"displayName\":\"OK\",\"sourceType\":\"ManualInput\"},{\"id\":\"bad\",\"displayName\":\"\",\"sourceType\":\"ManualInput\"}]}",
                storePath: targetPath));
            Assert.False(File.Exists(targetPath));

            // R1 P1 regression: invalid runtimeState in import package must fail-closed and leave existing local store untouched
            var beforeBytes = File.ReadAllBytes(storePath);
            var badRuntimeJson = "{\"packageKind\":\"LabelCraft.GlobalDataSources\",\"schemaVersion\":1,\"includesRuntimeState\":true," +
                                 "\"dataSources\":[{\"id\":\"g_s\",\"displayName\":\"全局号\",\"sourceType\":\"SerialNumber\",\"serialRule\":{\"digitLength\":4,\"initialStart\":1}}]," +
                                 "\"runtimeState\":{\"serialProgressMap\":{\"g_s\":{\"lastUsedNumber\":-5,\"ruleDigitLengthSnapshot\":4}}}}";
            var exBadRt = await Assert.ThrowsAsync<LabelCraftException>(() => store.ImportFromJsonAsync(
                badRuntimeJson,
                new GlobalDataSourceImportOptions { ConflictPolicy = GlobalDataSourceImportConflictPolicy.OverwriteExisting, OverwriteSerialProgress = true },
                storePath));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exBadRt.ErrorCode);
            Assert.Equal(beforeBytes, File.ReadAllBytes(storePath));
        }

        [Fact]
        public async Task TC_GDS_04_ImportConflictPolicies_AndSerialProgressProtection()
        {
            var storePath = Path.Combine(_tempDir, "target.json");
            var store = new FileGlobalDataSourceStore();

            var localDoc = new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField { Id = "g_sn", DisplayName = "全厂号", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "OLD-", DigitLength = 4, InitialStart = 1 } }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap = { ["g_sn"] = new SerialProgress { LastUsedNumber = 50, RulePrefixSnapshot = "OLD-", RuleDigitLengthSnapshot = 4 } }
                }
            };
            await store.SaveAsync(localDoc, storePath);

            var incomingPath = Path.Combine(_tempDir, "source.json");
            var incomingDoc = new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField { Id = "g_sn", DisplayName = "全厂号", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "NEW-", DigitLength = 4, InitialStart = 1 } },
                    new TemplateField { Id = "g_new", DisplayName = "新增项", SdkFieldName = "新增项", SourceType = FieldSourceType.ManualInput, DefaultValue = "NEWVAL" }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap = { ["g_sn"] = new SerialProgress { LastUsedNumber = 999, RulePrefixSnapshot = "NEW-", RuleDigitLengthSnapshot = 4 } }
                }
            };
            await store.SaveAsync(incomingDoc, incomingPath);
            var pkgJson = await store.ExportToJsonAsync(includeRuntimeState: true, storePath: incomingPath);

            // 1. SkipExisting (default)
            var skipRes = await store.ImportFromJsonAsync(pkgJson, new GlobalDataSourceImportOptions
            {
                ConflictPolicy = GlobalDataSourceImportConflictPolicy.SkipExisting
            }, storePath);
            Assert.Equal(1, skipRes.AddedCount);
            Assert.Equal(1, skipRes.SkippedCount);
            Assert.Equal("OLD-", skipRes.Document.DataSources.First(f => f.Id == "g_sn").SerialRule!.Prefix);
            Assert.Equal(50, skipRes.Document.RuntimeState.SerialProgressMap["g_sn"].LastUsedNumber);

            // 2. OverwriteExisting with default OverwriteSerialProgress = false (protects local serial progress!)
            var overwriteSafe = await store.ImportFromJsonAsync(pkgJson, new GlobalDataSourceImportOptions
            {
                ConflictPolicy = GlobalDataSourceImportConflictPolicy.OverwriteExisting,
                OverwriteSerialProgress = false
            }, storePath);
            Assert.Equal(2, overwriteSafe.UpdatedCount);
            Assert.Equal(0, overwriteSafe.SerialProgressUpdatedCount);
            Assert.Equal("NEW-", overwriteSafe.Document.DataSources.First(f => f.Id == "g_sn").SerialRule!.Prefix);
            Assert.Equal(50, overwriteSafe.Document.RuntimeState.SerialProgressMap["g_sn"].LastUsedNumber);

            // 3. OverwriteExisting with explicit OverwriteSerialProgress = true
            var overwriteFull = await store.ImportFromJsonAsync(pkgJson, new GlobalDataSourceImportOptions
            {
                ConflictPolicy = GlobalDataSourceImportConflictPolicy.OverwriteExisting,
                OverwriteSerialProgress = true
            }, storePath);
            Assert.Equal(1, overwriteFull.SerialProgressUpdatedCount);
            Assert.Equal(999, overwriteFull.Document.RuntimeState.SerialProgressMap["g_sn"].LastUsedNumber);
        }

        [Fact]
        public async Task TC_GDS_06_AlblOnDemandVersion6_AndV1ToV5Preserved()
        {
            var repo = new AlblTemplateRepository();

            // Plain v1 template stays v1
            var plainTpl = new LabelTemplate
            {
                Name = "Plain",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "t1", XMm = 5, YMm = 5, WidthMm = 40, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") } }
                }
            };
            var plainPath = Path.Combine(_tempDir, "plain.albl");
            await repo.SaveTemplateAsync(plainPath, new LoadedTemplate { Template = plainTpl });
            var reloadedPlain = await repo.LoadAsync(plainPath);
            Assert.Equal(TemplateManifest.CurrentSchemaVersion, reloadedPlain.Manifest.SchemaVersion);

            // Template with global data source reference bumps on-demand to v6
            var gdsTpl = new LabelTemplate
            {
                Name = "WithGlobal",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t1",
                        XMm = 5,
                        YMm = 5,
                        WidthMm = 40,
                        HeightMm = 10,
                        Segments = new List<DataSegment> { DataSegment.GlobalDataSource("g_comp", "公司名称") }
                    }
                }
            };
            var gdsPath = Path.Combine(_tempDir, "with_global.albl");
            await repo.SaveTemplateAsync(gdsPath, new LoadedTemplate { Template = gdsTpl });
            var reloadedGds = await repo.LoadAsync(gdsPath);
            Assert.Equal(TemplateManifest.GlobalDataSourceSchemaVersion, reloadedGds.Manifest.SchemaVersion);
            var seg = ((TextElement)reloadedGds.Template.Elements[0]).Segments[0];
            Assert.True(seg.IsGlobalDataSourceReference);
            Assert.Equal("g_comp", seg.Value);
            Assert.Equal("公司名称", seg.GlobalDataSourceNameSnapshot);
        }
    }
}
