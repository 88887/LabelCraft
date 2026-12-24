using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using Xunit;

namespace LabelCraft.Core.Tests
{
    public sealed class AlblTemplateRepositoryTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly AlblTemplateRepository _repo = new AlblTemplateRepository();

        public AlblTemplateRepositoryTests()
        {
            _tempRoot = Path.Combine(AppContext.BaseDirectory, "test-scratch", "T1_2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }

        [Fact]
        public async Task TC_FILE_01_EmbeddedImageSurvivesOriginalDeletionAndCopy_AndDeduplicatesByHash()
        {
            var logoPath = Path.Combine(_tempRoot, "logo.png");
            var fakePngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03, 0x04 };
            File.WriteAllBytes(logoPath, fakePngBytes);

            var loaded = CreateSampleTemplate();
            var asset1 = loaded.AddOrDeduplicateImageAsset(File.ReadAllBytes(logoPath), ".png");
            var asset2 = loaded.AddOrDeduplicateImageAsset(File.ReadAllBytes(logoPath), ".PNG");

            Assert.Equal(asset1, asset2);
            Assert.Single(loaded.Assets);

            loaded.Template.Elements.Add(new ImageElement
            {
                XMm = 2.0,
                YMm = 2.0,
                WidthMm = 12.0,
                HeightMm = 8.0,
                AssetFileName = asset1,
                KeepAspectRatio = true
            });

            var ct = TestContext.Current.CancellationToken;
            var fileA = Path.Combine(_tempRoot, "A.albl");
            await _repo.SaveTemplateAsync(fileA, loaded, previewPng: fakePngBytes, ct);

            // Delete original external logo, copy .albl to another directory, and load
            File.Delete(logoPath);
            var copyDir = Path.Combine(_tempRoot, "copied");
            Directory.CreateDirectory(copyDir);
            var copiedFile = Path.Combine(copyDir, "A_copied.albl");
            File.Copy(fileA, copiedFile);

            var reloaded = await _repo.LoadAsync(copiedFile, ct);
            Assert.Single(reloaded.Assets);
            Assert.True(reloaded.Assets.ContainsKey(asset1));
            Assert.Equal(fakePngBytes, reloaded.Assets[asset1]);
            Assert.Equal(fakePngBytes, reloaded.PreviewPng);
        }

        [Fact]
        public async Task TC_FILE_02_RenameAndMove_PreservesSerialProgressManualValuesAndOffset()
        {
            var loaded = CreateSampleTemplate();
            loaded.Template.CalibrationOffset = new PrintOffset { OffsetXMm = 0.5, OffsetYMm = -0.2 };
            loaded.RuntimeState.LastManualValues["f_pn"] = "P123-8801A";
            loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 100,
                RulePrefixSnapshot = "A-",
                RuleSuffixSnapshot = string.Empty,
                RuleDigitLengthSnapshot = 4
            };

            var ct = TestContext.Current.CancellationToken;
            var originalPath = Path.Combine(_tempRoot, "A.albl");
            await _repo.SaveTemplateAsync(originalPath, loaded, ct: ct);

            var movedDir = Path.Combine(_tempRoot, "moved");
            Directory.CreateDirectory(movedDir);
            var movedPath = Path.Combine(movedDir, "B.albl");
            File.Move(originalPath, movedPath);

            var reloaded = await _repo.LoadAsync(movedPath, ct);
            Assert.Equal(100, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            Assert.Equal("P123-8801A", reloaded.RuntimeState.LastManualValues["f_pn"]);
            Assert.Equal(0.5, reloaded.Template.CalibrationOffset.OffsetXMm);
            Assert.Equal(-0.2, reloaded.Template.CalibrationOffset.OffsetYMm);
        }

        [Fact]
        public async Task TC_FILE_03_SaveAsCopy_InheritsProgressThenUpdatesIndependently()
        {
            var loaded = CreateSampleTemplate();
            loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 100,
                RulePrefixSnapshot = "A-",
                RuleDigitLengthSnapshot = 4
            };

            var ct = TestContext.Current.CancellationToken;
            var fileA = Path.Combine(_tempRoot, "A.albl");
            var fileCopy = Path.Combine(_tempRoot, "A_copy.albl");
            await _repo.SaveTemplateAsync(fileA, loaded, ct: ct);

            // Save As creates independent copy inheriting current progress
            var loadedForSaveAs = await _repo.LoadAsync(fileA, ct);
            await _repo.SaveTemplateAsync(fileCopy, loadedForSaveAs, ct: ct);

            // Update copy's serial progress to 102
            var copyState = (await _repo.LoadAsync(fileCopy, ct)).RuntimeState;
            copyState.SerialProgressMap["f_sn"].LastUsedNumber = 102;
            await _repo.SaveRuntimeStateAtomicAsync(fileCopy, copyState, ct);

            var reloadedCopy = await _repo.LoadAsync(fileCopy, ct);
            var reloadedOriginal = await _repo.LoadAsync(fileA, ct);

            Assert.Equal(102, reloadedCopy.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            Assert.Equal(100, reloadedOriginal.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
        }

        [Fact]
        public async Task TC_FILE_06_OverwriteSave_ImmediateReopenAndNoHandleLeak()
        {
            var ct = TestContext.Current.CancellationToken;
            var filePath = Path.Combine(_tempRoot, "overwrite.albl");
            var loaded = CreateSampleTemplate();
            loaded.Template.Name = "Version1";
            await _repo.SaveTemplateAsync(filePath, loaded, ct: ct);

            loaded.Template.Name = "Version2";
            await _repo.SaveTemplateAsync(filePath, loaded, ct: ct);

            var reloaded = await _repo.LoadAsync(filePath, ct);
            Assert.Equal("Version2", reloaded.Template.Name);

            // Ensure no leftover .tmp files and no file lock prevents deletion
            var tmpFiles = Directory.GetFiles(_tempRoot, "*.albl.tmp");
            Assert.Empty(tmpFiles);
            File.Delete(filePath);
            Assert.False(File.Exists(filePath));
        }

        [Fact]
        public async Task TC_FILE_08_FailClosed_OnMissingCorruptedOrHigherSchemaVersion()
        {
            var ct = TestContext.Current.CancellationToken;
            // 1. Missing file -> TemplateNotFound
            var missingEx = await Assert.ThrowsAsync<LabelCraftException>(
                () => _repo.LoadAsync(Path.Combine(_tempRoot, "not_exists.albl"), ct));
            Assert.Equal(LabelCraftErrorCode.TemplateNotFound, missingEx.ErrorCode);

            // 2. Corrupted ZIP bytes -> TemplateCorrupted
            var corruptedZip = Path.Combine(_tempRoot, "corrupted.albl");
            File.WriteAllText(corruptedZip, "NOT A VALID ZIP ARCHIVE", Encoding.UTF8);
            var corruptedEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(corruptedZip, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, corruptedEx.ErrorCode);

            // 3. Valid ZIP missing manifest.json -> TemplateCorrupted
            var missingManifest = Path.Combine(_tempRoot, "no_manifest.albl");
            using (var fs = new FileStream(missingManifest, FileMode.Create))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("template.json");
                using (var w = new StreamWriter(entry.Open()))
                {
                    w.Write("{}");
                }
            }
            var missingManifestEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(missingManifest, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, missingManifestEx.ErrorCode);

            // 4. Higher schemaVersion=99 -> TemplateVersionUnsupported
            var futureVersion = Path.Combine(_tempRoot, "future_v99.albl");
            using (var fs = new FileStream(futureVersion, FileMode.Create))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                {
                    w.Write("{\"schemaVersion\":99,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}");
                }
                using (var w = new StreamWriter(zip.CreateEntry("template.json").Open()))
                {
                    w.Write("{\"schemaVersion\":99,\"name\":\"Future\"}");
                }
            }
            var futureEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(futureVersion, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, futureEx.ErrorCode);
        }

