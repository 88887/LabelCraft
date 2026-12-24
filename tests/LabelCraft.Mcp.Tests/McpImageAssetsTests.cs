using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpImageAssetsTests
    {
        private static byte[] CreateSolidPngBytes(int width, int height, SKColor color)
        {
            using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(color);
            }
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static int CountDarkPixelsInRect(SKBitmap bmp, int x0, int y0, int x1, int y1)
        {
            var clampedX0 = Math.Max(0, x0);
            var clampedY0 = Math.Max(0, y0);
            var clampedX1 = Math.Min(bmp.Width - 1, x1);
            var clampedY1 = Math.Min(bmp.Height - 1, y1);
            var darkCount = 0;
            for (var y = clampedY0; y <= clampedY1; y++)
            {
                for (var x = clampedX0; x <= clampedX1; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.Red < 80 && px.Green < 80 && px.Blue < 80)
                    {
                        darkCount++;
                    }
                }
            }
            return darkCount;
        }

        [Fact]
        public async Task CreateLabel_EmbedsAssetsViaBase64DataUriAndWorkspaceFilePath_AndRendersNonBlankPixels()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();

            var base64PngBytes = CreateSolidPngBytes(40, 40, SKColors.Black);
            var dataUriPngBytes = CreateSolidPngBytes(32, 32, new SKColor(20, 20, 20));
            var filePngBytes = CreateSolidPngBytes(48, 48, SKColors.Black);

            var logosDir = ws.PathInRoot("logos");
            Directory.CreateDirectory(logosDir);
            File.WriteAllBytes(Path.Combine(logosDir, "rohs.png"), filePngBytes);

            var createArgs = McpTestHelpers.ToJsonElement(new
            {
                templatePath = "with_images.albl",
                previewDpi = 203,
                assets = new Dictionary<string, object>
                {
                    ["logo.png"] = new { base64 = Convert.ToBase64String(base64PngBytes) },
                    ["ce.png"] = "data:image/png;base64," + Convert.ToBase64String(dataUriPngBytes),
                    ["rohs.png"] = new { filePath = "logos/rohs.png" }
                },
                template = new
                {
                    name = "Image Label",
                    page = new { labelWidthMm = 60.0, labelHeightMm = 40.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "image",
                            id = "el_logo",
                            name = "Logo",
                            xMm = 5.0,
                            yMm = 5.0,
                            widthMm = 15.0,
                            heightMm = 15.0,
                            assetFileName = "logo.png",
                            keepAspectRatio = true
                        },
                        new
                        {
                            type = "image",
                            id = "el_ce",
                            name = "CE",
                            xMm = 22.0,
                            yMm = 5.0,
                            widthMm = 12.0,
                            heightMm = 12.0,
                            assetFileName = "ce.png",
                            keepAspectRatio = true
                        },
                        new
                        {
                            type = "image",
                            id = "el_rohs",
                            name = "RoHS",
                            xMm = 38.0,
                            yMm = 5.0,
                            widthMm = 15.0,
                            heightMm = 15.0,
                            assetFileName = "rohs.png",
                            keepAspectRatio = true
                        }
                    }
                }
            });

            var createRes = await dispatcher.CallToolAsync("create_label", createArgs, CancellationToken.None);
            Assert.False(createRes.IsError);
            Assert.Equal(2, createRes.Content.Count);

            int widthPx, heightPx;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                Assert.True(doc.RootElement.GetProperty("succeeded").GetBoolean());
                widthPx = doc.RootElement.GetProperty("widthPx").GetInt32();
                heightPx = doc.RootElement.GetProperty("heightPx").GetInt32();
                var assetNames = doc.RootElement.GetProperty("assetNames").EnumerateArray().Select(e => e.GetString()).ToList();
                Assert.Equal(new[] { "ce.png", "logo.png", "rohs.png" }, assetNames);
            }

            // Reopen .albl from disk and verify embedded assets bytes are intact
            var loaded = await repo.LoadAsync(ws.PathInRoot("with_images.albl"), TestContext.Current.CancellationToken);
            Assert.Equal(3, loaded.Assets.Count);
            Assert.Equal(base64PngBytes, loaded.Assets["logo.png"]);
            Assert.Equal(dataUriPngBytes, loaded.Assets["ce.png"]);
            Assert.Equal(filePngBytes, loaded.Assets["rohs.png"]);

            // Verify returned preview PNG is non-blank and contains dark pixels in each ImageElement region
            using var previewBmp = McpTestHelpers.AssertValidPngBase64(createRes.Content[1].Data, widthPx, heightPx);
            var pxPerMm = 203.0 / 25.4;
            var logoDark = CountDarkPixelsInRect(previewBmp, (int)(6 * pxPerMm), (int)(6 * pxPerMm), (int)(18 * pxPerMm), (int)(18 * pxPerMm));
            var ceDark = CountDarkPixelsInRect(previewBmp, (int)(23 * pxPerMm), (int)(6 * pxPerMm), (int)(32 * pxPerMm), (int)(15 * pxPerMm));
            var rohsDark = CountDarkPixelsInRect(previewBmp, (int)(39 * pxPerMm), (int)(6 * pxPerMm), (int)(51 * pxPerMm), (int)(18 * pxPerMm));
            Assert.True(logoDark > 100, $"Expected logo image region to contain dark pixels, got {logoDark}");
            Assert.True(ceDark > 100, $"Expected CE image region to contain dark pixels, got {ceDark}");
            Assert.True(rohsDark > 100, $"Expected RoHS image region to contain dark pixels, got {rohsDark}");

            // Overwrite=true without passing assets preserves existing embedded assets
            var overwriteRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "with_images.albl",
                overwrite = true,
                template = new
                {
                    name = "Image Label Overwritten",
                    page = new { labelWidthMm = 60.0, labelHeightMm = 40.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "image",
                            id = "el_logo",
                            name = "Logo",
                            xMm = 5.0,
                            yMm = 5.0,
                            widthMm = 15.0,
                            heightMm = 15.0,
                            assetFileName = "logo.png",
                            keepAspectRatio = true
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(overwriteRes.IsError);
            var reloadedAfterOverwrite = await repo.LoadAsync(ws.PathInRoot("with_images.albl"), TestContext.Current.CancellationToken);
            Assert.Equal(base64PngBytes, reloadedAfterOverwrite.Assets["logo.png"]);
        }

        [Fact]
        public async Task UpdateLabel_SupportsUpsertAssetsAndRemoveAssetNames_AndRejectsRemovingReferencedAsset()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();

            var img1Bytes = CreateSolidPngBytes(24, 24, SKColors.Black);
            var img2Bytes = CreateSolidPngBytes(36, 36, new SKColor(10, 10, 10));
            var img1ReplacementBytes = CreateSolidPngBytes(28, 28, new SKColor(30, 30, 30));

            File.WriteAllBytes(ws.PathInRoot("badge.png"), img2Bytes);

            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "update_assets.albl",
                assets = new Dictionary<string, object>
                {
                    ["logo.png"] = Convert.ToBase64String(img1Bytes)
                },
                template = new
                {
                    name = "Update Assets Label",
                    page = new { labelWidthMm = 60.0, labelHeightMm = 40.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "image",
                            id = "el_logo",
                            name = "Logo",
                            xMm = 4.0,
                            yMm = 4.0,
                            widthMm = 15.0,
                            heightMm = 15.0,
                            assetFileName = "logo.png",
                            keepAspectRatio = true
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(createRes.IsError);
            string fp1;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                fp1 = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            // 1. Attempting to remove still-referenced logo.png MUST fail-closed
            var removeReferencedRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "update_assets.albl",
                expectedDesignFingerprint = fp1,
                patch = new
                {
                    removeAssetNames = new[] { "logo.png" }
                }
            }), CancellationToken.None);

            Assert.True(removeReferencedRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(removeReferencedRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.Contains("logo.png", msg, StringComparison.Ordinal);
                Assert.Contains("el_logo", msg, StringComparison.Ordinal);
            }

            // 2. Upsert replacement logo.png + add new badge.png (via filePath) and reference badge.png
            var upsertRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "update_assets.albl",
                expectedDesignFingerprint = fp1,
                patch = new
                {
                    upsertAssets = new Dictionary<string, object>
                    {
                        ["logo.png"] = new { base64 = Convert.ToBase64String(img1ReplacementBytes) },
                        ["badge.png"] = new { filePath = "badge.png" }
                    },
                    upsertElements = new object[]
                    {
                        new
                        {
                            type = "image",
                            id = "el_badge",
                            name = "Badge",
                            xMm = 24.0,
                            yMm = 4.0,
                            widthMm = 15.0,
                            heightMm = 15.0,
                            assetFileName = "badge.png",
                            keepAspectRatio = true
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(upsertRes.IsError);
            string fp2;
            using (var doc = McpTestHelpers.ParseToolTextPayload(upsertRes))
            {
                fp2 = doc.RootElement.GetProperty("designFingerprint").GetString()!;
                Assert.NotEqual(fp1, fp2);
            }

            var loadedAfterUpsert = await repo.LoadAsync(ws.PathInRoot("update_assets.albl"), TestContext.Current.CancellationToken);
            Assert.Equal(2, loadedAfterUpsert.Assets.Count);
            Assert.Equal(img1ReplacementBytes, loadedAfterUpsert.Assets["logo.png"]);
            Assert.Equal(img2Bytes, loadedAfterUpsert.Assets["badge.png"]);

            // 3. Remove el_logo AND removeAssetNames ["logo.png"] in the same patch => succeeds!
            var removeBothRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "update_assets.albl",
                expectedDesignFingerprint = fp2,
                patch = new
                {
                    removeElementIds = new[] { "el_logo" },
                    removeAssetNames = new[] { "logo.png" }
                }
            }), CancellationToken.None);

            Assert.False(removeBothRes.IsError);
            var loadedAfterRemove = await repo.LoadAsync(ws.PathInRoot("update_assets.albl"), TestContext.Current.CancellationToken);
            Assert.Single(loadedAfterRemove.Assets);
            Assert.False(loadedAfterRemove.Assets.ContainsKey("logo.png"));
            Assert.True(loadedAfterRemove.Assets.ContainsKey("badge.png"));
        }

        [Fact]
        public async Task MissingReferencedImageAsset_IsRejectedFailClosedWithoutWritingDisk_InCreateAndUpdate()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // 1. create_label with ImageElement referencing missing asset => rejected, NO file written
            var missingCreatePath = ws.PathInRoot("missing_img.albl");
            var createMissingRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "missing_img.albl",
                template = new
                {
                    name = "Missing Img",
                    page = new { labelWidthMm = 60.0, labelHeightMm = 40.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "image",
                            id = "el_missing_logo",
                            name = "Logo",
                            xMm = 4.0,
                            yMm = 4.0,
                            widthMm = 15.0,
                            heightMm = 15.0,
                            assetFileName = "not_provided.png",
                            keepAspectRatio = true
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.True(createMissingRes.IsError);
            Assert.False(File.Exists(missingCreatePath));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(createMissingRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.Contains("el_missing_logo", msg, StringComparison.Ordinal);
                Assert.Contains("not_provided.png", msg, StringComparison.Ordinal);
                Assert.Contains("assets", msg, StringComparison.Ordinal);
            }

            // 2. update_label adding ImageElement referencing non-existent asset => rejected, original file untouched
            var baseCreateRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "base_no_img.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("Base No Img", includeSerial: false)
            }), CancellationToken.None);
            Assert.False(baseCreateRes.IsError);
            string baseFp;
            using (var doc = McpTestHelpers.ParseToolTextPayload(baseCreateRes))
            {
                baseFp = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }
            var hashBefore = McpTestHelpers.ComputeFileSha256(ws.PathInRoot("base_no_img.albl"));

            var updateMissingRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "base_no_img.albl",
                expectedDesignFingerprint = baseFp,
                patch = new
                {
                    upsertElements = new object[]
                    {
                        new
                        {
                            type = "image",
                            id = "el_ghost_img",
                            name = "Ghost",
                            xMm = 50.0,
                            yMm = 4.0,
                            widthMm = 12.0,
                            heightMm = 12.0,
                            assetFileName = "ghost.png",
                            keepAspectRatio = true
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.True(updateMissingRes.IsError);
            Assert.Equal(hashBefore, McpTestHelpers.ComputeFileSha256(ws.PathInRoot("base_no_img.albl")));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(updateMissingRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.Contains("el_ghost_img", msg, StringComparison.Ordinal);
                Assert.Contains("ghost.png", msg, StringComparison.Ordinal);
                Assert.Contains("upsertAssets", msg, StringComparison.Ordinal);
            }
        }

        [Fact]
        public async Task AssetSecurityAndValidation_OutsideFilePathCorruptBase64AndInvalidDescriptors_FailClosedAndSanitized()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // Put a real PNG outside the workspace root (in sibling directory)
            var outsidePngPath = ws.PathInSibling("secret_logo.png");
            File.WriteAllBytes(outsidePngPath, CreateSolidPngBytes(16, 16, SKColors.Black));

            var templateWithLogo = new
            {
                name = "Sec Test",
                page = new { labelWidthMm = 60.0, labelHeightMm = 40.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                fields = Array.Empty<object>(),
                elements = new object[]
                {
                    new
                    {
                        type = "image",
                        id = "el_img",
                        name = "Logo",
                        xMm = 4.0,
                        yMm = 4.0,
                        widthMm = 12.0,
                        heightMm = 12.0,
                        assetFileName = "logo.png",
                        keepAspectRatio = true
                    }
                }
            };

            // 1. Outside workspace absolute path => fail-closed & path sanitized
            var outsideAbsRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sec_abs.albl",
                assets = new Dictionary<string, object>
                {
                    ["logo.png"] = new { filePath = outsidePngPath }
                },
                template = templateWithLogo
            }), CancellationToken.None);

            Assert.True(outsideAbsRes.IsError);
            Assert.False(File.Exists(ws.PathInRoot("sec_abs.albl")));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(outsideAbsRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var raw = outsideAbsRes.Content[0].Text ?? string.Empty;
                Assert.DoesNotContain(ws.SiblingRoot, raw, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret_logo.png", raw, StringComparison.OrdinalIgnoreCase);
            }

            // 2. Relative traversal outside workspace => fail-closed
            var outsideRelRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sec_rel.albl",
                assets = new Dictionary<string, object>
                {
                    ["logo.png"] = new { filePath = "../ws_sibling/secret_logo.png" }
                },
                template = templateWithLogo
            }), CancellationToken.None);

            Assert.True(outsideRelRes.IsError);
            Assert.False(File.Exists(ws.PathInRoot("sec_rel.albl")));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(outsideRelRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 3. Valid Base64 of non-image bytes => SKBitmap.Decode fails => fail-closed INVALID_ARGUMENT
            var corruptBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("this is definitely not a png image"));
            var corruptRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sec_corrupt.albl",
                assets = new Dictionary<string, object>
                {
                    ["logo.png"] = corruptBase64
                },
                template = templateWithLogo
            }), CancellationToken.None);

            Assert.True(corruptRes.IsError);
            Assert.False(File.Exists(ws.PathInRoot("sec_corrupt.albl")));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(corruptRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 4. Unknown property in asset descriptor object => rejected
            var validPngBase64 = Convert.ToBase64String(CreateSolidPngBytes(16, 16, SKColors.Black));
            var unknownPropRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sec_unknown.albl",
                assets = new Dictionary<string, object>
                {
                    ["logo.png"] = new { base64 = validPngBase64, unexpected = true }
                },
                template = templateWithLogo
            }), CancellationToken.None);

            Assert.True(unknownPropRes.IsError);
            Assert.False(File.Exists(ws.PathInRoot("sec_unknown.albl")));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(unknownPropRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 5. Path-shaped malicious asset key => rejected and sanitized
            var badKeyRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sec_badkey.albl",
                assets = new Dictionary<string, object>
                {
                    [@"C:\Users\secret_user\evil.png"] = validPngBase64
                },
                template = templateWithLogo
            }), CancellationToken.None);

            Assert.True(badKeyRes.IsError);
            Assert.False(File.Exists(ws.PathInRoot("sec_badkey.albl")));
            var badKeyRaw = badKeyRes.Content[0].Text ?? string.Empty;
            Assert.DoesNotContain("secret_user", badKeyRaw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("evil.png", badKeyRaw, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ToolSchemasAndGetLabelSchema_DeclareAssetsAndUpdatePatchAssetFields()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            var tools = dispatcher.ListTools();
            var createTool = tools.Single(t => t.Name == "create_label");
            var createProps = createTool.InputSchema.GetProperty("properties");
            Assert.True(createProps.TryGetProperty("assets", out _));

            var updateTool = tools.Single(t => t.Name == "update_label");
            var patchProps = updateTool.InputSchema.GetProperty("properties").GetProperty("patch").GetProperty("properties");
            Assert.True(patchProps.TryGetProperty("upsertAssets", out _));
            Assert.True(patchProps.TryGetProperty("removeAssetNames", out _));

            var schemaRes = await dispatcher.CallToolAsync("get_label_schema", null, CancellationToken.None);
            Assert.False(schemaRes.IsError);
            using var doc = McpTestHelpers.ParseToolTextPayload(schemaRes);
            var schema = doc.RootElement.GetProperty("schema");
            var patchFields = schema.GetProperty("updatePatchFields").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
            Assert.Contains("upsertAssets", patchFields);
            Assert.Contains("removeAssetNames", patchFields);
            Assert.True(schema.TryGetProperty("imageAssets", out var imageAssets));
            Assert.Equal("assets", imageAssets.GetProperty("createParameter").GetString());
        }
    }
}
