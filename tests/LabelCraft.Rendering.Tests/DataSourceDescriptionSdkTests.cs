using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Sdk;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class DataSourceDescriptionSdkTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly AlblTemplateRepository _repo = new AlblTemplateRepository();

        public DataSourceDescriptionSdkTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_SdkDesc_" + Guid.NewGuid().ToString("N"));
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
        public async Task TC_GDS_12_SdkGetTemplateFields_ExposesLocalAndGlobalDescriptions_AndHandlesNull()
        {
            var globalPath = Path.Combine(_tempDir, "global.json");
            var globalStore = new FileGlobalDataSourceStore(globalPath);
            await globalStore.SaveAsync(new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "g_plant",
                        DisplayName = "C_PLANT",
                        SdkFieldName = "C_PLANT",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "PSH1",
                        Description = "厂区编码（全局共享）"
                    },
                    new TemplateField
                    {
                        Id = "g_nodoc",
                        DisplayName = "G_PLAIN",
                        SdkFieldName = "G_PLAIN",
                        SourceType = FieldSourceType.ManualInput,
                        Description = "  "
                    }
                }
            }, globalPath);

            var tplPath = Path.Combine(_tempDir, "sdk_desc.albl");
            await _repo.SaveTemplateAsync(tplPath, new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "SdkDesc",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_qty",
                            DisplayName = "QTY",
                            SdkFieldName = "QTY",
                            SourceType = FieldSourceType.ManualInput,
                            DefaultValue = "100",
                            Description = "装箱数量\n必填正整数"
                        },
                        new TemplateField
                        {
                            Id = "f_legacy",
                            DisplayName = "LEGACY",
                            SdkFieldName = "LEGACY",
                            SourceType = FieldSourceType.ManualInput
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
                                DataSegment.GlobalDataSource("g_plant", "C_PLANT"),
                                DataSegment.Fixed("-"),
                                DataSegment.GlobalDataSource("g_nodoc", "G_PLAIN")
                            }
                        }
                    }
                }
            });

            using var client = new LabelCraftClient(
                globalDataSourceStore: globalStore,
                globalDataSourceStorePath: globalPath);

            var fields = await client.GetTemplateFieldsAsync(tplPath);
            var qty = fields.Single(f => f.FieldId == "f_qty");
            var legacy = fields.Single(f => f.FieldId == "f_legacy");
            var plant = fields.Single(f => f.FieldId == "g_plant");
            var plain = fields.Single(f => f.FieldId == "g_nodoc");

            Assert.False(qty.IsGlobal);
            Assert.Equal("装箱数量\n必填正整数", qty.Description);
            Assert.False(legacy.IsGlobal);
            Assert.Null(legacy.Description);
            Assert.True(plant.IsGlobal);
            Assert.Equal("厂区编码（全局共享）", plant.Description);
            Assert.True(plain.IsGlobal);
            Assert.Null(plain.Description);
        }
    }
}
