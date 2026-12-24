using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Views;
using LabelCraft.Rendering;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class SerialPreviewWindowTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }

            public FixedClock(DateTime now)
            {
                Now = now;
            }
        }

        private static void RunOnStaThread(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        private static LoadedTemplate CreateSerialTemplateWithProgress(long lastUsed = 41)
        {
            var template = new LabelTemplate
            {
                Name = "PreviewTestTemplate",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_pn",
                        DisplayName = "产品编号",
                        SourceType = FieldSourceType.ManualInput,
                        IsRequired = true
                    },
                    new TemplateField
                    {
                        Id = "f_date",
                        DisplayName = "生产日期",
                        SourceType = FieldSourceType.CurrentDate,
                        DateTimeFormat = "yyyyMMdd"
                    },
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            Prefix = "A-",
                            DigitLength = 4,
                            Suffix = "-X",
                            InitialStart = 1
                        }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_txt",
                        XMm = 4,
                        YMm = 4,
                        WidthMm = 72,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("SN: "),
                            DataSegment.Field("f_sn")
                        }
                    },
                    new BarcodeElement
                    {
                        Id = "el_bc",
                        XMm = 4,
                        YMm = 16,
                        WidthMm = 72,
                        HeightMm = 20,
                        Symbology = BarcodeSymbology.Code128,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_pn"),
                            DataSegment.Fixed("-"),
                            DataSegment.Field("f_sn")
                        }
                    }
                }
            };

            var loaded = new LoadedTemplate { Template = template };
            loaded.RuntimeState.LastManualValues["f_pn"] = "P123-8801A";
            loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = lastUsed,
                RulePrefixSnapshot = "A-",
                RuleDigitLengthSnapshot = 4,
                RuleSuffixSnapshot = "-X"
            };
            return loaded;
        }

        private static List<ExpandedLabelData> ExpandSerialRange(LoadedTemplate loaded, int serialCount, int copiesPerSerial = 1)
        {
            var expander = new BatchDataExpander();
            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                SerialCount = serialCount,
                CopiesPerSerial = copiesPerSerial,
                ResolvedManualInputs = new Dictionary<string, string>(loaded.RuntimeState.LastManualValues, StringComparer.Ordinal)
            };
            return expander.Expand(
                loaded.Template,
                loaded.RuntimeState,
                plan,
                new FixedClock(new DateTime(2026, 12, 11, 10, 30, 0))).ToList();
        }

        private static string ComputeSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(filePath);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        [Fact]
        public void SerialPreviewWindow_NavigatesFirstMiddleLastAndReverse_WithMatchingFieldAndBarcodeValues()
        {
            // TC-UI-13 & TC-UI-05: 0042..0050 (9 labels)
            RunOnStaThread(() =>
            {
                var loaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                var labels = ExpandSerialRange(loaded, serialCount: 9);
                var renderer = new SkiaLabelRenderer();

                var window = new SerialPreviewWindow(loaded.Template, labels, loaded.Assets, renderer);

                // Initially at first label (#1 -> A-0042-X)
                Assert.Equal(0, window.CurrentIndex);
                Assert.False(window.FirstBtn.IsEnabled);
                Assert.False(window.PrevBtn.IsEnabled);
                Assert.True(window.NextBtn.IsEnabled);
                Assert.True(window.LastBtn.IsEnabled);
                Assert.Equal("1", window.JumpPageBox.Text);
                Assert.Contains("A-0042-X", window.CurrentSerialText.Text);
                Assert.Contains("A-0042-X", window.SerialRangeText.Text);
                Assert.Contains("A-0050-X", window.SerialRangeText.Text);
                Assert.NotNull(window.PreviewImage.Source);
                Assert.Contains(window.CurrentFieldDisplayLines, s => s.Contains("A-0042-X"));
                Assert.Contains(window.CurrentBarcodeDisplayLines, s => s.Contains("P123-8801A-A-0042-X"));

                // Jump directly to non-adjacent middle label (#5 -> A-0046-X)
                Assert.True(window.TryJumpToInput("5"));
                Assert.Equal(4, window.CurrentIndex);
                Assert.True(window.FirstBtn.IsEnabled);
                Assert.True(window.PrevBtn.IsEnabled);
                Assert.True(window.NextBtn.IsEnabled);
                Assert.True(window.LastBtn.IsEnabled);
                Assert.Equal("5", window.JumpPageBox.Text);
                Assert.Contains("A-0046-X", window.CurrentSerialText.Text);
                Assert.Contains(window.CurrentFieldDisplayLines, s => s.Contains("A-0046-X"));
                Assert.Contains(window.CurrentBarcodeDisplayLines, s => s.Contains("P123-8801A-A-0046-X"));

                // Jump to last label (#9 -> A-0050-X)
                Assert.True(window.NavigateLast());
                Assert.Equal(8, window.CurrentIndex);
                Assert.True(window.FirstBtn.IsEnabled);
                Assert.True(window.PrevBtn.IsEnabled);
                Assert.False(window.NextBtn.IsEnabled);
                Assert.False(window.LastBtn.IsEnabled);
                Assert.Equal("9", window.JumpPageBox.Text);
                Assert.Contains("A-0050-X", window.CurrentSerialText.Text);
                Assert.Contains(window.CurrentFieldDisplayLines, s => s.Contains("A-0050-X"));
                Assert.Contains(window.CurrentBarcodeDisplayLines, s => s.Contains("P123-8801A-A-0050-X"));

                // Reverse navigation: Prev (#8 -> A-0049-X), then Jump by page (#3 -> A-0044-X), then First (#1 -> A-0042-X)
                Assert.True(window.NavigatePrevious());
                Assert.Equal(7, window.CurrentIndex);
                Assert.Contains("A-0049-X", window.CurrentSerialText.Text);

                Assert.True(window.TryJumpToInput("3"));
                Assert.Equal(2, window.CurrentIndex);
                Assert.Equal("3", window.JumpPageBox.Text);
                Assert.Contains("A-0044-X", window.CurrentSerialText.Text);
                Assert.Contains(window.CurrentBarcodeDisplayLines, s => s.Contains("P123-8801A-A-0044-X"));

                Assert.True(window.NavigateFirst());
                Assert.Equal(0, window.CurrentIndex);
                Assert.Contains("A-0042-X", window.CurrentSerialText.Text);
            });
        }

        [Fact]
        public void SerialPreviewWindow_NumericOnlySerial_PageSemanticsDoNotMisjumpOrClaimSerialInput()
        {
            // Regression for T2.3-RC1 review: pure-digit serial numbers (e.g., 0042..0091) must not conflict with 1-based page numbers
            RunOnStaThread(() =>
            {
                var loaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                var serialField = loaded.Template.Fields.Single(f => f.SourceType == FieldSourceType.SerialNumber);
                serialField.SerialRule = new SerialRule
                {
                    Prefix = string.Empty,
                    DigitLength = 4,
                    Suffix = string.Empty,
                    InitialStart = 1
                };
                loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                {
                    LastUsedNumber = 41,
                    RulePrefixSnapshot = string.Empty,
                    RuleDigitLengthSnapshot = 4,
                    RuleSuffixSnapshot = string.Empty
                };

                // 50 labels: page #1 = 0042, page #42 = 0083, page #50 = 0091
                var labels = ExpandSerialRange(loaded, serialCount: 50);
                var renderer = new SkiaLabelRenderer();
                var window = new SerialPreviewWindow(loaded.Template, labels, loaded.Assets, renderer);

                Assert.Equal(0, window.CurrentIndex);
                Assert.Contains("0042", window.CurrentSerialText.Text);
                var initialSource = window.PreviewImage.Source;

                // Typing zero-padded pure-digit serial "0042" must NOT silently jump to page #42 (0083)
                Assert.False(window.TryJumpToInput("0042"));
                Assert.Equal(0, window.CurrentIndex);
                Assert.Equal("1", window.JumpPageBox.Text);
                Assert.Same(initialSource, window.PreviewImage.Source);
                Assert.Contains("页码", window.NavigationHintText.Text);

                // Empty input hint must clearly state page number and must NOT claim to support serial number input
                Assert.False(window.TryJumpToInput("   "));
                Assert.Equal(0, window.CurrentIndex);
                Assert.Contains("页码", window.NavigationHintText.Text);
                Assert.DoesNotContain("或有效流水号", window.NavigationHintText.Text);

                // Explicit 1-based page number jumps cleanly to the corresponding label
                Assert.True(window.TryJumpToInput("42"));
                Assert.Equal(41, window.CurrentIndex);
                Assert.Equal("42", window.JumpPageBox.Text);
                Assert.Contains("0083", window.CurrentSerialText.Text);

                // Formatted serial string (even if in range for a prefixed template) is rejected under strict page-number semantics
                var prefixedLoaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                var prefixedLabels = ExpandSerialRange(prefixedLoaded, serialCount: 9);
                var prefixedWindow = new SerialPreviewWindow(prefixedLoaded.Template, prefixedLabels, prefixedLoaded.Assets, renderer);
                var prefixedInitialSource = prefixedWindow.PreviewImage.Source;

                Assert.False(prefixedWindow.TryJumpToInput("A-0044-X"));
                Assert.Equal(0, prefixedWindow.CurrentIndex);
                Assert.Equal("1", prefixedWindow.JumpPageBox.Text);
                Assert.Same(prefixedInitialSource, prefixedWindow.PreviewImage.Source);
                Assert.Contains("页码", prefixedWindow.NavigationHintText.Text);
            });
        }

        [Fact]
        public void SerialPreviewWindow_OutOfRangeInputs_DoNotChangeCurrentLabelOrProduceInvalidPreview()
        {
            // TC-UI-13: out-of-range inputs (0, -1, 10, non-numeric, out-of-range serial)
            RunOnStaThread(() =>
            {
                var loaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                var labels = ExpandSerialRange(loaded, serialCount: 9);
                var renderer = new SkiaLabelRenderer();

                var window = new SerialPreviewWindow(loaded.Template, labels, loaded.Assets, renderer);
                Assert.True(window.TryJumpToInput("4")); // A-0045-X
                var expectedSource = window.PreviewImage.Source;

                Assert.False(window.TryJumpToInput("0"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);
                Assert.Same(expectedSource, window.PreviewImage.Source);
                Assert.Contains("范围", window.NavigationHintText.Text);

                Assert.False(window.TryJumpToInput("-5"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                Assert.False(window.TryJumpToInput("10"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                Assert.False(window.TryJumpToInput("A-0099-X"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                Assert.False(window.TryJumpToInput("abc"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                Assert.False(window.TryJumpToInput("+3"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                Assert.False(window.TryJumpToInput("01"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                Assert.False(window.TryJumpToInput("99999999999999999999"));
                Assert.Equal(3, window.CurrentIndex);
                Assert.Equal("4", window.JumpPageBox.Text);

                // Boundary prev at first and next at last
                Assert.True(window.NavigateFirst());
                Assert.False(window.NavigatePrevious());
                Assert.Equal(0, window.CurrentIndex);

                Assert.True(window.NavigateLast());
                Assert.False(window.NavigateNext());
                Assert.Equal(8, window.CurrentIndex);
            });
        }

        [Fact]
        public void SerialPreviewWindow_EmptyRange_IsSafeAndShowsNoInvalidLabel()
        {
            // TC-UI-13: empty range
            RunOnStaThread(() =>
            {
                var loaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                var renderer = new SkiaLabelRenderer();

                var window = new SerialPreviewWindow(loaded.Template, Array.Empty<ExpandedLabelData>(), loaded.Assets, renderer);

                Assert.Equal(-1, window.CurrentIndex);
                Assert.Null(window.PreviewImage.Source);
                Assert.Empty(window.CurrentFieldDisplayLines);
                Assert.Empty(window.CurrentBarcodeDisplayLines);
                Assert.False(window.FirstBtn.IsEnabled);
                Assert.False(window.PrevBtn.IsEnabled);
                Assert.False(window.NextBtn.IsEnabled);
                Assert.False(window.LastBtn.IsEnabled);
                Assert.False(window.JumpPageBox.IsEnabled);

                Assert.False(window.NavigateFirst());
                Assert.False(window.NavigatePrevious());
                Assert.False(window.NavigateNext());
                Assert.False(window.NavigateLast());
                Assert.False(window.TryJumpToInput("1"));
                Assert.Equal(-1, window.CurrentIndex);
                Assert.Null(window.PreviewImage.Source);
            });
        }

        [Fact]
        public void SerialPreviewWindow_RenderedPreviewBitmap_UpdatesWhenNavigatingBetweenSerialNumbers()
        {
            RunOnStaThread(() =>
            {
                var loaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                var labels = ExpandSerialRange(loaded, serialCount: 5);
                var renderer = new SkiaLabelRenderer();

                var window = new SerialPreviewWindow(loaded.Template, labels, loaded.Assets, renderer);
                var firstBitmap = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(window.PreviewImage.Source);
                var firstPixels = ExtractPixelHash(firstBitmap);

                Assert.True(window.TryJumpToInput("3"));
                var middleBitmap = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(window.PreviewImage.Source);
                var middlePixels = ExtractPixelHash(middleBitmap);

                Assert.True(window.NavigateLast());
                var lastBitmap = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(window.PreviewImage.Source);
                var lastPixels = ExtractPixelHash(lastBitmap);

                Assert.NotEqual(firstPixels, middlePixels);
                Assert.NotEqual(middlePixels, lastPixels);
                Assert.NotEqual(firstPixels, lastPixels);

                // Navigate back to first -> matches first rendered image
                Assert.True(window.NavigateFirst());
                var firstAgainBitmap = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(window.PreviewImage.Source);
                Assert.Equal(firstPixels, ExtractPixelHash(firstAgainBitmap));
            });
        }

        private static string ExtractPixelHash(System.Windows.Media.Imaging.BitmapSource source)
        {
            var stride = (source.PixelWidth * source.Format.BitsPerPixel + 7) / 8;
            var buffer = new byte[stride * source.PixelHeight];
            source.CopyPixels(buffer, stride, 0);
            return Convert.ToHexString(SHA256.HashData(buffer));
        }

        [Fact]
        public async Task SerialPreviewWindow_CloseAndReopenTemplate_DoesNotModifyFileHashOrSerialProgress()
        {
            // TC-UI-13 & TC-UI-05: file SHA-256 and saved serial progress remain strictly unchanged after repeated preview sessions
            var tempDir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T23RC1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var templatePath = Path.Combine(tempDir, "serial-preview-test.albl");

            try
            {
                var repo = new AlblTemplateRepository();
                var initialLoaded = CreateSerialTemplateWithProgress(lastUsed: 41);
                await repo.SaveTemplateAsync(templatePath, initialLoaded, null, TestContext.Current.CancellationToken);

                var hashBefore = ComputeSha256(templatePath);
                var reopenedBefore = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);
                Assert.Equal(41L, reopenedBefore.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                // First preview session: forward, middle, last, out-of-range
                RunOnStaThread(() =>
                {
                    var labels = ExpandSerialRange(reopenedBefore, serialCount: 9);
                    var window = new SerialPreviewWindow(reopenedBefore.Template, labels, reopenedBefore.Assets, new SkiaLabelRenderer());
                    Assert.True(window.NavigateLast());
                    Assert.True(window.TryJumpToInput("5"));
                    Assert.False(window.TryJumpToInput("99"));
                    Assert.True(window.NavigateFirst());
                    window.Close();
                });

                // Second preview session: reopen and navigate in reverse
                var reopenedMid = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);
                RunOnStaThread(() =>
                {
                    var labels = ExpandSerialRange(reopenedMid, serialCount: 9);
                    var window = new SerialPreviewWindow(reopenedMid.Template, labels, reopenedMid.Assets, new SkiaLabelRenderer());
                    Assert.True(window.NavigateLast());
                    while (window.NavigatePrevious()) { }
                    Assert.Equal(0, window.CurrentIndex);
                    window.Close();
                });

                var hashAfter = ComputeSha256(templatePath);
                var reopenedAfter = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);

                Assert.Equal(hashBefore, hashAfter);
                Assert.Equal(41L, reopenedAfter.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                Assert.Equal("P123-8801A", reopenedAfter.RuntimeState.LastManualValues["f_pn"]);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void TC_UI_57_SerialPreviewWindow_PrintableAreaRisk_SafeZone_UnreliableMedia_AndLandscape()
        {
            var loaded = CreateSerialTemplateWithProgress(lastUsed: 10);
            loaded.Template.Page = new PageSetup
            {
                LabelWidthMm = 80,
                LabelHeightMm = 50,
                MarginLeftMm = 0.0,
                MarginRightMm = 0.0,
                MarginTopMm = 0.0,
                MarginBottomMm = 0.0
            };
            loaded.Template.Elements.Clear();
            loaded.Template.Elements.Add(new TextElement
            {
                Id = "el_edge",
                XMm = 2.0,
                YMm = 6.0,
                WidthMm = 40.0,
                HeightMm = 8.0,
                Segments = new List<DataSegment> { DataSegment.Fixed("EDGE-TEST") }
            });

            var labels = ExpandSerialRange(loaded, serialCount: 3);
            var zt410Media = new PrinterMediaInfo
            {
                PrinterName = "ZDesigner ZT410-300dpi ZPL",
                IsAvailable = true,
                IsHardwareDpiMeasured = true,
                DpiX = 304,
                DpiY = 304,
                PhysicalOffsetXDots = 36, // ~3.01 mm
                PhysicalOffsetYDots = 0
            };

            RunOnStaThread(() =>
            {
                // 1. 可靠物理偏移且内容侵入：显示非阻塞风险横幅，预览图正常渲染，不推进流水号进度
                var riskWin = new SerialPreviewWindow(loaded.Template, labels, loaded.Assets, new SkiaLabelRenderer(), zt410Media);
                Assert.True(riskWin.LastPrintableAreaRisk.HasReliablePrintableArea);
                Assert.True(riskWin.LastPrintableAreaRisk.HasContentRisk);
                Assert.True(riskWin.LastPrintableAreaRisk.IsLeftRisk);
                Assert.True(riskWin.IsPrintableAreaRiskBannerVisible);
                Assert.NotNull(riskWin.PreviewImage.Source);
                Assert.Equal(10L, loaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                riskWin.Close();

                // 2. 可靠物理偏移但增加左边距使内容进入安全区：无误报，风险横幅隐藏
                var safeTemplate = new LabelTemplate
                {
                    Name = loaded.Template.Name,
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 1.5, MarginRightMm = 1.5 },
                    Fields = loaded.Template.Fields,
                    Elements = loaded.Template.Elements
                };
                var safeWin = new SerialPreviewWindow(safeTemplate, labels, loaded.Assets, new SkiaLabelRenderer(), zt410Media);
                Assert.True(safeWin.LastPrintableAreaRisk.HasReliablePrintableArea);
                Assert.False(safeWin.LastPrintableAreaRisk.HasContentRisk);
                Assert.False(safeWin.IsPrintableAreaRiskBannerVisible);
                Assert.Contains("纸张 83.0 × 50.0 mm", safeWin.SpecBadgeText.Text);
                Assert.Contains("边距 L1.5/R1.5/T0/B0 mm", safeWin.SpecBadgeText.Text);
                safeWin.Close();

                // 3. 不可靠媒体（离线 / Generic / Text Only / 未实测 DPI / 零物理偏移）：只显示纸张与标签边界，横幅 Collapsed
                var unreliableMedias = new PrinterMediaInfo?[]
                {
                    null,
                    new PrinterMediaInfo { PrinterName = "Offline", IsAvailable = false, IsHardwareDpiMeasured = true, DpiX = 304, DpiY = 304, PhysicalOffsetXDots = 36 },
                    new PrinterMediaInfo { PrinterName = "Generic / Text Only", IsAvailable = true, IsHardwareDpiMeasured = false, DpiX = 203, DpiY = 203, PhysicalOffsetXDots = 36 },
                    new PrinterMediaInfo { PrinterName = "ZeroOffset", IsAvailable = true, IsHardwareDpiMeasured = true, DpiX = 203, DpiY = 203, PhysicalOffsetXDots = 0, PhysicalOffsetYDots = 0 }
                };
                foreach (var m in unreliableMedias)
                {
                    var uWin = new SerialPreviewWindow(loaded.Template, labels, loaded.Assets, new SkiaLabelRenderer(), m);
                    Assert.False(uWin.LastPrintableAreaRisk.HasReliablePrintableArea);
                    Assert.False(uWin.IsPrintableAreaRiskBannerVisible);
                    Assert.NotNull(uWin.PreviewImage.Source);
                    uWin.Close();
                }

                // 4. Landscape 90° 旋转：MarginBottom 变为有效左边距，预览图宽高同步交换
                var landscapeTemplate = new LabelTemplate
                {
                    Name = "landscape_risk",
                    Page = new PageSetup
                    {
                        LabelWidthMm = 80,
                        LabelHeightMm = 50,
                        MarginBottomMm = 0.0,
                        MarginLeftMm = 4.0,
                        Orientation = PageOrientation.Landscape
                    },
                    Fields = loaded.Template.Fields,
                    Elements = new List<LabelElement>
                    {
                        // 未旋转画布底边距离 = 50 - (42 + 6) = 2.0 mm -> 旋转后 XMm = 2.0 mm < 3.01 mm => 触发左侧风险
                        new TextElement { Id = "el_bottom", XMm = 5.0, YMm = 42.0, WidthMm = 20.0, HeightMm = 6.0, Segments = new List<DataSegment> { DataSegment.Fixed("ROT") } }
                    }
                };
                var landWin = new SerialPreviewWindow(landscapeTemplate, labels, loaded.Assets, new SkiaLabelRenderer(), zt410Media);
                Assert.True(landWin.LastPrintableAreaRisk.HasContentRisk);
                Assert.True(landWin.LastPrintableAreaRisk.IsLeftRisk);
                Assert.True(landWin.IsPrintableAreaRiskBannerVisible);
                Assert.Contains("横向 90°", landWin.SpecBadgeText.Text);
                var bmp = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(landWin.PreviewImage.Source);
                Assert.True(bmp.PixelHeight > bmp.PixelWidth, "Landscape 80×50 label preview must swap output dimensions (50×84).");
                landWin.Close();
            });
        }
    }
}
