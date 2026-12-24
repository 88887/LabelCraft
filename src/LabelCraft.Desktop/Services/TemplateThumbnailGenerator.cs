using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Rendering;
using SkiaSharp;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// 为 .albl 模板生成内嵌 preview.png 静态缩略图（T2.23-a / REQ-SHL-03）。
    /// 严格只读：不推进流水号、不修改运行态、不影响设计态指纹与 Schema 版本。
    /// </summary>
    public static class TemplateThumbnailGenerator
    {
        public const int RenderDpi = 203;
        public const int MaxEdgePx = 512;
        public static readonly SKColor BorderColor = new SKColor(0xCB, 0xD5, 0xE1, 0xFF); // 1px 浅灰纸张边框

        /// <summary>
        /// 渲染并生成内嵌 preview.png 字节数组；渲染失败时返回 null（不阻塞模板保存）。
        /// </summary>
        public static byte[]? TryGeneratePreviewPng(
            LoadedTemplate loaded,
            ILabelRenderer? renderer = null,
            IBatchDataExpander? expander = null,
            IClock? clock = null,
            GlobalDataSourceDocument? globalDataSources = null)
        {
            if (loaded?.Template == null)
            {
                return null;
            }

            try
            {
                return GeneratePreviewPng(loaded, renderer, expander, clock, globalDataSources);
            }
            catch
            {
                return null;
            }
        }

        public static byte[] GeneratePreviewPng(
            LoadedTemplate loaded,
            ILabelRenderer? renderer = null,
            IBatchDataExpander? expander = null,
            IClock? clock = null,
            GlobalDataSourceDocument? globalDataSources = null)
        {
            if (loaded == null) throw new ArgumentNullException(nameof(loaded));
            if (loaded.Template == null) throw new ArgumentException("Template cannot be null.", nameof(loaded));

            var effectiveExpander = expander ?? new BatchDataExpander();
            var effectiveRenderer = renderer ?? new SkiaLabelRenderer(effectiveExpander);
            var effectiveClock = clock ?? new SystemClock();

            // 严格克隆运行态快照，确保绝对不修改调用方内存中的 RuntimeState。
            var runtimeSnapshot = CloneRuntimeState(loaded.RuntimeState);
            var projected = GlobalDataSourceResolver.Project(loaded.Template, runtimeSnapshot, globalDataSources);
            var effectiveTemplate = projected.EffectiveTemplate;
            var effectiveRuntime = projected.EffectiveRuntimeState;

            var manualInputs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (effectiveRuntime.LastManualValues != null)
            {
                foreach (var kv in effectiveRuntime.LastManualValues)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        manualInputs[kv.Key] = kv.Value ?? string.Empty;
                    }
                }
            }

            var plan = new PrintExecutionPlan
            {
                FixedQuantity = 1,
                SerialCount = 1,
                CopiesPerSerial = 1,
                ResolvedManualInputs = manualInputs,
                LenientElementResolution = true
            };

            var first = effectiveExpander.Expand(effectiveTemplate, effectiveRuntime, plan, effectiveClock).First();
            using var rendered = effectiveRenderer.RenderLabel(
                effectiveTemplate,
                first,
                loaded.Assets,
                new RenderOptions
                {
                    Dpi = RenderDpi,
                    Mode = RenderMode.Preview,
                    ThrowOnMissingFont = false,
                    ThrowOnTextOverflow = false,
                    ThrowOnLowBarcodeClarity = false,
                    ThrowOnBarcodeDataInvalid = false,
                    AllowEmptyBarcodePlaceholder = true
                });

            return ScaleAndFrameToPng(rendered, MaxEdgePx);
        }

        internal static byte[] ScaleAndFrameToPng(SKBitmap source, int maxEdgePx)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (maxEdgePx <= 0) throw new ArgumentOutOfRangeException(nameof(maxEdgePx));

            int srcW = Math.Max(1, source.Width);
            int srcH = Math.Max(1, source.Height);
            double scale = Math.Min(1.0, Math.Min((double)maxEdgePx / srcW, (double)maxEdgePx / srcH));
            int dstW = Math.Max(1, (int)Math.Floor(srcW * scale));
            int dstH = Math.Max(1, (int)Math.Floor(srcH * scale));

            using var surface = SKSurface.Create(new SKImageInfo(dstW, dstH, SKColorType.Bgra8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);

            using (var drawPaint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
            {
                canvas.DrawBitmap(source, new SKRect(0, 0, dstW, dstH), drawPaint);
            }

            // 1px 浅灰纸张外框（在白底与浅色资源管理器下清晰辨识边界）
            using (var borderPaint = new SKPaint
            {
                Color = BorderColor,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                IsAntialias = false
            })
            {
                if (dstW >= 2 && dstH >= 2)
                {
                    canvas.DrawRect(new SKRect(0.5f, 0.5f, dstW - 0.5f, dstH - 0.5f), borderPaint);
                }
            }

            using var finalImage = surface.Snapshot();
            using var pngData = finalImage.Encode(SKEncodedImageFormat.Png, 100);
            return pngData.ToArray();
        }

        private static TemplateRuntimeState CloneRuntimeState(TemplateRuntimeState? source)
        {
            if (source == null)
            {
                return new TemplateRuntimeState();
            }

            var json = System.Text.Json.JsonSerializer.Serialize(source);
            return System.Text.Json.JsonSerializer.Deserialize<TemplateRuntimeState>(json) ?? new TemplateRuntimeState();
        }
    }
}
