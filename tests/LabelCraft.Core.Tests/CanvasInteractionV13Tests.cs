using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LabelCraft.Core;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class CanvasInteractionV13Tests
    {
        [Fact]
        public async Task TC_CANVAS_01_SchemaV13_OnDemandBump_LegacyPreserved_And_FailClosedFutureVersion()
        {
            var ct = TestContext.Current.CancellationToken;
            Assert.Equal(13, TemplateManifest.CanvasInteractionSchemaVersion);
            Assert.True(TemplateManifest.MaxSupportedSchemaVersion >= 13);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, typeof(TemplateManifest).Assembly.GetName().Version!.Minor);

            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-T228-V13-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();

                // 1) Plain v1 template without T2.28 features stays v1
                var legacy = new LabelTemplate
                {
                    Name = "LegacyV1",
                    Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1", Name = "文本 1", XMm = 5, YMm = 5, WidthMm = 20, HeightMm = 8,
                            Segments = new List<DataSegment> { DataSegment.Fixed("OK") }
                        }
                    }
                };
                Assert.Equal(1, TemplateManifest.ComputeRequiredSchemaVersion(legacy));
                var legacyPath = Path.Combine(tempDir, "legacy.albl");
                await repo.SaveTemplateAsync(legacyPath, new LoadedTemplate { Template = legacy }, ct: ct);
                var reloadedLegacy = await repo.LoadAsync(legacyPath, ct);
                Assert.Equal(1, reloadedLegacy.Manifest.SchemaVersion);

                // 2) Each v13 feature independently bumps schema to 13
                var withAnchor = new LabelTemplate
                {
                    Name = "Anchor",
                    Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1", XMm = 10, YMm = 10, WidthMm = 20, HeightMm = 8,
                            AnchorPoint = ElementAnchorPoint.MiddleCenter,
                            Segments = new List<DataSegment> { DataSegment.Fixed("A") }
                        }
                    }
                };
                Assert.Equal(13, TemplateManifest.ComputeRequiredSchemaVersion(withAnchor));

                var withArbitraryRot = new LabelTemplate
                {
                    Name = "ArbRot",
                    Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                    Elements = new List<LabelElement>
                    {
                        new RectElement { Id = "r1", XMm = 5, YMm = 5, WidthMm = 10, HeightMm = 10, RotationAngleDeg = 37.5 }
                    }
                };
                Assert.Equal(13, TemplateManifest.ComputeRequiredSchemaVersion(withArbitraryRot));

                var withGuide = new LabelTemplate
                {
                    Name = "Guides",
                    Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                    Guides = new List<CanvasGuide>
                    {
                        new CanvasGuide { Id = "g1", Orientation = GuideOrientation.Vertical, PositionMm = 25.0, IsLocked = true }
                    }
                };
                Assert.Equal(13, TemplateManifest.ComputeRequiredSchemaVersion(withGuide));

                // Roundtrip v13 template
                var v13Path = Path.Combine(tempDir, "v13.albl");
                await repo.SaveTemplateAsync(v13Path, new LoadedTemplate { Template = withArbitraryRot }, ct: ct);
                var reloadedV13 = await repo.LoadAsync(v13Path, ct);
                Assert.Equal(13, reloadedV13.Manifest.SchemaVersion);
                Assert.Equal(37.5, reloadedV13.Template.Elements[0].RotationAngleDeg);

                // 3) Future (> MaxSupportedSchemaVersion) fails closed
                var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var futurePath = Path.Combine(tempDir, $"v{futureVer}.albl");
                File.Copy(v13Path, futurePath, overwrite: true);
                using (var zip = System.IO.Compression.ZipFile.Open(futurePath, System.IO.Compression.ZipArchiveMode.Update))
                {
                    foreach (var entryName in new[] { "manifest.json", "template.json" })
                    {
                        var entry = zip.GetEntry(entryName)!;
                        string content;
                        using (var sr = new StreamReader(entry.Open())) content = sr.ReadToEnd();
                        content = content.Replace("\"schemaVersion\":13", $"\"schemaVersion\":{futureVer}")
                                         .Replace("\"schemaVersion\": 13", $"\"schemaVersion\": {futureVer}");
                        entry.Delete();
                        var newEntry = zip.CreateEntry(entryName);
                        using (var sw = new StreamWriter(newEntry.Open())) sw.Write(content);
                    }
                }
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex.ErrorCode);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_CANVAS_02_ElementGroups_CreateMoveScaleUngroup_And_ValidationGuards()
        {
            var tpl = new LabelTemplate
            {
                Name = "GroupTest",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "l1", Name = "层 1" },
                    new LabelLayer { Id = "l2", Name = "层 2", IsLocked = true }
                },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "e1", Name = "形状 1", LayerId = "l1", XMm = 10, YMm = 10, WidthMm = 10, HeightMm = 10 },
                    new RectElement { Id = "e2", Name = "形状 2", LayerId = "l1", XMm = 25, YMm = 10, WidthMm = 10, HeightMm = 10 },
                    new RectElement { Id = "e3", Name = "形状 3", LayerId = "l2", XMm = 40, YMm = 10, WidthMm = 10, HeightMm = 10 }
                }
            };

            // Cross-layer or locked layer rejected
            Assert.False(ElementGroupService.TryCreateGroup(tpl, new[] { "e1", "e3" }, out _, out var crossErr));
            Assert.NotNull(crossErr);

            // Single element rejected
            Assert.False(ElementGroupService.TryCreateGroup(tpl, new[] { "e1" }, out _, out _));

            // Valid same-layer group succeeds
            Assert.True(ElementGroupService.TryCreateGroup(tpl, new[] { "e1", "e2" }, out var grp, out _));
            Assert.NotNull(grp);
            Assert.Equal(13, TemplateManifest.ComputeRequiredSchemaVersion(tpl));

            // Move group shifts both members
            ElementGroupService.MoveGroup(tpl, grp!.Id, 5.0, 2.5);
            Assert.Equal(15.0, tpl.Elements[0].XMm, 3);
            Assert.Equal(30.0, tpl.Elements[1].XMm, 3);
            Assert.Equal(12.5, tpl.Elements[0].YMm, 3);

            // Scale group
            ElementGroupService.ScaleGroup(tpl, grp.Id, 2.0, 1.0, 15.0, 12.5);
            Assert.Equal(20.0, tpl.Elements[0].WidthMm, 3);
            Assert.Equal(45.0, tpl.Elements[1].XMm, 3);

            // Deleting one member cleans up group automatically
            tpl.Elements.RemoveAt(0);
            ElementGroupService.CleanupGroupsAfterElementChanges(tpl);
            Assert.Null(tpl.Groups);

            // Invalid group (missing member) fails LabelValidator
            tpl.Groups = new List<ElementGroup>
            {
                new ElementGroup { Id = "bad", Name = "坏组", MemberElementIds = new List<string> { "e2", "missing-id" } }
            };
            var val = new LabelValidator().ValidateBeforeExpand(tpl, new PrinterMediaInfo { IsAvailable = true, PaperSizeAvailable = true, PaperWidthMm = 80, PaperHeightMm = 50 }, null);
            Assert.False(val.IsValid);
            Assert.Contains(val.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);
        }

        [Fact]
        public void TC_CANVAS_04_And_08_RotationNormalization_And_PatchContractValidation()
        {
            var el = new RectElement { Id = "r1", XMm = 10, YMm = 10, WidthMm = 20, HeightMm = 10 };
            CanvasGeometryHelper.SetRotationAngle(el, 90.0);
            Assert.Equal(RotationDegrees.Deg90, el.Rotation);
            Assert.Null(el.RotationAngleDeg);

            CanvasGeometryHelper.SetRotationAngle(el, 45.0);
            Assert.Equal(45.0, el.RotationAngleDeg);
            Assert.True(CanvasGeometryHelper.IsArbitraryNonOrthogonalRotation(el));
            Assert.Equal(45.0, CanvasGeometryHelper.SnapAngle15Deg(43.0));
            Assert.Equal(0.0, CanvasGeometryHelper.SnapAngle15Deg(358.0));

            // Boundary rounding near 0 / 90 / 180 / 270 / 360 must normalize back to orthogonal enum and pass validation
            foreach (var (input, expectedRot) in new[]
            {
                (359.9999, RotationDegrees.Deg0),
                (0.0001, RotationDegrees.Deg0),
                (89.9999, RotationDegrees.Deg90),
                (179.9999, RotationDegrees.Deg180),
                (269.9999, RotationDegrees.Deg270)
            })
            {
                CanvasGeometryHelper.SetRotationAngle(el, input);
                Assert.Equal(expectedRot, el.Rotation);
                Assert.Null(el.RotationAngleDeg);
                var checkTpl = new LabelTemplate
                {
                    Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                    Elements = new List<LabelElement> { el }
                };
                Assert.Empty(ElementGroupService.ValidateCanvasInteractionMetadata(checkTpl));
            }

            // Invalid angle rejected by validator
            var badTpl = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r_bad", XMm = 5, YMm = 5, WidthMm = 10, HeightMm = 10, RotationAngleDeg = 360.0 }
                }
            };
            var issues = ElementGroupService.ValidateCanvasInteractionMetadata(badTpl);
            Assert.NotEmpty(issues);

            // MCP/AI patch contract roundtrip for anchorPoint, rotationAngleDeg, guides, groups
            var patchTarget = new LabelTemplate
            {
                Name = "PatchV13",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "a", XMm = 5, YMm = 5, WidthMm = 10, HeightMm = 10 },
                    new RectElement { Id = "b", XMm = 20, YMm = 5, WidthMm = 10, HeightMm = 10 }
                }
            };
            var patchJson = JsonDocument.Parse(@"{
                ""patchElements"": [
                    { ""id"": ""a"", ""anchorPoint"": ""MiddleCenter"", ""rotationAngleDeg"": 30 }
                ],
                ""guides"": [
                    { ""id"": ""g1"", ""orientation"": ""Vertical"", ""positionMm"": 30.0, ""isLocked"": true }
                ],
                ""groups"": [
                    { ""id"": ""grp1"", ""name"": ""编组 1"", ""memberElementIds"": [""a"", ""b""] }
                ]
            }").RootElement;
            TemplateEditingHelper.ApplyPatch(patchTarget, patchJson);
            Assert.Equal(ElementAnchorPoint.MiddleCenter, patchTarget.Elements[0].AnchorPoint);
            Assert.Equal(30.0, patchTarget.Elements[0].RotationAngleDeg);
            Assert.Single(patchTarget.Guides!);
            Assert.Single(patchTarget.Groups!);
        }
    }
}