        [Fact]
        public async Task RoundTrip_AllElementTypesAndMultiSegmentComposition_PreservedExactly()
        {
            var loaded = CreateSampleTemplate();
            loaded.Template.Elements.Add(new TextElement
            {
                XMm = 5,
                YMm = 5,
                WidthMm = 40,
                HeightMm = 10,
                Rotation = RotationDegrees.Deg90,
                FontFamily = "Arial",
                FontSizePt = 10.5,
                IsBold = true,
                Alignment = TextAlignment.Center,
                WordWrap = true,
                Segments = new List<DataSegment> { DataSegment.Fixed("PN: "), DataSegment.Field("f_pn") }
            });
            loaded.Template.Elements.Add(new BarcodeElement
            {
                XMm = 56,
                YMm = 16.5,
                WidthMm = 18,
                HeightMm = 18,
                Symbology = BarcodeSymbology.DataMatrix,
                ShowHumanReadableText = false,
                Segments = new List<DataSegment>
                {
                    DataSegment.Field("f_pn"),
                    DataSegment.Fixed("-"),
                    DataSegment.Field("f_sn")
                }
            });
            loaded.Template.Elements.Add(new LineElement { XMm = 2, YMm = 12, WidthMm = 76, HeightMm = 0.3, StrokeThicknessMm = 0.3, IsHorizontal = true });
            loaded.Template.Elements.Add(new RectElement { XMm = 1, YMm = 1, WidthMm = 78, HeightMm = 48, StrokeThicknessMm = 0.4, CornerRadiusMm = 1.0 });

            var ct = TestContext.Current.CancellationToken;
            var filePath = Path.Combine(_tempRoot, "roundtrip.albl");
            await _repo.SaveTemplateAsync(filePath, loaded, ct: ct);

            var reloaded = await _repo.LoadAsync(filePath, ct);
            Assert.Equal(4, reloaded.Template.Elements.Count);
            var text = Assert.IsType<TextElement>(reloaded.Template.Elements[0]);
            Assert.Equal(RotationDegrees.Deg90, text.Rotation);
            Assert.Equal(2, text.Segments.Count);

            var barcode = Assert.IsType<BarcodeElement>(reloaded.Template.Elements[1]);
            Assert.Equal(BarcodeSymbology.DataMatrix, barcode.Symbology);
            Assert.Equal(3, barcode.Segments.Count);

            Assert.IsType<LineElement>(reloaded.Template.Elements[2]);
            var rect = Assert.IsType<RectElement>(reloaded.Template.Elements[3]);
            Assert.Equal(1.0, rect.CornerRadiusMm);
        }

