using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Ai.Client;
using LabelCraft.Ai.Models;
using LabelCraft.Ai.Security;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Layout;
using LabelCraft.Rendering.Fonts;
using SkiaSharp;

namespace LabelCraft.Ai.Services
{
    public sealed class AiLabelAssistantService
    {
        public const int MaxAutoCorrectionRounds = 2;

        private readonly IAiChatClient _chatClient;
        private readonly ILabelValidator _validator;
        private readonly IFontChecker _fontChecker;
        private readonly IDiagnosticLogger _logger;
        private readonly ILabelRenderer? _renderer;

        public AiLabelAssistantService(
            IAiChatClient chatClient,
            ILabelValidator? validator = null,
            IFontChecker? fontChecker = null,
            IDiagnosticLogger? logger = null,
            ILabelRenderer? renderer = null)
        {
            _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
            _validator = validator ?? new LabelValidator(new SkiaTextOverflowEvaluator());
            _fontChecker = fontChecker ?? new AllowAllFontChecker();
            _logger = logger ?? NoOpDiagnosticLogger.Instance;
            _renderer = renderer;
        }

        public async Task<AiEditProposal> GenerateProposalAsync(
            string userPrompt,
            AiEditContext context,
            AiAssistantSettings settings,
            CancellationToken ct = default,
            Action<string>? onProgress = null)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            var stopwatch = Stopwatch.StartNew();
            var trace = new List<string>();
            var explicitSecrets = new List<string>();
            if (!string.IsNullOrWhiteSpace(settings?.ProtectedApiKey))
            {
                explicitSecrets.Add(settings!.ProtectedApiKey);
                if (DpapiSecretProtector.Instance.TryUnprotect(settings.ProtectedApiKey, out var plainKey) &&
                    !string.IsNullOrWhiteSpace(plainKey))
                {
                    explicitSecrets.Add(plainKey);
                }
            }

            void EmitStep(string text)
            {
                var safe = AiDiagnosticSanitizer.SanitizeText(text, text, explicitSecrets, maxLength: 260);
                var stamped = $"[{stopwatch.Elapsed.TotalSeconds:0.0}s] {safe}";
                trace.Add(stamped);
                try { onProgress?.Invoke(stamped); } catch { }
            }

            if (string.IsNullOrWhiteSpace(userPrompt) && context.Attachments.Count == 0)
            {
                return new AiEditProposal
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InvalidArgument,
                    ErrorMessage = "请输入编辑指令或添加附件后再发送。"
                };
            }

            if (settings == null || !settings.IsConfigured)
            {
                return new AiEditProposal
                {
                    Succeeded = false,
                    ErrorCode = LabelCraftErrorCode.InvalidArgument,
                    ErrorMessage = "AI 助手尚未配置接口地址或模型名称，请先点击右上角设置按钮完成配置。"
                };
            }

            // Summarize local context & pre-scan facts for progress visibility
            var defaultW = context.CurrentTemplate?.Page?.LabelWidthMm > 0 ? context.CurrentTemplate.Page.LabelWidthMm : 80.0;
            var defaultH = context.CurrentTemplate?.Page?.LabelHeightMm > 0 ? context.CurrentTemplate.Page.LabelHeightMm : 50.0;
            var hasExplicitSize = TryExtractTargetPageSizeMm(userPrompt, context, out var targetW, out var targetH, out var sizeSource);
            var sizeDesc = hasExplicitSize
                ? $"目标画布 {targetW:0.#}×{targetH:0.#} mm（来自{sizeSource}）"
                : $"沿用默认画布 {defaultW:0.#}×{defaultH:0.#} mm";
            var totalBarcodes = context.Attachments.Sum(a => a.DetectedBarcodes?.Count ?? 0);
            var totalBlocks = context.Attachments.Sum(a => a.DetectedLayoutBlocks?.Count ?? 0);
            if (context.Attachments.Count > 0)
            {
                var barcodeKinds = context.Attachments
                    .SelectMany(a => a.DetectedBarcodes ?? new List<DetectedBarcodeHint>())
                    .Select(b => b.Symbology)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var bcText = totalBarcodes > 0
                    ? $"识别条码 {totalBarcodes} 个（{string.Join("/", barcodeKinds)}）"
                    : "未预扫到可读条码";
                EmitStep($"预处理完成：{context.Attachments.Count} 个附件，{bcText}，量尺版面块 {totalBlocks} 个，{sizeDesc}。");
            }
            else
            {
                EmitStep($"已装载上下文（{sizeDesc}），准备发送模型请求。");
            }

            // Prepare candidate assets without mutating current context assets.
            var baseAssets = TemplateEditingHelper.CloneAssets(context.CurrentAssets);
            foreach (var attachment in context.Attachments)
            {
                if (attachment.Kind == AiAttachmentKind.EmbeddedImageAsset &&
                    !string.IsNullOrWhiteSpace(attachment.RegisteredAssetFileName) &&
                    attachment.ImageBytes != null &&
                    attachment.ImageBytes.Length > 0)
                {
                    baseAssets[attachment.RegisteredAssetFileName!] = (byte[])attachment.ImageBytes.Clone();
                }
            }

            // Collect BarTender migration risks if any .btw / BTXML attachment is present.
            var btAttachment = context.Attachments.FirstOrDefault(a => a.Kind == AiAttachmentKind.BarTenderTemplate);
            var migrationRisks = new List<string>();
            if (btAttachment?.BarTenderAnalysis?.DraftResult?.Risks != null)
            {
                foreach (var risk in btAttachment.BarTenderAnalysis.DraftResult.Risks)
                {
                    var label = string.IsNullOrWhiteSpace(risk.ObjectName)
                        ? $"[{risk.RiskType}] {risk.Description}"
                        : $"[{risk.RiskType}] {risk.ObjectName}: {risk.Description}";
                    migrationRisks.Add(AiDiagnosticSanitizer.SanitizeText(label, label));
                }
            }

            var messages = new List<AiChatMessage>
            {
                AiChatMessage.TextMessage("system", BuildSystemPrompt(settings.Model))
            };

            // Include limited recent conversation turns (text only, sanitized).
            foreach (var turn in context.RecentHistory.TakeLast(4))
            {
                if (!string.IsNullOrWhiteSpace(turn.Content))
                {
                    var role = string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";
                    messages.Add(AiChatMessage.TextMessage(role, turn.Content));
                }
            }

            messages.Add(BuildUserMessage(userPrompt, context, btAttachment));

            AiEditProposal? lastProposal = null;

