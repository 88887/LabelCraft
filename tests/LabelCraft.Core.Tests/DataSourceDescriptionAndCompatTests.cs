using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class DataSourceDescriptionAndCompatTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly AlblTemplateRepository _repo = new AlblTemplateRepository();

        public DataSourceDescriptionAndCompatTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_DsDesc_" + Guid.NewGuid().ToString("N"));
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
        public async Task TC_DS_27_DescriptionNormalization_AlblRoundTrip_Clone_NoSchemaBump_AndValidationUnchanged()
        {
            var multiLine = "客户批次号\r\n格式：4位数字（用于外箱核对）";
            var loaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "DescTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_multi",
                            DisplayName = "CUSLOTNO",
                            SdkFieldName = "CUSLOTNO",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "0001",
                            Description = multiLine
                        },
                        new TemplateField
                        {
                            Id = "f_ws",
                            DisplayName = "QTY",
                            SdkFieldName = "QTY",
                            SourceType = FieldSourceType.ManualInput,
                            IsRequired = true,
                            Description = "   \t\r\n  "
                        },
                        new TemplateField
                        {
                            Id = "f_null",
                            DisplayName = "PRINT_DATE",
                            SourceType = FieldSourceType.CurrentDate,
                            DateTimeFormat = "yyyyMMdd",
                            Description = null
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 40,
                            HeightMm = 8,
                            Segments = new List<DataSegment>
                            {
                                DataSegment.Field("f_multi"),
                                DataSegment.Fixed("-"),
                                DataSegment.Field("f_ws")
                            }
                        }
                    }
                }
            };

            // 1. Whitespace normalizes to null immediately and Clone preserves both null and multi-line values
            Assert.Null(loaded.Template.Fields[1].Description);
            var clonedMulti = loaded.Template.Fields[0].Clone();
            Assert.Equal(multiLine, clonedMulti.Description);
            Assert.Null(loaded.Template.Fields[1].Clone().Description);

            // 2. Save .albl -> SchemaVersion stays v1 (not bumped by Description)
            var path = Path.Combine(_tempDir, "desc_v1.albl");
            await _repo.SaveTemplateAsync(path, loaded);
            Assert.Equal(TemplateManifest.CurrentSchemaVersion, loaded.Manifest.SchemaVersion);

            // 3. Inspect template.json inside archive: whitespace/null omit "description", non-empty keeps exact text
            using (var zip = ZipFile.OpenRead(path))
            {
                var entry = zip.GetEntry(AlblTemplateRepository.TemplateEntryName);
                Assert.NotNull(entry);
                using var reader = new StreamReader(entry!.Open());
                var json = await reader.ReadToEndAsync();
                using var doc = JsonDocument.Parse(json);
                var fields = doc.RootElement.GetProperty("fields").EnumerateArray().ToList();
                Assert.Equal(3, fields.Count);
                Assert.True(fields[0].TryGetProperty("description", out var descProp));
                Assert.Equal(multiLine, descProp.GetString());
                Assert.False(fields[1].TryGetProperty("description", out _));
                Assert.False(fields[2].TryGetProperty("description", out _));
            }

            // 4. Reopen .albl preserves Description and keeps validation/expansion behavior identical
            var reopened = await _repo.LoadAsync(path);
            Assert.Equal(TemplateManifest.CurrentSchemaVersion, reopened.Manifest.SchemaVersion);
            Assert.Equal(multiLine, reopened.Template.Fields[0].Description);
            Assert.Null(reopened.Template.Fields[1].Description);
            Assert.Null(reopened.Template.Fields[2].Description);

            var media = new PrinterMediaInfo
            {
                PrinterName = "TEST_PRINTER",
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };
            var validator = new LabelValidator();
            var missingReqResult = validator.ValidateBeforeExpand(
                reopened.Template,
                media,
                new Dictionary<string, string> { ["f_multi"] = "0001" });
            Assert.False(missingReqResult.IsValid);
            Assert.Contains(missingReqResult.Issues, i => i.FieldName == "QTY");

            var validResult = validator.ValidateBeforeExpand(
                reopened.Template,
                media,
                new Dictionary<string, string> { ["f_multi"] = "0001", ["f_ws"] = "100" });
            Assert.True(validResult.IsValid);
        }

        private sealed class LegacyTemplateFieldDto
        {
            public string Id { get; set; } = string.Empty;
            public string DisplayName { get; set; } = string.Empty;
            public FieldSourceType SourceType { get; set; }
            public string? SdkFieldName { get; set; }
            public bool IsRequired { get; set; }
            public int? FixedLength { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DefaultValue { get; set; }
            public string? DateTimeFormat { get; set; }
            public SerialRule? SerialRule { get; set; }
        }

        private sealed class LegacyLabelTemplateDto
        {
            public int SchemaVersion { get; set; }
            public Guid TemplateId { get; set; }
            public string Name { get; set; } = string.Empty;
            public PageSetup Page { get; set; } = new PageSetup();
            public PrintOffset CalibrationOffset { get; set; } = new PrintOffset();
            public List<LegacyTemplateFieldDto> Fields { get; set; } = new List<LegacyTemplateFieldDto>();
        }

        [Fact]
        public async Task TC_DS_28_LegacyForwardAndBackwardCompatibility_IgnoresDescriptionAndDropsOnResave()
        {
            var jsonOptions = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = true,
                WriteIndented = true,
                Converters = { new JsonStringEnumConverter() }
            };

            // 1. Save new template containing Description
            var path = Path.Combine(_tempDir, "new_with_desc.albl");
            var loaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "CompatTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_pn",
                            DisplayName = "CPN",
                            SdkFieldName = "CPN",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "P100",
                            Description = "客户料号说明"
                        }
                    }
                }
            };
            await _repo.SaveTemplateAsync(path, loaded);

            // 2. Simulated legacy reader (DTO without Description) reads template.json cleanly without error
            string templateJson;
            using (var zip = ZipFile.OpenRead(path))
            using (var reader = new StreamReader(zip.GetEntry(AlblTemplateRepository.TemplateEntryName)!.Open()))
            {
                templateJson = await reader.ReadToEndAsync();
            }

            var legacyParsed = JsonSerializer.Deserialize<LegacyLabelTemplateDto>(templateJson, jsonOptions);
            Assert.NotNull(legacyParsed);
            Assert.Single(legacyParsed!.Fields);
            Assert.Equal("CPN", legacyParsed.Fields[0].DisplayName);
            Assert.Equal("P100", legacyParsed.Fields[0].DefaultValue);

            // 3. Simulated legacy resave drops description; new software still opens legacy file with Description == null
            var legacyResavedJson = JsonSerializer.Serialize(legacyParsed, jsonOptions);
            Assert.DoesNotContain("\"description\"", legacyResavedJson, StringComparison.OrdinalIgnoreCase);

            var legacyResavedPath = Path.Combine(_tempDir, "legacy_resaved.albl");
            File.Copy(path, legacyResavedPath, overwrite: true);
            using (var zip = ZipFile.Open(legacyResavedPath, ZipArchiveMode.Update))
            {
                zip.GetEntry(AlblTemplateRepository.TemplateEntryName)?.Delete();
                var newEntry = zip.CreateEntry(AlblTemplateRepository.TemplateEntryName);
                using var writer = new StreamWriter(newEntry.Open());
                await writer.WriteAsync(legacyResavedJson);
            }

            var reopenedLegacy = await _repo.LoadAsync(legacyResavedPath);
            Assert.Single(reopenedLegacy.Template.Fields);
            Assert.Equal("CPN", reopenedLegacy.Template.Fields[0].DisplayName);
            Assert.Null(reopenedLegacy.Template.Fields[0].Description);
        }

        [Fact]
        public async Task TC_GDS_11_GlobalDataSourceStore_PersistenceAndImportExport_PreserveDescription()
        {
            var storePath = Path.Combine(_tempDir, "global-ds.json");
            var store = new FileGlobalDataSourceStore(storePath);

            var doc = new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "g_lot",
                        DisplayName = "LOTNO",
                        SdkFieldName = "LOTNO",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "L001",
                        Description = "生产批次号\n跨厂区共享"
                    },
                    new TemplateField
                    {
                        Id = "g_sn",
                        DisplayName = "GLOBAL_SN",
                        SourceType = FieldSourceType.SerialNumber,
                        Description = "   ",
                        SerialRule = new SerialRule { Prefix = "SN", DigitLength = 4, InitialStart = 1 }
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap =
                    {
                        ["g_sn"] = new SerialProgress { LastUsedNumber = 42, RulePrefixSnapshot = "SN", RuleDigitLengthSnapshot = 4 }
                    }
                }
            };

            await store.SaveAsync(doc, storePath);

            // 1. Reload from disk
            var reloaded = await store.LoadAsync(storePath);
            Assert.Equal("生产批次号\n跨厂区共享", reloaded.DataSources.Single(f => f.Id == "g_lot").Description);
            Assert.Null(reloaded.DataSources.Single(f => f.Id == "g_sn").Description);

            // 2. Export -> Import into a second store
            var exportedJson = await store.ExportToJsonAsync(includeRuntimeState: true, storePath: storePath);
            using (var exportDoc = JsonDocument.Parse(exportedJson))
            {
                var exportedFields = exportDoc.RootElement.GetProperty("dataSources").EnumerateArray().ToList();
                Assert.Equal("生产批次号\n跨厂区共享", exportedFields.Single(f => f.GetProperty("id").GetString() == "g_lot").GetProperty("description").GetString());
                Assert.False(exportedFields.Single(f => f.GetProperty("id").GetString() == "g_sn").TryGetProperty("description", out _));
            }

            var targetStorePath = Path.Combine(_tempDir, "target-global-ds.json");
            var targetStore = new FileGlobalDataSourceStore(targetStorePath);
            var importRes = await targetStore.ImportFromJsonAsync(
                exportedJson,
                new GlobalDataSourceImportOptions { ConflictPolicy = GlobalDataSourceImportConflictPolicy.OverwriteExisting, OverwriteSerialProgress = true },
                targetStorePath);

            Assert.Equal(2, importRes.AddedCount);
            Assert.Equal("生产批次号\n跨厂区共享", importRes.Document.DataSources.Single(f => f.Id == "g_lot").Description);
            Assert.Null(importRes.Document.DataSources.Single(f => f.Id == "g_sn").Description);
            Assert.Equal(42, importRes.Document.RuntimeState.SerialProgressMap["g_sn"].LastUsedNumber);
        }
    }
}