        [Fact]
        public async Task TC_FILE_10_SchemaVersionMissingZeroNegativeOrMismatch_FailClosed()
        {
            var ct = TestContext.Current.CancellationToken;

            // 1. Missing schemaVersion in manifest.json
            var missingManifestVer = WriteRawZip("missing_manifest_ver.albl",
                "{\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":1,\"name\":\"T\"}");
            var ex1 = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(missingManifestVer, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex1.ErrorCode);

            // 2. Missing schemaVersion in template.json
            var missingTemplateVer = WriteRawZip("missing_template_ver.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"name\":\"T\"}");
            var ex2 = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(missingTemplateVer, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex2.ErrorCode);

            // 3. Zero or negative schemaVersion
            var zeroVer = WriteRawZip("zero_ver.albl",
                "{\"schemaVersion\":0,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":0,\"name\":\"T\"}");
            var ex3 = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(zeroVer, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex3.ErrorCode);

            var negVer = WriteRawZip("neg_ver.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":-2,\"name\":\"T\"}");
            var ex4 = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(negVer, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex4.ErrorCode);

            // 4a. Version mismatch between manifest (v1) and template (v2, both supported) -> TemplateCorrupted
            var mismatchValid = WriteRawZip("mismatch_v1_v2.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":2,\"name\":\"T\"}");
            var ex5a = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(mismatchValid, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex5a.ErrorCode);

            // 4b. Version mismatch with unsupported future template version (MaxSupportedSchemaVersion + 1) -> TemplateVersionUnsupported
            var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
            var mismatchFuture = WriteRawZip("mismatch_future.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                $"{{\"schemaVersion\":{futureVer},\"name\":\"T\"}}");
            var ex5 = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(mismatchFuture, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, ex5.ErrorCode);

            // 5. Duplicate schemaVersion property (case collision / ambiguity) -> TemplateCorrupted
            var dupVer = WriteRawZip("dup_ver.albl",
                "{\"schemaVersion\":1,\"SchemaVersion\":99,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":1,\"name\":\"T\"}");
            var ex6 = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(dupVer, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex6.ErrorCode);
        }

        [Fact]
        public async Task TC_FILE_11_AssetNameTraversalSeparatorsCaseCollisionAndBadExtension_Rejected()
        {
            var ct = TestContext.Current.CancellationToken;

            // 1. Disallowed extension on AddOrDeduplicateImageAsset
            var loaded = CreateSampleTemplate();
            var extEx = Assert.Throws<LabelCraftException>(() => loaded.AddOrDeduplicateImageAsset(new byte[] { 1, 2, 3 }, ".exe"));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, extEx.ErrorCode);

            // 2. Traversal name on SaveTemplateAsync
            loaded.Assets["../evil.png"] = new byte[] { 1, 2, 3 };
            var savePath = Path.Combine(_tempRoot, "bad_asset_save.albl");
            var saveEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.SaveTemplateAsync(savePath, loaded, ct: ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, saveEx.ErrorCode);

            // 3. Traversal entry inside ZIP on LoadAsync
            var badZip = WriteRawZip("traversal_load.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":1,\"name\":\"T\"}",
                new[] { ("assets/../escape.png", new byte[] { 1, 2 }) });
            var loadEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(badZip, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, loadEx.ErrorCode);

            // 4. Case-colliding asset entries inside ZIP on LoadAsync
            var collideZip = WriteRawZip("collide_load.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":1,\"name\":\"T\"}",
                new[]
                {
                    ("assets/Logo.png", new byte[] { 1, 2 }),
                    ("assets/logo.png", new byte[] { 3, 4 })
                });
            var collideEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(collideZip, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, collideEx.ErrorCode);

            // 5. Disallowed extension bypassed via Assets dictionary on Save and via ZIP on Load
            var badExtSave = CreateSampleTemplate();
            badExtSave.Assets["evil.exe"] = new byte[] { 0x4D, 0x5A };
            var badExtSaveEx = await Assert.ThrowsAsync<LabelCraftException>(
                () => _repo.SaveTemplateAsync(Path.Combine(_tempRoot, "bad_ext.albl"), badExtSave, ct: ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, badExtSaveEx.ErrorCode);

            var badExtZip = WriteRawZip("bad_ext_load.albl",
                "{\"schemaVersion\":1,\"templateId\":\"9f8c2a10-3b4e-4d5f-8a11-7e2c9b1d4e6f\"}",
                "{\"schemaVersion\":1,\"name\":\"T\"}",
                new[] { ("assets/evil.exe", new byte[] { 0x4D, 0x5A }) });
            var badExtLoadEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(badExtZip, ct));
            Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, badExtLoadEx.ErrorCode);
        }