            for (var round = 0; round <= MaxAutoCorrectionRounds; round++)
            {
                EmitStep(round == 0
                    ? $"第 1 轮调用模型（{settings.Model}）生成方案…"
                    : $"第 {round + 1} 轮自动修正：已将脱敏校验问题反馈给模型（{settings.Model}）…");

                var chatResp = await _chatClient.SendChatAsync(
                    new AiChatRequest { Messages = messages, Temperature = 0.2 },
                    settings,
                    ct).ConfigureAwait(false);

                if (!chatResp.Succeeded)
                {
                    EmitStep($"模型调用失败（{TemplateEditingHelper.ToErrorCodeString(chatResp.ErrorCode)}）：{chatResp.ErrorMessage}");
                    return new AiEditProposal
                    {
                        Succeeded = false,
                        ErrorCode = chatResp.ErrorCode,
                        ErrorMessage = chatResp.ErrorMessage,
                        AutoCorrectionRoundsUsed = round,
                        ElapsedMs = stopwatch.ElapsedMilliseconds,
                        ProcessingTrace = trace,
                        MigrationRisks = migrationRisks,
                        BarTenderParseMode = btAttachment?.BarTenderAnalysis?.ParseMode,
                        BarTenderSourceSha256 = btAttachment?.BarTenderAnalysis?.SourceSha256
                    };
                }

                var attempt = EvaluateModelOutput(
                    chatResp.Content,
                    context.CurrentTemplate,
                    btAttachment?.BarTenderInitialDraft,
                    baseAssets);

                attempt.AutoCorrectionRoundsUsed = round;
                attempt.MigrationRisks = migrationRisks;
                attempt.BarTenderParseMode = btAttachment?.BarTenderAnalysis?.ParseMode;
                attempt.BarTenderSourceSha256 = btAttachment?.BarTenderAnalysis?.SourceSha256;

                if (attempt.Succeeded && (attempt.ActionKind == AiProposedActionKind.MessageOnly || attempt.Validation.IsValid))
                {
                    if (attempt.ActionKind == AiProposedActionKind.MessageOnly)
                    {
                        EmitStep("模型返回纯文本答复，无需修改画布。");
                    }
                    else
                    {
                        var elCount = attempt.CandidateTemplate?.Elements.Count ?? attempt.CandidateTemplates.Count;
                        EmitStep($"第 {round + 1} 轮通过 LabelValidator、单行防折行与防重叠校验（元素/模板数：{elCount}）。");
                    }

                    var primaryRef = context.Attachments.FirstOrDefault(a =>
                        a.Kind == AiAttachmentKind.ReferenceImage &&
                        ((a.CroppedReferencePngBytes != null && a.CroppedReferencePngBytes.Length > 0) ||
                         (a.ImageBytes != null && a.ImageBytes.Length > 0)));
                    var primaryRefPng = primaryRef?.CroppedReferencePngBytes ?? primaryRef?.ImageBytes;
                    attempt.PrimaryReferenceUnderlayPng = primaryRefPng;

                    // Scheme 2: Render-vs-Original 2-image visual self-critique refinement (1 extra pass, best-effort fallback).
                    AiEditProposal finalProposal = attempt;
                    if (_renderer != null &&
                        primaryRefPng != null &&
                        primaryRefPng.Length > 0 &&
                        attempt.CandidateTemplate != null &&
                        (attempt.ActionKind == AiProposedActionKind.ReplaceTemplate || attempt.ActionKind == AiProposedActionKind.Patch))
                    {
                        EmitStep("正在本地渲染候选预览图，并与裁正原图执行双图视觉自检精修…");
                        var refined = await TryVisualSelfRefinementAsync(
                            attempt,
                            chatResp.Content,
                            primaryRefPng,
                            context,
                            btAttachment,
                            baseAssets,
                            messages,
                            settings,
                            ct).ConfigureAwait(false);
                        if (refined != null)
                        {
                            refined.AutoCorrectionRoundsUsed = attempt.AutoCorrectionRoundsUsed;
                            refined.MigrationRisks = migrationRisks;
                            refined.BarTenderParseMode = btAttachment?.BarTenderAnalysis?.ParseMode;
                            refined.BarTenderSourceSha256 = btAttachment?.BarTenderAnalysis?.SourceSha256;
                            refined.PrimaryReferenceUnderlayPng = primaryRefPng;
                            refined.VisualRefinementApplied = true;
                            finalProposal = refined;
                            EmitStep("双图视觉自检精修通过校验并已采纳。");
                        }
                        else
                        {
                            EmitStep("双图视觉自检未优于初版或模型不支持视觉对比，已保留初版结果。");
                        }
                    }

                    // Automated Scheme 4: Pure-local deterministic pixel-snap alignment against cropped reference image.
                    if (primaryRef != null &&
                        finalProposal.CandidateTemplate != null &&
                        (finalProposal.ActionKind == AiProposedActionKind.ReplaceTemplate || finalProposal.ActionKind == AiProposedActionKind.Patch))
                    {
                        var aligned = ReferenceImagePixelAligner.AlignTemplateToReference(
                            finalProposal.CandidateTemplate,
                            primaryRef,
                            cand => ValidateCandidateTemplate(cand, finalProposal.CandidateAssets).IsValid);
                        if (aligned.TotalAlignedCount > 0)
                        {
                            finalProposal.CandidateTemplate = aligned.AlignedTemplate;
                            finalProposal.PixelAlignedElementCount = aligned.TotalAlignedCount;
                            EmitStep($"本地自动像素吸附与规整完成：条码锁定 {aligned.BarcodesLockedCount} 项、文字吸附 {aligned.TextsAlignedCount} 项、列/行与实宽规整 {aligned.RegularizedCount} 项。");
                            _logger.LogInfo("AiAssistant", $"Pixel-snap aligner calibrated {aligned.BarcodesLockedCount} barcode(s) and {aligned.TextsAlignedCount} text element(s) to reference pixels.");
                        }
                        else
                        {
                            EmitStep("本地自动像素吸附检查完成：当前坐标与对齐已达稳态，无需额外微调。");
                        }
                    }

                    finalProposal.ElapsedMs = stopwatch.ElapsedMilliseconds;
                    EmitStep($"处理完成（总耗时 {stopwatch.Elapsed.TotalSeconds:0.1}s）。");
                    finalProposal.ProcessingTrace = trace;
                    return finalProposal;
                }

                lastProposal = attempt;
                var issueSummary = attempt.Validation.Issues.Count > 0
                    ? string.Join("；", attempt.Validation.Issues.Take(2).Select(i => AiDiagnosticSanitizer.SanitizeText(i.Message, "校验失败", maxLength: 80)))
                    : AiDiagnosticSanitizer.SanitizeText(attempt.ErrorMessage, "输出不符合协议", maxLength: 100);
                EmitStep($"第 {round + 1} 轮校验未通过（{Math.Max(1, attempt.Validation.Issues.Count)} 项）：{issueSummary}");

                if (round >= MaxAutoCorrectionRounds)
                {
                    break;
                }

                // Append assistant response and strictly sanitized error feedback for auto-correction.
                messages.Add(AiChatMessage.TextMessage("assistant", chatResp.Content));
                var feedback = BuildSanitizedCorrectionFeedback(attempt);
                messages.Add(AiChatMessage.TextMessage("user", feedback));
                _logger.LogInfo("AiAssistant", $"Validation failed on round {round}; requesting sanitized auto-correction round {round + 1}.");
            }

            if (lastProposal != null)
            {
                lastProposal.ElapsedMs = stopwatch.ElapsedMilliseconds;
                lastProposal.ProcessingTrace = trace;
                return lastProposal;
            }

