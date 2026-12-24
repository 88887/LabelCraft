using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Mcp.Security;
using LabelCraft.Mcp.Services;
using Xunit;

namespace LabelCraft.Mcp.Tests
{
    public sealed class McpSchemaAndPatchEnhancementTests
    {
        [Fact]
        public async Task RelativeSubPathWritesInsideWorkspaceAndOutsideAbsolutePathStillRejected()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // 1. Relative path with subdirectory writes cleanly inside configured workspace root
            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sub/demo.albl",
                template = McpTestHelpers.CreateSampleTemplateDto("SubDir Label")
            }), CancellationToken.None);

            Assert.False(createRes.IsError);
            var expectedDiskPath = ws.PathInRoot(Path.Combine("sub", "demo.albl"));
            Assert.True(File.Exists(expectedDiskPath));

            var inspectRes = await dispatcher.CallToolAsync("inspect_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sub/demo.albl"
            }), CancellationToken.None);
            Assert.False(inspectRes.IsError);
            using (var doc = McpTestHelpers.ParseToolTextPayload(inspectRes))
            {
                Assert.Equal("SubDir Label", doc.RootElement.GetProperty("template").GetProperty("name").GetString());
            }

            // 2. Absolute path outside workspace whitelist MUST still be rejected
            var outsidePath = ws.PathInSibling("outside_forbidden.albl");
            var outsideRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = outsidePath,
                template = McpTestHelpers.CreateSampleTemplateDto("Outside Label")
            }), CancellationToken.None);

            Assert.True(outsideRes.IsError);
            Assert.False(File.Exists(outsidePath));
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(outsideRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.DoesNotContain(ws.SiblingRoot, msg, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public async Task PatchElementsSupportsAllRealElementPropertiesAndRejectsUnknownOrTypeChange()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));
            var repo = new AlblTemplateRepository();

            // Create a template with text, barcode, and rect elements
            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "full_patch.albl",
                template = new
                {
                    name = "Full Patch Label",
                    page = new { labelWidthMm = 80.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = new object[]
                    {
                        new { id = "f_pn", displayName = "PN", sourceType = "ManualInput", sdkFieldName = "PN", isRequired = true, defaultValue = "ABC12345" }
                    },
                    elements = new object[]
                    {
                        new
                        {
                            type = "text",
                            id = "el_txt",
                            name = "主标题",
                            xMm = 4.0,
                            yMm = 3.0,
                            widthMm = 50.0,
                            heightMm = 10.0,
                            fontFamily = "Arial",
                            fontSizePt = 10.0,
                            segments = new object[]
                            {
                                new { isFieldReference = false, value = "PN: " },
                                new { isFieldReference = true, value = "f_pn" }
                            }
                        },
                        new
                        {
                            type = "barcode",
                            id = "el_bc",
                            name = "主条码",
                            xMm = 4.0,
                            yMm = 15.0,
                            widthMm = 54.0,
                            heightMm = 20.0,
                            symbology = "Code128",
                            showHumanReadableText = true,
                            segments = new object[]
                            {
                                new { isFieldReference = true, value = "f_pn" }
                            }
                        },
                        new
                        {
                            type = "rect",
                            id = "el_shape",
                            name = "装饰框",
                            xMm = 62.0,
                            yMm = 10.0,
                            widthMm = 14.0,
                            heightMm = 14.0,
                            strokeThicknessMm = 0.4,
                            cornerRadiusMm = 0.0
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(createRes.IsError);
            string fp1;
            using (var createDoc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                fp1 = createDoc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            // Patch properties previously blocked by manual whitelist (hriIsBold, code128CodeSet, hriAlignment, shapeKind, dashStyle, isFilled, sides, lineSpacing, alignment)
            var patchRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "full_patch.albl",
                expectedDesignFingerprint = fp1,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new
                        {
                            id = "el_bc",
                            hriIsBold = true,
                            code128CodeSet = "CodeSetB",
                            hriAlignment = "Left"
                        },
                        new
                        {
                            id = "el_shape",
                            shapeKind = "RegularPolygon",
                            dashStyle = "Dash",
                            isFilled = true,
                            sides = 6
                        },
                        new
                        {
                            id = "el_txt",
                            lineSpacing = 1.35,
                            alignment = "Center"
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(patchRes.IsError);
            string fp2;
            using (var patchDoc = McpTestHelpers.ParseToolTextPayload(patchRes))
            {
                fp2 = patchDoc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            var loaded = await repo.LoadAsync(ws.PathInRoot("full_patch.albl"), TestContext.Current.CancellationToken);
            var bc = Assert.IsType<BarcodeElement>(loaded.Template.Elements.Single(e => e.Id == "el_bc"));
            Assert.True(bc.HriIsBold);
            Assert.Equal(Code128CodeSetMode.CodeSetB, bc.Code128CodeSet);
            Assert.Equal(BarcodeHriAlignment.Left, bc.HriAlignment);
            Assert.Equal(54.0, bc.WidthMm); // Unpatched property preserved

            var shape = Assert.IsType<RectElement>(loaded.Template.Elements.Single(e => e.Id == "el_shape"));
            Assert.Equal(ShapeKind.RegularPolygon, shape.ShapeKind);
            Assert.Equal(ShapeDashStyle.Dash, shape.DashStyle);
            Assert.True(shape.IsFilled);
            Assert.Equal(6, shape.Sides);

            var txt = Assert.IsType<TextElement>(loaded.Template.Elements.Single(e => e.Id == "el_txt"));
            Assert.Equal(1.35, txt.LineSpacing);
            Assert.Equal(TextAlignment.Center, txt.Alignment);

            // Unknown property MUST still be rejected with sanitized field/path hint
            var badPropRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "full_patch.albl",
                expectedDesignFingerprint = fp2,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new { id = "el_shape", nonExistentProp = 123 }
                    }
                }
            }), CancellationToken.None);

            Assert.True(badPropRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(badPropRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.Contains("nonExistentProp", msg, StringComparison.Ordinal);
                Assert.Contains("get_label_schema", msg, StringComparison.Ordinal);
                Assert.DoesNotContain(ws.Root, msg, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("at ", msg, StringComparison.Ordinal);
            }

            // Attempting to change element type in patchElements MUST be rejected
            var badTypeRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "full_patch.albl",
                expectedDesignFingerprint = fp2,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new { id = "el_shape", type = "text" }
                    }
                }
            }), CancellationToken.None);

            Assert.True(badTypeRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(badTypeRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                Assert.Contains("el_shape", errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty, StringComparison.Ordinal);
            }
        }

        [Fact]
        public async Task CreateAndUpdateStripTotalRowWidthMmAndReturnSanitizedFieldErrorsAndValidationTarget()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // 1. create_label with read-only page.totalRowWidthMm succeeds seamlessly
            var createWithComputedRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "computed_prop.albl",
                template = new
                {
                    name = "Computed Prop Test",
                    page = new
                    {
                        labelWidthMm = 80.0,
                        labelHeightMm = 50.0,
                        columns = 2,
                        columnGapMm = 2.0,
                        rowGapMm = 0.0,
                        totalRowWidthMm = 162.0
                    },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "text",
                            id = "el_t1",
                            name = "标签标题",
                            xMm = 4.0,
                            yMm = 4.0,
                            widthMm = 60.0,
                            heightMm = 10.0,
                            fontFamily = "Arial",
                            fontSizePt = 10.0,
                            segments = new object[] { new { isFieldReference = false, value = "OK" } }
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(createWithComputedRes.IsError);
            string fp;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createWithComputedRes))
            {
                fp = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            // update_label with patch.page.totalRowWidthMm also succeeds
            var updateWithComputedRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "computed_prop.albl",
                expectedDesignFingerprint = fp,
                patch = new
                {
                    page = new { labelWidthMm = 85.0, totalRowWidthMm = 172.0 }
                }
            }), CancellationToken.None);
            Assert.False(updateWithComputedRes.IsError);

            // 2. create_label with mistyped property name (strokeWidthMm instead of strokeThicknessMm) reports exact property & sanitized path
            var badFieldRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "bad_prop.albl",
                template = new
                {
                    name = "Bad Prop",
                    page = new { labelWidthMm = 80.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "rect",
                            id = "el_r1",
                            xMm = 2.0,
                            yMm = 2.0,
                            widthMm = 20.0,
                            heightMm = 10.0,
                            strokeWidthMm = 0.5
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.True(badFieldRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(badFieldRes))
            {
                Assert.Equal("INVALID_ARGUMENT", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.Contains("strokeWidthMm", msg, StringComparison.Ordinal);
                Assert.Contains("$.elements[0]", msg, StringComparison.Ordinal);
                Assert.Contains("get_label_schema", msg, StringComparison.Ordinal);
                Assert.DoesNotContain(":\\", msg, StringComparison.Ordinal);
                Assert.DoesNotContain("at ", msg, StringComparison.Ordinal);
            }

            // 3. Validation error (text overflow) includes clear element ID & name in both message and validationErrors
            var overflowRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "overflow.albl",
                template = new
                {
                    name = "Overflow Label",
                    page = new { labelWidthMm = 80.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "text",
                            id = "el_tiny_box",
                            name = "过小文本框",
                            xMm = 4.0,
                            yMm = 4.0,
                            widthMm = 8.0,
                            heightMm = 3.0,
                            fontFamily = "Arial",
                            fontSizePt = 18.0,
                            segments = new object[] { new { isFieldReference = false, value = "VERY LONG TEXT OVERFLOWING TINY BOX" } }
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.True(overflowRes.IsError);
            using (var errDoc = McpTestHelpers.ParseToolTextPayload(overflowRes))
            {
                Assert.Equal("TEXT_OVERFLOW", errDoc.RootElement.GetProperty("errorCode").GetString());
                var msg = errDoc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                Assert.Contains("el_tiny_box", msg, StringComparison.Ordinal);
                Assert.Contains("过小文本框", msg, StringComparison.Ordinal);
                var issues = errDoc.RootElement.GetProperty("validationErrors").EnumerateArray().ToList();
                Assert.NotEmpty(issues);
                Assert.Equal("el_tiny_box", issues[0].GetProperty("elementId").GetString());
            }
        }

        [Fact]
        public async Task ToolsListAndGetLabelSchemaExposeAllFiveElementTypesAndRelativePathGuidance()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // 1. tools/list checks
            var tools = dispatcher.ListTools();
            var pathTools = new[]
            {
                ("inspect_label", "templatePath"),
                ("create_label", "templatePath"),
                ("update_label", "templatePath"),
                ("render_label_preview", "templatePath"),
                ("print_label", "templatePath"),
                ("analyze_bartender_template", "sourcePath"),
                ("convert_bartender_template", "sourcePath"),
                ("convert_bartender_template", "outputPath")
            };

            foreach (var (toolName, propName) in pathTools)
            {
                var tool = tools.Single(t => t.Name == toolName);
                var desc = tool.InputSchema.GetProperty("properties").GetProperty(propName).GetProperty("description").GetString() ?? string.Empty;
                Assert.Contains("相对文件名", desc, StringComparison.Ordinal);
                Assert.Contains("外部临时目录", desc, StringComparison.Ordinal);
            }

            // create_label inputSchema contains template & 5 element types in elements.items.oneOf
            var createTool = tools.Single(t => t.Name == "create_label");
            var tplProps = createTool.InputSchema.GetProperty("properties").GetProperty("template").GetProperty("properties");
            Assert.True(tplProps.TryGetProperty("name", out _));
            Assert.True(tplProps.TryGetProperty("page", out _));
            Assert.True(tplProps.TryGetProperty("calibrationOffset", out _));
            Assert.True(tplProps.TryGetProperty("fields", out _));
            Assert.True(tplProps.TryGetProperty("elements", out var elementsSchema));

            var oneOf = elementsSchema.GetProperty("items").GetProperty("oneOf").EnumerateArray().ToList();
            var definedTypes = oneOf.Select(x => x.GetProperty("properties").GetProperty("type").GetProperty("const").GetString()).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(5, definedTypes.Count);
            Assert.Contains("text", definedTypes);
            Assert.Contains("barcode", definedTypes);
            Assert.Contains("line", definedTypes);
            Assert.Contains("rect", definedTypes);
            Assert.Contains("image", definedTypes);

            // 2. get_label_schema checks
            var schemaRes = await dispatcher.CallToolAsync("get_label_schema", null, CancellationToken.None);
            Assert.False(schemaRes.IsError);
            using var schemaDoc = McpTestHelpers.ParseToolTextPayload(schemaRes);
            var schema = schemaDoc.RootElement.GetProperty("schema");

            Assert.Contains("demo.albl", schema.GetProperty("pathUsageGuidance").GetString() ?? string.Empty, StringComparison.Ordinal);

            var editable = schema.GetProperty("editableProperties");
            Assert.True(editable.TryGetProperty("page", out _));
            Assert.True(editable.TryGetProperty("fields", out _));
            Assert.True(editable.TryGetProperty("segments", out _));

            var elEditable = editable.GetProperty("elements");
            var textProps = elEditable.GetProperty("text").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
            var bcProps = elEditable.GetProperty("barcode").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
            var lineProps = elEditable.GetProperty("line").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
            var rectProps = elEditable.GetProperty("rect").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
            var imgProps = elEditable.GetProperty("image").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);

            Assert.Contains("fontFamily", textProps);
            Assert.Contains("lineSpacing", textProps);
            Assert.Contains("symbology", bcProps);
            Assert.Contains("xDimensionMm", bcProps);
            Assert.Contains("hriIsBold", bcProps);
            Assert.Contains("code128CodeSet", bcProps);
            Assert.Contains("strokeThicknessMm", lineProps);
            Assert.Contains("strokeThicknessMm", rectProps);
            Assert.Contains("cornerRadiusMm", rectProps);
            Assert.Contains("shapeKind", rectProps);
            Assert.Contains("sides", rectProps);
            Assert.Contains("assetFileName", imgProps);

            var examples = schema.GetProperty("elementExamples");
            Assert.True(examples.TryGetProperty("text", out _));
            Assert.True(examples.TryGetProperty("barcode", out _));
            Assert.True(examples.TryGetProperty("line", out _));
            Assert.True(examples.TryGetProperty("rect", out _));
            Assert.True(examples.TryGetProperty("image", out _));
        }

        [Fact]
        public async Task T3_6_RC1_MaliciousPathShapedPropertyNameAndElementId_AreSanitizedInErrors()
        {
            using var ws = new TempWorkspace();
            var dispatcher = new McpLabelToolDispatcher(new WorkspacePathGuard(ws.Root), logger: new FileDiagnosticLogger(ws.LogDir));

            // Create template whose element ID itself looks like a host file path
            var pathLikeElementId = @"C:\Users\secret_user\private_el_1";
            var createRes = await dispatcher.CallToolAsync("create_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sanitize_test.albl",
                template = new
                {
                    name = "Sanitize Test",
                    page = new { labelWidthMm = 80.0, labelHeightMm = 50.0, columns = 1, columnGapMm = 0.0, rowGapMm = 0.0 },
                    calibrationOffset = new { offsetXMm = 0.0, offsetYMm = 0.0 },
                    fields = Array.Empty<object>(),
                    elements = new object[]
                    {
                        new
                        {
                            type = "text",
                            id = pathLikeElementId,
                            name = "文本 1",
                            xMm = 4.0,
                            yMm = 4.0,
                            widthMm = 60.0,
                            heightMm = 10.0,
                            fontFamily = "Arial",
                            fontSizePt = 10.0,
                            segments = new object[] { new { isFieldReference = false, value = "OK" } }
                        }
                    }
                }
            }), CancellationToken.None);

            Assert.False(createRes.IsError);
            string fp;
            using (var doc = McpTestHelpers.ParseToolTextPayload(createRes))
            {
                fp = doc.RootElement.GetProperty("designFingerprint").GetString()!;
            }

            // 1. Malicious path-shaped unknown property name in patch.page must NOT echo the path
            var maliciousPagePropJson = """
            {
              "templatePath": "sanitize_test.albl",
              "expectedDesignFingerprint": "__FP__",
              "patch": {
                "page": {
                  "C:\\Users\\secret_user\\leak.txt": 123
                }
              }
            }
            """.Replace("__FP__", fp);
            using (var argDoc = JsonDocument.Parse(maliciousPagePropJson))
            {
                var res = await dispatcher.CallToolAsync("update_label", argDoc.RootElement, CancellationToken.None);
                Assert.True(res.IsError);
                var rawText = res.Content[0].Text!;
                Assert.DoesNotContain(@"C:\Users", rawText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret_user", rawText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("leak.txt", rawText, StringComparison.OrdinalIgnoreCase);
            }

            // 2. Patching the path-shaped element ID with an invalid property must NOT echo the path-shaped element ID
            var badElPatchRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sanitize_test.albl",
                expectedDesignFingerprint = fp,
                patch = new
                {
                    patchElements = new object[]
                    {
                        new { id = pathLikeElementId, fontSizePt = "not_a_number" }
                    }
                }
            }), CancellationToken.None);
            Assert.True(badElPatchRes.IsError);
            var badElText = badElPatchRes.Content[0].Text!;
            Assert.DoesNotContain(@"C:\Users", badElText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret_user", badElText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("private_el_1", badElText, StringComparison.OrdinalIgnoreCase);

            // 3. Type-change error, text non-string error, and missing elementId error must NOT echo path-shaped IDs
            var typeChangeRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sanitize_test.albl",
                expectedDesignFingerprint = fp,
                patch = new { patchElements = new object[] { new { id = pathLikeElementId, type = "barcode" } } }
            }), CancellationToken.None);
            Assert.True(typeChangeRes.IsError);
            Assert.DoesNotContain("secret_user", typeChangeRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("private_el_1", typeChangeRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);

            var badTextTypeRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sanitize_test.albl",
                expectedDesignFingerprint = fp,
                patch = new { patchElements = new object[] { new { id = pathLikeElementId, text = 12345 } } }
            }), CancellationToken.None);
            Assert.True(badTextTypeRes.IsError);
            Assert.DoesNotContain("secret_user", badTextTypeRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("private_el_1", badTextTypeRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);

            var missingPathIdRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sanitize_test.albl",
                expectedDesignFingerprint = fp,
                patch = new { patchElements = new object[] { new { id = @"C:\Users\secret_user\missing_el", fontSizePt = 12.0 } } }
            }), CancellationToken.None);
            Assert.True(missingPathIdRes.IsError);
            Assert.DoesNotContain("secret_user", missingPathIdRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("missing_el", missingPathIdRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);

            var missingUnixPathIdRes = await dispatcher.CallToolAsync("update_label", McpTestHelpers.ToJsonElement(new
            {
                templatePath = "sanitize_test.albl",
                expectedDesignFingerprint = fp,
                patch = new { patchElements = new object[] { new { id = "/home/secret_user/unix_missing_el", fontSizePt = 12.0 } } }
            }), CancellationToken.None);
            Assert.True(missingUnixPathIdRes.IsError);
            Assert.DoesNotContain("/home", missingUnixPathIdRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret_user", missingUnixPathIdRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("unix_missing_el", missingUnixPathIdRes.Content[0].Text!, StringComparison.OrdinalIgnoreCase);
        }
    }
}