        [Fact]
        public async Task TC_FILE_12_SaveAndLoadErrors_SanitizedWithoutLeakingPathsOrInnerStack()
        {
            var ct = TestContext.Current.CancellationToken;
            var readOnlyPath = Path.Combine(_tempRoot, "secret_folder_name_check.albl");
            var loaded = CreateSampleTemplate();
            await _repo.SaveTemplateAsync(readOnlyPath, loaded, ct: ct);

            File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);
            try
            {
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.SaveTemplateAsync(readOnlyPath, loaded, ct: ct));
                Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, ex.ErrorCode);
                Assert.DoesNotContain("secret_folder_name_check", ex.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(_tempRoot, ex.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Null(ex.InnerException);
            }
            finally
            {
                File.SetAttributes(readOnlyPath, FileAttributes.Normal);
            }

            // Locked file read error also sanitized
            var lockedPath = Path.Combine(_tempRoot, "locked_secret_name.albl");
            await _repo.SaveTemplateAsync(lockedPath, loaded, ct: ct);
            using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var ex = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.LoadAsync(lockedPath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
                Assert.DoesNotContain("locked_secret_name", ex.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Null(ex.InnerException);
            }

            // Invalid path characters on SaveTemplateAsync -> sanitized LabelCraftException (not raw ArgumentException)
            var invalidPath = Path.Combine(_tempRoot, "bad\0path_secret.albl");
            var invalidEx = await Assert.ThrowsAsync<LabelCraftException>(() => _repo.SaveTemplateAsync(invalidPath, loaded, ct: ct));
            Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, invalidEx.ErrorCode);
            Assert.DoesNotContain("bad", invalidEx.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(invalidEx.InnerException);

            // Pre-canceled token honored cleanly
            using (var cts = new System.Threading.CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => _repo.LoadAsync(lockedPath, cts.Token));
            }
        }

        private string WriteRawZip(string fileName, string manifestJson, string templateJson, (string EntryName, byte[] Data)[]? extraEntries = null)
        {
            var path = Path.Combine(_tempRoot, fileName);
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                {
                    w.Write(manifestJson);
                }
                using (var w = new StreamWriter(zip.CreateEntry("template.json").Open()))
                {
                    w.Write(templateJson);
                }
                if (extraEntries != null)
                {
                    foreach (var extra in extraEntries)
                    {
                        using (var s = zip.CreateEntry(extra.EntryName).Open())
                        {
                            s.Write(extra.Data, 0, extra.Data.Length);
                        }
                    }
                }
            }
            return path;
        }

        private static LoadedTemplate CreateSampleTemplate()
        {
            var id = Guid.NewGuid();
            return new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = id },
                Template = new LabelTemplate
                {
                    TemplateId = id,
                    Name = "Y00001_33",
                    Page = new PageSetup
                    {
                        LabelWidthMm = 80.0,
                        LabelHeightMm = 50.0,
                        Columns = 2,
                        ColumnGapMm = 2.0,
                        RowGapMm = 2.0
                    },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_pn",
                            DisplayName = "产品编号",
                            SourceType = FieldSourceType.ManualInput,
                            SdkFieldName = "PN",
                            IsRequired = true
                        },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "流水号",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "A-", DigitLength = 4, InitialStart = 1 }
                        }
                    }
                }
            };
        }
    }
}