            return new AiEditProposal
            {
                Succeeded = false,
                ErrorCode = LabelCraftErrorCode.InternalError,
                ErrorMessage = "AI 未能生成通过校验的标签方案。",
                AutoCorrectionRoundsUsed = MaxAutoCorrectionRounds,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                ProcessingTrace = trace,
                MigrationRisks = migrationRisks,
                BarTenderParseMode = btAttachment?.BarTenderAnalysis?.ParseMode,
                BarTenderSourceSha256 = btAttachment?.BarTenderAnalysis?.SourceSha256
            };
        }

        private async Task<AiEditProposal?> TryVisualSelfRefinementAsync(
            AiEditProposal baselineProposal,
            string baselineRawContent,
            byte[] croppedReferencePng,
            AiEditContext context,
            AiAttachmentItem? btAttachment,
            Dictionary<string, byte[]> baseAssets,
            List<AiChatMessage> conversationMessages,
            AiAssistantSettings settings,
            CancellationToken ct)
        {
            if (_renderer == null || baselineProposal.CandidateTemplate == null)
            {
                return null;
            }

            try
            {
                var renderedPng = RenderCandidatePreviewPng(baselineProposal.CandidateTemplate, baselineProposal.CandidateAssets);
                if (renderedPng == null || renderedPng.Length == 0)
                {
                    return null;
                }

                var refineMessages = new List<AiChatMessage>(conversationMessages)
                {
                    AiChatMessage.TextMessage("assistant", baselineRawContent)
                };

                var pageW = baselineProposal.CandidateTemplate.Page.LabelWidthMm;
                var pageH = baselineProposal.CandidateTemplate.Page.LabelHeightMm;
                var critiqueMsg = new AiChatMessage { Role = "user" };
                critiqueMsg.Parts.Add(AiChatContentPart.FromText(
                    $"## 视觉自检精修（双图 1:1 对照 · 画布 {pageW:0.#}×{pageH:0.#}mm）\n" +
                    "下面附带两张图片：\n" +
                    "- **第 1 张**：已去边裁正的原始参考标签图。\n" +
                    "- **第 2 张**：你上一轮生成的候选模板在本地实际渲染出的效果图。\n\n" +
                    "请逐项对比两张图的几何尺寸、对齐与完整性：\n" +
                    "1. **完整性核查**：严禁遗漏或删除第 1 张原图中的任何一维码、二维码或文字行（逐一核对数量）；\n" +
                    "2. **条码码制与尺寸**：保持与原图及本地量尺完全一致的码制（DataMatrix 绝不可改为 QrCode），调整 xMm、yMm、widthMm、heightMm，且 1D 条码 widthMm 尽量紧贴实际条码宽度以避免居中留白造成左偏；\n" +
                    "3. **对齐与字号**：同列元素严格共用相同 xMm 左对齐，同行左右元素共用相同 yMm 对齐；修正偏大/偏小或折行的文字；\n" +
                    "4. 严禁引入重叠或越界（无 HRI 条码保持 showHumanReadableText=false 且 hriVisibility=\"None\"）；\n" +
                    "5. 直接输出微调后的完整协议 JSON（使用 mode=\"replace\" 返回完整 template）。"));
                critiqueMsg.Parts.Add(AiChatContentPart.FromImage(croppedReferencePng, "image/png"));
                critiqueMsg.Parts.Add(AiChatContentPart.FromImage(renderedPng, "image/png"));
                refineMessages.Add(critiqueMsg);

                _logger.LogInfo("AiAssistant", "Running Scheme-2 visual self-critique refinement pass (original vs rendered preview).");

                var refineResp = await _chatClient.SendChatAsync(
                    new AiChatRequest { Messages = refineMessages, Temperature = 0.1 },
                    settings,
                    ct).ConfigureAwait(false);

                if (!refineResp.Succeeded || string.IsNullOrWhiteSpace(refineResp.Content))
                {
                    _logger.LogInfo("AiAssistant", "Visual self-critique refinement skipped: chat call failed; keeping validated baseline.");
                    return null;
                }

                var refined = EvaluateModelOutput(
                    refineResp.Content,
                    context.CurrentTemplate,
                    btAttachment?.BarTenderInitialDraft,
                    baseAssets);

                if (refined.Succeeded &&
                    refined.Validation.IsValid &&
                    refined.CandidateTemplate != null &&
                    (refined.ActionKind == AiProposedActionKind.ReplaceTemplate || refined.ActionKind == AiProposedActionKind.Patch))
                {
                    _logger.LogInfo("AiAssistant", "Visual self-critique refinement succeeded and passed validation.");
                    return refined;
                }

                _logger.LogInfo("AiAssistant", "Visual self-critique refinement did not pass validation; keeping validated baseline.");
                return null;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                _logger.LogInfo("AiAssistant", $"Visual self-critique refinement fallback due to exception: {AiDiagnosticSanitizer.SanitizeText(ex.Message, "unknown")}");
                return null;
            }
        }

        private byte[]? RenderCandidatePreviewPng(LabelTemplate template, Dictionary<string, byte[]>? assets)
        {
            if (_renderer == null) return null;
            var expanded = new ExpandedLabelData();
            foreach (var field in template.Fields)
            {
                if (!string.IsNullOrWhiteSpace(field.SdkFieldName))
                {
                    expanded.FieldValues[field.SdkFieldName] = !string.IsNullOrWhiteSpace(field.DefaultValue)
                        ? field.DefaultValue
                        : field.DisplayName;
                }
            }

            using var bmp = _renderer.RenderLabel(
                template,
                expanded,
                assets ?? new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase),
                new RenderOptions
                {
                    Dpi = 150,
                    Mode = RenderMode.Preview,
                    ThrowOnTextOverflow = false,
                    ThrowOnMissingFont = false,
                    ThrowOnLowBarcodeClarity = false,
                    ThrowOnBarcodeDataInvalid = false,
                    AllowEmptyBarcodePlaceholder = true
                });
            if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0)
            {
                return null;
            }

            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private AiEditProposal EvaluateModelOutput(
            string rawContent,
            LabelTemplate? currentTemplate,
            LabelTemplate? barTenderInitialDraft,
            Dictionary<string, byte[]> candidateAssets)
        {
            var cleanedJson = ExtractJsonBlock(rawContent);
            if (string.IsNullOrWhiteSpace(cleanedJson))
            {
                return CreateValidationFailureProposal(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "AI 响应未包含合法的 JSON 对象，请返回约定的 JSON 协议格式。",
                    rawContent);
            }

            try
            {
                using var doc = JsonDocument.Parse(cleanedJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return CreateValidationFailureProposal(
                        LabelCraftErrorCode.TemplateCorrupted,
                        "AI 响应根节点必须为 JSON 对象。",
                        cleanedJson);
                }

                var root = doc.RootElement;
                var assistantMessage = TryGetStringProp(root, "message") ?? "已生成候选标签方案，请核对摘要后点击「应用到画布」。";
                var mode = (TryGetStringProp(root, "mode") ?? string.Empty).Trim().ToLowerInvariant();

                if (mode == "message_only")
                {
                    return new AiEditProposal
                    {
                        Succeeded = true,
                        AssistantMessage = AiDiagnosticSanitizer.SanitizeText(assistantMessage, assistantMessage, maxLength: 1000),
                        ActionKind = AiProposedActionKind.MessageOnly
                    };
                }

                LabelTemplate candidate;
                AiProposedActionKind actionKind;
                string rawChangeJson;

                var hasPatch = TryGetObjectProp(root, "patch", out var patchElem);
                var hasTemplate = TryGetObjectProp(root, "template", out var templateElem);
                var hasTemplates = TryGetArrayProp(root, "templates", out var templatesElem) && templatesElem.GetArrayLength() > 0;

                if (mode == "message_only" || (string.IsNullOrEmpty(mode) && !hasPatch && !hasTemplate && !hasTemplates))
                {
                    return new AiEditProposal
                    {
                        Succeeded = true,
                        AssistantMessage = AiDiagnosticSanitizer.SanitizeText(assistantMessage, assistantMessage, maxLength: 1500),
                        ActionKind = AiProposedActionKind.MessageOnly
                    };
                }
                if (mode == "patch" || (string.IsNullOrEmpty(mode) && hasPatch))
                {
                    if (!hasPatch)
                    {
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.InvalidArgument,
                            "mode 为 patch 时必须提供 patch 对象。",
                            cleanedJson);
                    }

                    var baseTemplate = currentTemplate != null
                        ? TemplateEditingHelper.CloneTemplate(currentTemplate)
                        : (barTenderInitialDraft != null
                            ? TemplateEditingHelper.CloneTemplate(barTenderInitialDraft)
                            : new LabelTemplate { Name = "AI 新建模板" });

                    var normalizedPatchElem = NormalizeJsonForAiDeserialization(patchElem);
                    TemplateEditingHelper.ApplyPatch(baseTemplate, normalizedPatchElem, allowUnmappedProperties: true);
                    TemplateEditingHelper.NormalizeIdsAndFieldNames(baseTemplate);

                    candidate = baseTemplate;
                    actionKind = AiProposedActionKind.Patch;
                    rawChangeJson = patchElem.GetRawText();
                }
                else if (mode == "replace" || (string.IsNullOrEmpty(mode) && hasTemplate))
                {
                    if (!hasTemplate)
                    {
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.InvalidArgument,
                            "mode 为 replace 时必须提供 template 对象。",
                            cleanedJson);
                    }

                    LabelTemplate? parsed;
                    try
                    {
                        var normalizedTemplateJson = NormalizeJsonForAiDeserialization(templateElem).GetRawText();
                        parsed = JsonSerializer.Deserialize<LabelTemplate>(normalizedTemplateJson, TemplateEditingHelper.LenientInputJsonOptions);
                    }
                    catch (JsonException ex)
                    {
                        var pathHint = string.IsNullOrWhiteSpace(ex.Path) ? string.Empty : $"（位置：{ex.Path}）";
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.InvalidArgument,
                            $"template 字段类型或格式不合法{pathHint}：{AiDiagnosticSanitizer.SanitizeText(ex.Message, "请检查字段名与类型。", maxLength: 240)}",
                            templateElem.GetRawText());
                    }
                    catch (NotSupportedException ex)
                    {
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.InvalidArgument,
                            $"template 中的元素缺少有效的 type 类型标识（text/barcode/image/line/rect）：{AiDiagnosticSanitizer.SanitizeText(ex.Message, "请为每个元素指定 type。", maxLength: 240)}",
                            templateElem.GetRawText());
                    }

                    if (parsed == null)
                    {
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.TemplateCorrupted,
                            "无法解析 template 对象。",
                            templateElem.GetRawText());
                    }

                    if (currentTemplate != null && currentTemplate.TemplateId != Guid.Empty)
                    {
                        parsed.TemplateId = currentTemplate.TemplateId;
                    }
                    else if (parsed.TemplateId == Guid.Empty)
                    {
                        parsed.TemplateId = Guid.NewGuid();
                    }

                    TemplateEditingHelper.NormalizeIdsAndFieldNames(parsed);
                    candidate = parsed;
                    actionKind = AiProposedActionKind.ReplaceTemplate;
                    rawChangeJson = templateElem.GetRawText();
                }
                else if (mode == "multi_templates" || (string.IsNullOrEmpty(mode) && hasTemplates))
                {
                    if (!hasTemplates)
                    {
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.InvalidArgument,
                            "mode 为 multi_templates 时必须提供非空的 templates 数组。",
                            cleanedJson);
                    }

                    var multiItems = new List<AiCandidateTemplateItem>();
                    var combinedValidation = new ValidationResult();
                    var idx = 0;
                    foreach (var itemElem in templatesElem.EnumerateArray())
                    {
                        idx++;
                        if (itemElem.ValueKind != JsonValueKind.Object)
                        {
                            combinedValidation.Add(LabelCraftErrorCode.InvalidArgument, $"templates[{idx - 1}] 必须为对象。");
                            continue;
                        }

                        var rawTplElem = itemElem;
                        if (TryGetObjectProp(itemElem, "template", out var innerTpl))
                        {
                            rawTplElem = innerTpl;
                        }

                        LabelTemplate? parsedItem;
                        try
                        {
                            var normalizedItemJson = NormalizeJsonForAiDeserialization(rawTplElem).GetRawText();
                            parsedItem = JsonSerializer.Deserialize<LabelTemplate>(normalizedItemJson, TemplateEditingHelper.LenientInputJsonOptions);
                        }
                        catch (Exception ex) when (ex is JsonException || ex is NotSupportedException)
                        {
                            var errMsg = $"第 {idx} 张模板解析失败：{AiDiagnosticSanitizer.SanitizeText(ex.Message, "字段类型或结构不合法。", maxLength: 180)}";
                            combinedValidation.Add(LabelCraftErrorCode.InvalidArgument, errMsg);
                            multiItems.Add(new AiCandidateTemplateItem
                            {
                                TemplateName = $"标签 #{idx}",
                                Validation = CreateSingleErrorValidation(LabelCraftErrorCode.InvalidArgument, errMsg),
                                Summary = "解析失败"
                            });
                            continue;
                        }

                        if (parsedItem == null)
                        {
                            continue;
                        }

                        parsedItem.TemplateId = Guid.NewGuid();
                        if (string.IsNullOrWhiteSpace(parsedItem.Name))
                        {
                            parsedItem.Name = $"AI 标签 {idx}";
                        }

                        TemplateEditingHelper.NormalizeIdsAndFieldNames(parsedItem);

                        var hasForbiddenBase64 = parsedItem.Elements.OfType<ImageElement>().Any(imgEl =>
                            !string.IsNullOrWhiteSpace(imgEl.AssetFileName) &&
                            imgEl.AssetFileName.Contains("base64", StringComparison.OrdinalIgnoreCase));
                        if (hasForbiddenBase64)
                        {
                            var errMsg = $"模板「{parsedItem.Name}」的 ImageElement.assetFileName 禁止包含 base64 数据。";
                            combinedValidation.Add(LabelCraftErrorCode.InvalidArgument, errMsg);
                            multiItems.Add(new AiCandidateTemplateItem
                            {
                                TemplateName = parsedItem.Name,
                                CandidateTemplate = parsedItem,
                                Validation = CreateSingleErrorValidation(LabelCraftErrorCode.InvalidArgument, errMsg),
                                Summary = $"{parsedItem.Page.LabelWidthMm:0.##}×{parsedItem.Page.LabelHeightMm:0.##} mm · {parsedItem.Elements.Count} 元素"
                            });
                            continue;
                        }

                        var itemValidation = ValidateCandidateTemplate(parsedItem, candidateAssets);
                        foreach (var issue in itemValidation.Issues)
                        {
                            combinedValidation.Add(issue.ErrorCode, $"[{parsedItem.Name}] {issue.Message}", issue.FieldName, issue.ElementId);
                        }

                        multiItems.Add(new AiCandidateTemplateItem
                        {
                            TemplateName = parsedItem.Name,
                            CandidateTemplate = parsedItem,
                            CandidateAssets = TemplateEditingHelper.CloneAssets(candidateAssets),
                            Validation = itemValidation,
                            Summary = $"{parsedItem.Page.LabelWidthMm:0.##}×{parsedItem.Page.LabelHeightMm:0.##} mm · {parsedItem.Elements.Count} 元素 · {parsedItem.Fields.Count} 数据源"
                        });
                    }

                    var allValid = multiItems.Count > 0 && combinedValidation.IsValid;
                    return new AiEditProposal
                    {
                        Succeeded = allValid,
                        ErrorCode = allValid
                            ? LabelCraftErrorCode.None
                            : (combinedValidation.Issues.FirstOrDefault()?.ErrorCode ?? LabelCraftErrorCode.InvalidArgument),
                        ErrorMessage = allValid
                            ? string.Empty
                            : string.Join("；", combinedValidation.Issues.Take(6).Select(i =>
                                $"[{TemplateEditingHelper.ToErrorCodeString(i.ErrorCode)}] {AiDiagnosticSanitizer.SanitizeText(i.Message, "校验未通过")}")),
                        AssistantMessage = AiDiagnosticSanitizer.SanitizeText(assistantMessage, $"已生成 {multiItems.Count} 张候选标签方案。", maxLength: 1500),
                        ActionKind = AiProposedActionKind.MultiTemplates,
                        CandidateTemplates = multiItems,
                        Validation = combinedValidation,
                        RawChangeJson = AiDiagnosticSanitizer.SanitizeText(templatesElem.GetRawText(), templatesElem.GetRawText(), maxLength: 12000)
                    };
                }
                else
                {
                    return CreateValidationFailureProposal(
                        LabelCraftErrorCode.InvalidArgument,
                        "响应 JSON 必须指定 mode 为 patch、replace、multi_templates 或 message_only。",
                        cleanedJson);
                }

                // Reject any inline base64 data URI accidentally placed in assetFileName.
                foreach (var imgEl in candidate.Elements.OfType<ImageElement>())
                {
                    if (!string.IsNullOrWhiteSpace(imgEl.AssetFileName) &&
                        imgEl.AssetFileName.Contains("base64", StringComparison.OrdinalIgnoreCase))
                    {
                        return CreateValidationFailureProposal(
                            LabelCraftErrorCode.InvalidArgument,
                            "ImageElement.assetFileName 禁止包含 base64 数据，必须引用已注册的本地资源名。",
                            rawChangeJson);
                    }
                }

                var validation = ValidateCandidateTemplate(candidate, candidateAssets);
                var diffSummary = TemplateEditingHelper.BuildTemplateDiffSummary(currentTemplate, candidate);

                return new AiEditProposal
                {
                    Succeeded = validation.IsValid,
                    ErrorCode = validation.IsValid
                        ? LabelCraftErrorCode.None
                        : (validation.Issues.FirstOrDefault()?.ErrorCode ?? LabelCraftErrorCode.TemplateCorrupted),
                    ErrorMessage = validation.IsValid
                        ? string.Empty
                        : string.Join("；", validation.Issues.Select(i =>
                            $"[{TemplateEditingHelper.ToErrorCodeString(i.ErrorCode)}] {AiDiagnosticSanitizer.SanitizeText(i.Message, "校验未通过")}")),
                    AssistantMessage = AiDiagnosticSanitizer.SanitizeText(assistantMessage, "已生成候选方案。", maxLength: 1000),
                    ActionKind = actionKind,
                    CandidateTemplate = candidate,
                    CandidateAssets = TemplateEditingHelper.CloneAssets(candidateAssets),
                    DiffSummary = diffSummary,
                    Validation = validation,
                    RawChangeJson = AiDiagnosticSanitizer.SanitizeText(rawChangeJson, rawChangeJson, maxLength: 8000)
                };
            }
            catch (LabelCraftException ex)
            {
                return CreateValidationFailureProposal(
                    ex.ErrorCode,
                    AiDiagnosticSanitizer.SanitizeText(ex.Message, "补丁合并失败。"),
                    cleanedJson);
            }
            catch (JsonException)
            {
                return CreateValidationFailureProposal(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "AI 响应的 JSON 语法损坏，无法解析。",
                    cleanedJson);
            }
            catch (NotSupportedException ex)
            {
                return CreateValidationFailureProposal(
                    LabelCraftErrorCode.InvalidArgument,
                    $"AI 返回的元素结构缺少有效类型标识：{AiDiagnosticSanitizer.SanitizeText(ex.Message, "请为每个元素指定 type。", maxLength: 240)}",
                    cleanedJson);
            }
            catch (Exception ex)
            {
                _logger.LogError("AiAssistant", "INTERNAL_ERROR", $"Unexpected error evaluating AI output: {AiDiagnosticSanitizer.SanitizeText(ex.Message, "evaluation failed")}");
                return CreateValidationFailureProposal(
                    LabelCraftErrorCode.InternalError,
                    "解析 AI 响应时发生异常，请重试或调整提示词。",
                    cleanedJson);
            }
        }

        private ValidationResult ValidateCandidateTemplate(
            LabelTemplate candidate,
            IReadOnlyDictionary<string, byte[]> candidateAssets)
        {
            var result = new ValidationResult();

            if (candidate.Page == null ||
                double.IsNaN(candidate.Page.LabelWidthMm) || double.IsInfinity(candidate.Page.LabelWidthMm) || candidate.Page.LabelWidthMm <= 0 ||
                double.IsNaN(candidate.Page.LabelHeightMm) || double.IsInfinity(candidate.Page.LabelHeightMm) || candidate.Page.LabelHeightMm <= 0)
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, "页面尺寸（labelWidthMm / labelHeightMm）必须为大于 0 的有限数值。");
            }

            foreach (var el in candidate.Elements)
            {
                if (el == null)
                {
                    result.Add(LabelCraftErrorCode.TemplateCorrupted, "模板包含空画布元素。");
                    continue;
                }

                if (double.IsNaN(el.XMm) || double.IsInfinity(el.XMm) ||
                    double.IsNaN(el.YMm) || double.IsInfinity(el.YMm) ||
                    double.IsNaN(el.WidthMm) || double.IsInfinity(el.WidthMm) || el.WidthMm <= 0 ||
                    double.IsNaN(el.HeightMm) || double.IsInfinity(el.HeightMm) || el.HeightMm <= 0)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"元素「{el.Name}」的位置或尺寸非法（widthMm 与 heightMm 必须大于 0）。",
                        elementId: el.Id);
                }

                if (el is TextElement txt && (double.IsNaN(txt.FontSizePt) || double.IsInfinity(txt.FontSizePt) || txt.FontSizePt <= 0))
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"文本元素「{el.Name}」的字号 fontSizePt 必须大于 0。",
                        elementId: el.Id);
                }
            }

            // Check image asset references first.
            foreach (var imgEl in candidate.Elements.OfType<ImageElement>())
            {
                if (string.IsNullOrWhiteSpace(imgEl.AssetFileName) ||
                    !candidateAssets.ContainsKey(imgEl.AssetFileName))
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"图片元素「{imgEl.Name}」引用的资源不存在：{imgEl.AssetFileName}",
                        elementId: imgEl.Id);
                }
            }

            var missingFonts = _fontChecker.FindMissingFonts(candidate);
            var sampleInputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in candidate.Fields)
            {
                if (field != null && field.SourceType == FieldSourceType.ManualInput && !string.IsNullOrEmpty(field.Id))
                {
                    var sampleValue = !string.IsNullOrWhiteSpace(field.DefaultValue)
                        ? field.DefaultValue
                        : (field.FixedLength.HasValue && field.FixedLength.Value > 0
                            ? new string('0', field.FixedLength.Value)
                            : "SAMPLE");
                    sampleInputs[field.Id] = sampleValue;
                }
            }

            var virtualMedia = new PrinterMediaInfo
            {
                PrinterName = "LabelCraftAiValidationVirtual",
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = candidate.Page?.TotalRowWidthMm ?? 0,
                PaperHeightMm = candidate.Page?.LabelHeightMm ?? 0
            };

            var coreValidation = _validator.ValidateBeforeExpand(candidate, virtualMedia, sampleInputs, missingFonts);
            foreach (var issue in coreValidation.Issues)
            {
                result.Add(issue.ErrorCode, issue.Message, issue.FieldName, issue.ElementId);
            }

            AppendLayoutOverlapIssues(candidate, result);

            return result;
        }

        private static void AppendLayoutOverlapIssues(LabelTemplate template, ValidationResult result)
        {
            if (template?.Elements == null || template.Elements.Count < 2)
            {
                return;
            }

            var fieldDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in template.Fields)
            {
                var val = !string.IsNullOrWhiteSpace(f.DefaultValue) ? f.DefaultValue : f.DisplayName;
                if (!string.IsNullOrWhiteSpace(f.Id)) fieldDefaults[f.Id] = val;
                if (!string.IsNullOrWhiteSpace(f.SdkFieldName)) fieldDefaults[f.SdkFieldName] = val;
            }

            var boxes = new List<(string Id, string Name, double X1, double Y1, double X2, double Y2, bool IsBarcodeWithHri)>();
            foreach (var el in template.Elements)
            {
                if (el is LineElement || el is RectElement || el is ImageElement)
                {
                    continue;
                }

                // Detect unintended single-line text wrap / overflow (e.g. fontSize too large for widthMm causing 2nd line to cover barcode below)
                if (el is TextElement txtEl && txtEl.Segments != null && txtEl.Segments.Count > 0)
                {
                    var sampleText = string.Concat(txtEl.Segments.Select(s =>
                        s.IsFieldReference && !string.IsNullOrWhiteSpace(s.Value) && fieldDefaults.TryGetValue(s.Value, out var fv)
                            ? fv
                            : (s.Value ?? string.Empty))).Trim();

                    if (!string.IsNullOrWhiteSpace(sampleText) && !sampleText.Contains('\n') && txtEl.AutoFitMode == TextAutoFitMode.None)
                    {
                        var singleLineH = txtEl.FontSizePt * 0.44;
                        var insetMm = (txtEl.BorderEnabled ? txtEl.BorderWidthMm : 0.0) + txtEl.BorderPaddingMm;
                        var contentWMm = Math.Max(0.1, txtEl.WidthMm - (2.0 * insetMm));
                        var contentHMm = Math.Max(0.1, txtEl.HeightMm - (2.0 * insetMm));
                        var isSingleLineBox = contentHMm < singleLineH * 1.85;
                        if (isSingleLineBox)
                        {
                            var measuredWidthMm = MeasureTextWidthMm(sampleText, txtEl);
                            if (measuredWidthMm > contentWMm * 0.98 && contentWMm > 0.5)
                            {
                                var suggestedPt = Math.Max(5.5, Math.Round(txtEl.FontSizePt * (contentWMm / measuredWidthMm) * 0.96, 1));
                                var tLabel = string.IsNullOrWhiteSpace(txtEl.Name) ? txtEl.Id : txtEl.Name;
                                result.Add(
                                    LabelCraftErrorCode.TextOverflow,
                                    $"单行文本「{tLabel}」实际宽度约 {measuredWidthMm:0.#}mm 超出设定内容宽度 {contentWMm:0.#}mm，会自动折行压住下方元素（请将 fontSizePt 下调至约 {suggestedPt:0.#}pt、开启 autoFitMode 或加宽 widthMm 至 ≥{Math.Ceiling(measuredWidthMm + (2.0 * insetMm) + 1):0}mm）",
                                    elementId: txtEl.Id);
                            }
                        }
                    }
                }

                var x1 = el.XMm;
                var y1 = el.YMm;
                var effectiveWidth = Math.Max(0.1, el.WidthMm);
                var effectiveHeight = Math.Max(0.1, el.HeightMm);
                var isBarcodeWithHri = false;

                if (el is TextElement te && te.Segments != null && te.Segments.Count > 0 && !te.BorderEnabled && !te.InvertColors)
                {
                    var sampleText = string.Concat(te.Segments.Select(s =>
                        s.IsFieldReference && !string.IsNullOrWhiteSpace(s.Value) && fieldDefaults.TryGetValue(s.Value, out var fv)
                            ? fv
                            : (s.Value ?? string.Empty))).Trim();
                    if (!string.IsNullOrWhiteSpace(sampleText) && !sampleText.Contains('\n'))
                    {
                        var measuredW = MeasureTextWidthMm(sampleText, te);
                        if (measuredW > 0.5 && measuredW + 1.2 < effectiveWidth)
                        {
                            // Use actual rendered text width + small pad so trailing empty box space does not false-positive against right-side peers
                            effectiveWidth = measuredW + 1.2;
                        }
                    }
                }

                var x2 = x1 + effectiveWidth;
                if (el is BarcodeElement bc && bc.ShowHumanReadableText)
                {
                    effectiveHeight += 2.8;
                    isBarcodeWithHri = true;
                }

                var y2 = y1 + effectiveHeight;
                var label = string.IsNullOrWhiteSpace(el.Name) ? el.Id : el.Name;
                boxes.Add((el.Id, label, x1, y1, x2, y2, isBarcodeWithHri));
            }

            var reported = 0;
            for (var i = 0; i < boxes.Count && reported < 4; i++)
            {
                for (var j = i + 1; j < boxes.Count && reported < 4; j++)
                {
                    var a = boxes[i];
                    var b = boxes[j];
                    var overlapX = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
                    var overlapY = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
                    if (overlapX > 0.4 && overlapY > -0.2)
                    {
                        if (overlapY > 0.5 && overlapX > 0.4 && overlapX < overlapY && Math.Abs(a.Y1 - b.Y1) < 1.5)
                        {
                            // Same-row horizontal collision
                            result.Add(
                                LabelCraftErrorCode.TextOverflow,
                                $"同行元素「{a.Name}」(x={a.X1:0.#}..{a.X2:0.#}mm) 与「{b.Name}」(x={b.X1:0.#}..{b.X2:0.#}mm) 水平重叠约 {overlapX:0.#}mm（请缩小左侧 widthMm 或右移右侧 xMm）",
                                elementId: b.Id);
                        }
                        else
                        {
                            var hriHint = (a.IsBarcodeWithHri || b.IsBarcodeWithHri)
                                ? "（若条码下方无需可读文字请设 showHumanReadableText=false 且 hriVisibility=None，并加大行距）"
                                : "（请调整 yMm 或 heightMm 拉开至少 1mm 间距）";
                            var desc = overlapY > 0
                                ? $"存在明显重叠（约 {overlapY:0.#}mm）"
                                : $"间距过近（不足 0.2mm，易视觉粘连）";
                            result.Add(
                                LabelCraftErrorCode.TextOverflow,
                                $"元素「{a.Name}」(y={a.Y1:0.#}..{a.Y2:0.#}mm) 与「{b.Name}」(y={b.Y1:0.#}..{b.Y2:0.#}mm) {desc}{hriHint}",
                                elementId: b.Id);
                        }
                        reported++;
                    }
                }
            }
        }

        private static double MeasureTextWidthMm(string text, TextElement element)
        {
            try
            {
                const int refDpi = 203;
                var style = new SKFontStyle(
                    element.IsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                    SKFontStyleWidth.Normal,
                    element.IsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
                using var typeface = SKTypeface.FromFamilyName(string.IsNullOrWhiteSpace(element.FontFamily) ? "Arial" : element.FontFamily, style)
                                     ?? SKTypeface.Default;
                using var paint = new SKPaint
                {
                    Typeface = typeface,
                    TextSize = (float)(element.FontSizePt / 72.0 * refDpi),
                    TextScaleX = (float)(element.FontScaleXPercent / 100.0),
                    IsAntialias = false
                };
                var borderStrokePx = element.BorderEnabled ? Math.Max(1, SkiaLabelRenderer.MmToDots(element.BorderWidthMm, refDpi)) : 0;
                var paddingPx = element.BorderPaddingMm > 0 ? Math.Max(0, SkiaLabelRenderer.MmToDots(element.BorderPaddingMm, refDpi)) : 0;
                var insetPx = borderStrokePx + paddingPx;
                var contentW = Math.Max(1, SkiaLabelRenderer.MmToDots(element.WidthMm, refDpi) - (2 * insetPx));
                var contentH = Math.Max(1, SkiaLabelRenderer.MmToDots(element.HeightMm, refDpi) - (2 * insetPx));
                var fit = TextLayoutEngine.LayoutWithAutoFit(element, text, paint, contentW, contentH, refDpi);
                return fit.Layout.MaxLineWidthPx / (double)refDpi * 25.4;
            }
            catch
            {
                return 0;
            }
        }

        private static double MeasureTextWidthMm(string text, string? fontFamily, double fontSizePt, bool isBold, bool isItalic)
        {
            try
            {
                const float refDpi = 203f;
                var style = new SKFontStyle(
                    isBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                    SKFontStyleWidth.Normal,
                    isItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
                using var typeface = SKTypeface.FromFamilyName(string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily, style)
                                     ?? SKTypeface.Default;
                using var paint = new SKPaint
                {
                    Typeface = typeface,
                    TextSize = (float)(fontSizePt / 72.0 * refDpi),
                    IsAntialias = true
                };
                var px = paint.MeasureText(text);
                return px / refDpi * 25.4;
            }
            catch
            {
                return 0;
            }
        }

        private static string BuildSanitizedCorrectionFeedback(AiEditProposal failedProposal)
        {
            var sb = new StringBuilder();
            sb.AppendLine("你上一轮返回的方案未通过 LabelCraft LabelValidator 校验，请根据以下脱敏错误清单修正后重新返回完整 JSON：");

            if (failedProposal.Validation.Issues.Count > 0)
            {
                foreach (var issue in failedProposal.Validation.Issues)
                {
                    var code = TemplateEditingHelper.ToErrorCodeString(issue.ErrorCode);
                    var msg = AiDiagnosticSanitizer.SanitizeText(issue.Message, "参数不符合规范");
                    sb.Append("- [").Append(code).Append("] ").Append(msg);
                    if (!string.IsNullOrWhiteSpace(issue.ElementId))
                    {
                        sb.Append(" (elementId=").Append(issue.ElementId).Append(')');
                    }
                    if (!string.IsNullOrWhiteSpace(issue.FieldName))
                    {
                        sb.Append(" (field=").Append(issue.FieldName).Append(')');
                    }
                    sb.AppendLine();
                }
            }
            else
            {
                var code = TemplateEditingHelper.ToErrorCodeString(failedProposal.ErrorCode);
                var msg = AiDiagnosticSanitizer.SanitizeText(failedProposal.ErrorMessage, "方案格式或参数错误");
                sb.Append("- [").Append(code).Append("] ").AppendLine(msg);
            }

            sb.AppendLine("只输出严格符合协议的单个 JSON 对象，不要包含额外解释文本。");
            return sb.ToString();
        }

        private static ValidationResult CreateSingleErrorValidation(LabelCraftErrorCode code, string message)
        {
            var vr = new ValidationResult();
            vr.Add(code, message);
            return vr;
        }

        private static bool TryGetArrayProp(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }

            value = default;
            return false;
        }

        private static AiEditProposal CreateValidationFailureProposal(
            LabelCraftErrorCode errorCode,
            string message,
            string rawJson)
        {
            var sanitized = AiDiagnosticSanitizer.SanitizeText(message, "方案校验失败。");
            var vr = new ValidationResult();
            vr.Add(errorCode, sanitized);
            return new AiEditProposal
            {
                Succeeded = false,
                ErrorCode = errorCode,
                ErrorMessage = $"[{TemplateEditingHelper.ToErrorCodeString(errorCode)}] {sanitized}",
                Validation = vr,
                RawChangeJson = AiDiagnosticSanitizer.SanitizeText(rawJson, string.Empty, maxLength: 4000)
            };
        }

        private static string BuildSystemPrompt(string? configuredModelName = null)
        {
            var schemaJson = LabelSchemaBuilder.BuildCompactAiSchemaJson();
            var modelLine = string.IsNullOrWhiteSpace(configuredModelName)
                ? string.Empty
                : $"The underlying LLM model currently configured for this session is \"{configuredModelName.Trim()}\". If the user asks what model you are, answer honestly (mentioning both your own model identity and the configured model name).\n";

            return
                "You are an AI assistant embedded in LabelCraft (an industrial thermal barcode label designer).\n" +
                modelLine +
                "You MUST respond with a single JSON object (no prose outside JSON) following this exact contract:\n" +
                "{\n" +
                "  \"message\": \"面向用户的中文回复（支持 Markdown：标题、**加粗**、`代码高亮`、列表、表格）\",\n" +
                "  \"mode\": \"patch\" | \"replace\" | \"multi_templates\" | \"message_only\",\n" +
                "  \"patch\": { ... optional when mode is patch ... },\n" +
                "  \"template\": { ... optional when mode is replace ... },\n" +
                "  \"templates\": [ { ... LabelTemplate ... }, ... optional when mode is multi_templates ... ]\n" +
                "}\n" +
                "Rules:\n" +
                "1. For general questions, model identity inquiries, or document content analysis/summary (PDF/Word/Excel) where no canvas change is requested, use mode=\"message_only\" and answer naturally and directly without mentioning whether the canvas is blank.\n" +
                "2. Prefer mode=\"patch\" when editing an existing template; use mode=\"replace\" when creating a single brand new label or rebuilding from scratch; use mode=\"multi_templates\" when the user asks to generate multiple distinct labels in one turn (e.g., inner/middle/outer box labels from a spec document).\n" +
                "3. Page size & coordinates: If the user prompt or attached document/BarTender content specifies a label size (e.g. 100x60mm, 70*40, 4x2 inch), you MUST update \"page.labelWidthMm\" and \"page.labelHeightMm\" to match that target size. If no size is specified anywhere, keep the current canvas default size unchanged. All coordinates and dimensions are in millimeters (mm) and must stay strictly inside labelWidthMm x labelHeightMm. Carefully verify yMm + heightMm so adjacent text and barcode rows never overlap (leave >= 1mm vertical gap).\n" +
                "4. Visual fidelity for reference images: if a barcode in the reference image has NO human-readable text directly underneath its bars, you MUST explicitly set \"showHumanReadableText\": false and \"hriVisibility\": \"None\" (default is true and will overlap the next row!). Distinguish QrCode (3 corner finder squares) vs DataMatrix (L-shaped solid/dotted edges, no corner squares). Set \"isBold\": true for bold headings/badges, and ensure each TextElement heightMm >= fontSizePt * 0.45 so text never overflows.\n" +
                "5. Never output base64 image data. For embedded logo/image assets, reference ONLY the provided assetFileName in ImageElement.\n" +
                "6. For BarTender (.btw / BTXML) attachments, refine the provided deterministic local draft and faithfully preserve any migration risks.\n" +
                "7. Label Schema & Constraints:\n" +
                schemaJson;
        }

        private static AiChatMessage BuildUserMessage(
            string userPrompt,
            AiEditContext context,
            AiAttachmentItem? btAttachment)
        {
            var msg = new AiChatMessage { Role = "user" };
            var sb = new StringBuilder();

            sb.AppendLine("## 用户指令");
            sb.AppendLine(string.IsNullOrWhiteSpace(userPrompt) ? "请根据附带的参考素材优化或生成标签模板。" : userPrompt.Trim());
            sb.AppendLine();

            if (context.CurrentTemplate != null)
            {
                sb.AppendLine("## 当前模板上下文 (JSON)");
                sb.AppendLine(JsonSerializer.Serialize(context.CurrentTemplate, TemplateEditingHelper.ModelJsonOptions));
                sb.AppendLine();
            }
            else
            {
                sb.AppendLine("## 当前模板上下文");
                sb.AppendLine("当前为空白未初始化模板，请生成完整模板。");
                sb.AppendLine();
            }

            if (context.SelectedElements.Count > 0)
            {
                sb.AppendLine("## 画布当前选中元素");
                foreach (var sel in context.SelectedElements)
                {
                    sb.AppendLine($"- id={sel.Id}, name={sel.Name}, type={sel.ElementType}");
                }
                sb.AppendLine();
            }

            if (context.InstalledFonts.Count > 0)
            {
                sb.AppendLine("## 本机可用字体摘要");
                sb.AppendLine(string.Join(", ", context.InstalledFonts.Take(40)));
                sb.AppendLine();
            }

            var embeddedImages = context.Attachments.Where(a => a.Kind == AiAttachmentKind.EmbeddedImageAsset).ToList();
            if (embeddedImages.Count > 0)
            {
                sb.AppendLine("## 已本地注册的内嵌图片/Logo 资源（严禁输出 base64，请直接引用 assetFileName）");
                foreach (var img in embeddedImages)
                {
                    sb.AppendLine($"- fileName={img.FileName}, assetFileName={img.RegisteredAssetFileName}, size={img.ImageWidthPx}x{img.ImageHeightPx}px, aspectRatio={img.ImageAspectRatio:0.####}");
                }
                sb.AppendLine();
            }

            var refImages = context.Attachments.Where(a => a.Kind == AiAttachmentKind.ReferenceImage).ToList();
            if (refImages.Count > 0)
            {
                sb.AppendLine("## 视觉参考图说明");
                sb.AppendLine("用户附带了参考图用于版面仿制或对照修改，请结合附带图片还原排版结构、元素位置与比例。");
                sb.AppendLine();
            }

            var sampleFiles = context.Attachments.Where(a => a.Kind == AiAttachmentKind.DataSampleFile).ToList();
            if (sampleFiles.Count > 0)
            {
                sb.AppendLine("## 数据/模板样本参考（已按上限截断）");
                foreach (var sample in sampleFiles)
                {
                    sb.AppendLine($"### 附件：{sample.FileName}{(sample.IsSampleTruncated ? " (已截断)" : string.Empty)}");
                    sb.AppendLine(sample.SampleSummaryText ?? string.Empty);
                    sb.AppendLine();
                }
            }

            var defaultW = context.CurrentTemplate?.Page?.LabelWidthMm > 0 ? context.CurrentTemplate.Page.LabelWidthMm : 80.0;
            var defaultH = context.CurrentTemplate?.Page?.LabelHeightMm > 0 ? context.CurrentTemplate.Page.LabelHeightMm : 50.0;
            var hasExplicitSize = TryExtractTargetPageSizeMm(userPrompt, context, out var detectedW, out var detectedH, out var sizeSource);
            var pageWidthMm = hasExplicitSize ? detectedW : defaultW;
            var pageHeightMm = hasExplicitSize ? detectedH : defaultH;

            sb.AppendLine("## 目标画布尺寸指令");
            if (hasExplicitSize)
            {
                sb.AppendLine($"已从{sizeSource}识别到目标标签尺寸：**{pageWidthMm:0.#} × {pageHeightMm:0.#} mm**。请务必将输出模板的 `page.labelWidthMm` 设为 {pageWidthMm:0.#}、`page.labelHeightMm` 设为 {pageHeightMm:0.#}，并按该尺寸排版。");
            }
            else
            {
                sb.AppendLine($"提示词与附件未指定新尺寸，请保持当前默认画布尺寸：**{pageWidthMm:0.#} × {pageHeightMm:0.#} mm**。");
            }
            sb.AppendLine();

            var allDetectedBarcodes = context.Attachments
                .Where(a => a.DetectedBarcodes != null && a.DetectedBarcodes.Count > 0)
                .SelectMany(a => a.DetectedBarcodes.Select(b => (a.FileName, Barcode: b)))
                .ToList();
            if (allDetectedBarcodes.Count > 0)
            {
                sb.AppendLine($"## 本地 ZXing + SkiaSharp 像素量尺识别出的真实条码/二维码坐标（已按当前画布 {pageWidthMm:0.#}×{pageHeightMm:0.#}mm 换算，请严格采用以下 symbology、内容与毫米尺寸）");
                foreach (var entry in allDetectedBarcodes)
                {
                    var b = entry.Barcode;
                    var xMm = Math.Round(b.XPercent / 100.0 * pageWidthMm, 1);
                    var yMm = Math.Round(b.YPercent / 100.0 * pageHeightMm, 1);
                    var wMm = Math.Round(b.WidthPercent / 100.0 * pageWidthMm, 1);
                    var hMm = Math.Round(b.HeightPercent / 100.0 * pageHeightMm, 1);
                    sb.AppendLine($"- 来源={entry.FileName}, symbology={b.Symbology}, decodedText=\"{b.DecodedText}\", xMm={xMm:0.0}, yMm={yMm:0.0}, widthMm={wMm:0.0}, heightMm={hMm:0.0}");
                }
                sb.AppendLine();
            }

            var layoutMeasuredImages = refImages.Where(r => r.DetectedLayoutBlocks != null && r.DetectedLayoutBlocks.Count > 0).ToList();
            if (layoutMeasuredImages.Count > 0)
            {
                sb.AppendLine($"## 本地像素量尺提取出的文字/内容块精确坐标（已自动去除外围灰边阴影并映射到 {pageWidthMm:0.#}×{pageHeightMm:0.#}mm，请按此坐标与估算字号精准还原）");
                foreach (var img in layoutMeasuredImages)
                {
                    sb.AppendLine($"### 参考图量尺：{img.FileName}{(img.WasAutoCropped ? "（已自动裁去外围阴影/画布边距）" : string.Empty)}");
                    var idx = 1;
                    foreach (var blk in img.DetectedLayoutBlocks)
                    {
                        var xMm = Math.Round(blk.XPercent / 100.0 * pageWidthMm, 1);
                        var yMm = Math.Round(blk.YPercent / 100.0 * pageHeightMm, 1);
                        var wMm = Math.Round(blk.WidthPercent / 100.0 * pageWidthMm, 1);
                        var hMm = Math.Round(blk.HeightPercent / 100.0 * pageHeightMm, 1);
                        var estPt = Math.Clamp(Math.Round(hMm * 3.0, 1), 5.0, 28.0);
                        sb.AppendLine($"- Block#{idx++}: xMm={xMm:0.0}, yMm={yMm:0.0}, widthMm={wMm:0.0}, heightMm={hMm:0.0}, estFontPt≈{estPt:0.#}pt");
                    }
                    sb.AppendLine();
                }
            }

            var docFiles = context.Attachments.Where(a => a.Kind == AiAttachmentKind.DocumentFile).ToList();
            if (docFiles.Count > 0)
            {
                sb.AppendLine("## 办公文档内容（PDF / Word / Excel 已提取文本与表格，请准确解读内容并按用户需求总结或生成/修改标签）");
                foreach (var doc in docFiles)
                {
                    sb.AppendLine($"### 文档附件：{doc.FileName}{(doc.IsSampleTruncated ? " (已截断)" : string.Empty)}");
                    sb.AppendLine(doc.SampleSummaryText ?? string.Empty);
                    sb.AppendLine();
                }
            }

            if (btAttachment != null)
            {
                sb.AppendLine("## BarTender 本地只读确定性解析报告与初始草稿");
                sb.AppendLine("请基于以下真实解析结果精修标签，切勿伪造未提取的字段或忽略迁移风险：");
                sb.AppendLine(btAttachment.SampleSummaryText ?? string.Empty);
                sb.AppendLine();
            }

            msg.Parts.Add(AiChatContentPart.FromText(sb.ToString()));

            if (context.IncludeCanvasSnapshot && context.CanvasSnapshotPng != null && context.CanvasSnapshotPng.Length > 0)
            {
                msg.Parts.Add(AiChatContentPart.FromImage(context.CanvasSnapshotPng, "image/png"));
            }

            foreach (var refImg in refImages)
            {
                var sendBytes = (refImg.CroppedReferencePngBytes != null && refImg.CroppedReferencePngBytes.Length > 0)
                    ? refImg.CroppedReferencePngBytes
                    : refImg.ImageBytes;
                if (sendBytes != null && sendBytes.Length > 0)
                {
                    msg.Parts.Add(AiChatContentPart.FromImage(sendBytes, "image/png"));
                }
            }

            if (btAttachment?.BarTenderDraftPreviewPng != null && btAttachment.BarTenderDraftPreviewPng.Length > 0)
            {
                msg.Parts.Add(AiChatContentPart.FromImage(btAttachment.BarTenderDraftPreviewPng, "image/png"));
            }

            return msg;
        }

        private static JsonElement NormalizeJsonForAiDeserialization(JsonElement source)
        {
            if (source.ValueKind != JsonValueKind.Object)
            {
                return source;
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                WriteNormalizedObject(writer, source, isElementObject: false);
            }

            using var doc = JsonDocument.Parse(ms.ToArray());
            return doc.RootElement.Clone();
        }

        private static void WriteNormalizedObject(Utf8JsonWriter writer, JsonElement obj, bool isElementObject)
        {
            writer.WriteStartObject();

            if (isElementObject)
            {
                // System.Text.Json polymorphic discriminator ("type") MUST appear first and in exact lowercase.
                string? discriminator = null;
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "type", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop.Name, "$type", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop.Name, "elementType", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop.Name, "kind", StringComparison.OrdinalIgnoreCase))
                    {
                        discriminator = NormalizeElementTypeToken(prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null);
                        if (!string.IsNullOrWhiteSpace(discriminator))
                        {
                            break;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(discriminator))
                {
                    discriminator = InferElementTypeFromProperties(obj);
                }

                if (!string.IsNullOrWhiteSpace(discriminator))
                {
                    writer.WriteString("type", discriminator);
                }

                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, "type", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop.Name, "$type", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var propName = prop.Name;
                    if (string.Equals(propName, "bold", StringComparison.OrdinalIgnoreCase))
                    {
                        propName = "isBold";
                    }
                    else if (string.Equals(propName, "italic", StringComparison.OrdinalIgnoreCase))
                    {
                        propName = "isItalic";
                    }

                    writer.WritePropertyName(propName);
                    WriteNormalizedValue(writer, prop.Value, propName);
                }
            }
            else
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    var propName = prop.Name;
                    if (string.Equals(propName, "bold", StringComparison.OrdinalIgnoreCase))
                    {
                        propName = "isBold";
                    }
                    else if (string.Equals(propName, "italic", StringComparison.OrdinalIgnoreCase))
                    {
                        propName = "isItalic";
                    }

                    writer.WritePropertyName(propName);
                    WriteNormalizedValue(writer, prop.Value, propName);
                }
            }

            writer.WriteEndObject();
        }

        private static void WriteNormalizedValue(Utf8JsonWriter writer, JsonElement value, string propertyName)
        {
            if (value.ValueKind == JsonValueKind.Array &&
                (string.Equals(propertyName, "elements", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(propertyName, "upsertElements", StringComparison.OrdinalIgnoreCase)))
            {
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        WriteNormalizedObject(writer, item, isElementObject: true);
                    }
                    else
                    {
                        item.WriteTo(writer);
                    }
                }
                writer.WriteEndArray();
                return;
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                WriteNormalizedObject(writer, value, isElementObject: false);
                return;
            }

            value.WriteTo(writer);
        }

        private static string InferElementTypeFromProperties(JsonElement obj)
        {
            var hasSymbology = false;
            var hasAsset = false;
            var hasOrientation = false;
            var hasShape = false;

            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, "symbology", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(prop.Name, "showHumanReadableText", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(prop.Name, "xDimensionMm", StringComparison.OrdinalIgnoreCase))
                {
                    hasSymbology = true;
                }
                else if (string.Equals(prop.Name, "assetFileName", StringComparison.OrdinalIgnoreCase))
                {
                    hasAsset = true;
                }
                else if (string.Equals(prop.Name, "orientation", StringComparison.OrdinalIgnoreCase))
                {
                    hasOrientation = true;
                }
                else if (string.Equals(prop.Name, "shapeKind", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "cornerRadiusMm", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(prop.Name, "isFilled", StringComparison.OrdinalIgnoreCase))
                {
                    hasShape = true;
                }
            }

            if (hasSymbology) return "barcode";
            if (hasAsset) return "image";
            if (hasOrientation) return "line";
            if (hasShape) return "rect";
            return "text";
        }

        private static string? NormalizeElementTypeToken(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var lower = raw!.Trim().ToLowerInvariant();
            return lower switch
            {
                "text" or "textelement" or "label" => "text",
                "barcode" or "barcodeelement" or "qr" or "qrcode" or "datamatrix" => "barcode",
                "image" or "imageelement" or "picture" or "logo" => "image",
                "line" or "lineelement" => "line",
                "rect" or "rectangle" or "rectelement" or "shape" or "shapeelement" or "box" => "rect",
                _ => lower
            };
        }

        // Matches explicit dimensions such as: 100x60mm, 100*60, 70×40 mm, 4x2 inch, 10x6cm, 宽100高60
        private static readonly Regex ExplicitDimensionRegex = new Regex(
            @"(?<w>\d{1,3}(?:\.\d{1,2})?)\s*(?:mm|毫米|cm|厘米|in|inch|英寸)?\s*[xX×\*]\s*(?<h>\d{1,3}(?:\.\d{1,2})?)\s*(?<unit>mm|毫米|cm|厘米|in|inch|英寸)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex WidthHeightLabeledRegex = new Regex(
            @"(?:宽|width)\s*[:：=]?\s*(?<w>\d{1,3}(?:\.\d{1,2})?)\s*(?<unit1>mm|毫米|cm|厘米|in|inch|英寸)?\s*[,，\s;；]*?(?:高|长|height)\s*[:：=]?\s*(?<h>\d{1,3}(?:\.\d{1,2})?)\s*(?<unit2>mm|毫米|cm|厘米|in|inch|英寸)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        internal static bool TryExtractTargetPageSizeMm(
            string? userPrompt,
            AiEditContext context,
            out double widthMm,
            out double heightMm,
            out string sourceLabel)
        {
            widthMm = 0;
            heightMm = 0;
            sourceLabel = string.Empty;

            // 1. User prompt has highest priority
            if (!string.IsNullOrWhiteSpace(userPrompt) &&
                TryParseDimensionFromText(userPrompt!, requireUnitOrKeyword: false, out widthMm, out heightMm))
            {
                sourceLabel = "用户提示词";
                return true;
            }

            // 2. BarTender template deterministic parsed page size
            var bt = context.Attachments.FirstOrDefault(a => a.Kind == AiAttachmentKind.BarTenderTemplate);
            if (bt?.BarTenderInitialDraft?.Page != null &&
                bt.BarTenderInitialDraft.Page.LabelWidthMm >= 10 &&
                bt.BarTenderInitialDraft.Page.LabelHeightMm >= 10)
            {
                widthMm = Math.Round(bt.BarTenderInitialDraft.Page.LabelWidthMm, 1);
                heightMm = Math.Round(bt.BarTenderInitialDraft.Page.LabelHeightMm, 1);
                sourceLabel = $"BarTender 模板（{bt.FileName}）";
                return true;
            }

            // 3. Document or sample files (require explicit unit or dimension keyword to avoid matching part numbers)
            foreach (var att in context.Attachments.Where(a =>
                         a.Kind == AiAttachmentKind.DocumentFile || a.Kind == AiAttachmentKind.DataSampleFile))
            {
                if (!string.IsNullOrWhiteSpace(att.SampleSummaryText) &&
                    TryParseDimensionFromText(att.SampleSummaryText!, requireUnitOrKeyword: true, out widthMm, out heightMm))
                {
                    sourceLabel = $"附件文档（{att.FileName}）";
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseDimensionFromText(
            string text,
            bool requireUnitOrKeyword,
            out double widthMm,
            out double heightMm)
        {
            widthMm = 0;
            heightMm = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            // First try explicit "宽100高60" / "width: 100 height: 60"
            var labeledMatch = WidthHeightLabeledRegex.Match(text);
            if (labeledMatch.Success &&
                TryConvertDimensionPairToMm(
                    labeledMatch.Groups["w"].Value,
                    labeledMatch.Groups["h"].Value,
                    !string.IsNullOrEmpty(labeledMatch.Groups["unit2"].Value) ? labeledMatch.Groups["unit2"].Value : labeledMatch.Groups["unit1"].Value,
                    out widthMm,
                    out heightMm))
            {
                return true;
            }

            // Then try "100x60mm" / "70*40" / "4x2 inch"
            foreach (Match m in ExplicitDimensionRegex.Matches(text))
            {
                var unit = m.Groups["unit"].Value;
                if (requireUnitOrKeyword && string.IsNullOrWhiteSpace(unit))
                {
                    // Check surrounding 24 chars for size keywords when unit is omitted in long docs
                    var ctxStart = Math.Max(0, m.Index - 24);
                    var ctxLen = Math.Min(text.Length - ctxStart, m.Length + 36);
                    var snippet = text.Substring(ctxStart, ctxLen);
                    if (!snippet.Contains("尺寸") && !snippet.Contains("规格") && !snippet.Contains("大小") &&
                        !snippet.Contains("size", StringComparison.OrdinalIgnoreCase) &&
                        !snippet.Contains("label", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                if (TryConvertDimensionPairToMm(m.Groups["w"].Value, m.Groups["h"].Value, unit, out widthMm, out heightMm))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryConvertDimensionPairToMm(
            string wStr,
            string hStr,
            string? unit,
            out double widthMm,
            out double heightMm)
        {
            widthMm = 0;
            heightMm = 0;
            if (!double.TryParse(wStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) ||
                !double.TryParse(hStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h))
            {
                return false;
            }

            var u = (unit ?? string.Empty).Trim().ToLowerInvariant();
            double factor = 1.0;
            if (u is "cm" or "厘米") factor = 10.0;
            else if (u is "in" or "inch" or "英寸") factor = 25.4;

            var convW = Math.Round(w * factor, 1);
            var convH = Math.Round(h * factor, 1);
            if (convW < 10.0 || convW > 300.0 || convH < 10.0 || convH > 300.0)
            {
                return false;
            }

            widthMm = convW;
            heightMm = convH;
            return true;
        }

        private static string ExtractJsonBlock(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return string.Empty;
            }

            var trimmed = raw.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var firstNewLine = trimmed.IndexOf('\n');
                if (firstNewLine >= 0)
                {
                    trimmed = trimmed.Substring(firstNewLine + 1);
                }
                var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
                if (lastFence >= 0)
                {
                    trimmed = trimmed.Substring(0, lastFence);
                }
                trimmed = trimmed.Trim();
            }

            var start = trimmed.IndexOf('{');
            var end = trimmed.LastIndexOf('}');
            if (start >= 0 && end > start)
            {
                return trimmed.Substring(start, end - start + 1);
            }

            return trimmed;
        }

        private static string? TryGetStringProp(JsonElement obj, string name)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.String)
                {
                    return prop.Value.GetString();
                }
            }
            return null;
        }

        private static bool TryGetObjectProp(JsonElement obj, string name, out JsonElement value)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.Object)
                {
                    value = prop.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private sealed class AllowAllFontChecker : IFontChecker
        {
            public bool IsFontInstalled(string fontFamily) => true;
            public IReadOnlyList<string> FindMissingFonts(LabelTemplate template) => Array.Empty<string>();
        }

        private sealed class NoOpDiagnosticLogger : IDiagnosticLogger
        {
            public static NoOpDiagnosticLogger Instance { get; } = new NoOpDiagnosticLogger();
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null) { }
        }
    }
}
