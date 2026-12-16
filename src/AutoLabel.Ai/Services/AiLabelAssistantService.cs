using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AutoLabel.Ai.Client;
using AutoLabel.Ai.Models;
using AutoLabel.Ai.Security;
using AutoLabel.Core.Configuration;
using AutoLabel.Core.Diagnostics;
using AutoLabel.Core.Editing;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;
using AutoLabel.Core.Validation;
using AutoLabel.Rendering.Fonts;

namespace AutoLabel.Ai.Services
{
    public sealed class AiLabelAssistantService
    {
        public const int MaxAutoCorrectionRounds = 2;

        private readonly IAiChatClient _chatClient;
        private readonly ILabelValidator _validator;
        private readonly IFontChecker _fontChecker;
        private readonly IDiagnosticLogger _logger;

        public AiLabelAssistantService(
            IAiChatClient chatClient,
            ILabelValidator? validator = null,
            IFontChecker? fontChecker = null,
            IDiagnosticLogger? logger = null)
        {
            _chatClient = chatClient ?? throw new ArgumentNullException(nameof(chatClient));
            _validator = validator ?? new LabelValidator();
            _fontChecker = fontChecker ?? new AllowAllFontChecker();
            _logger = logger ?? NoOpDiagnosticLogger.Instance;
        }

        public async Task<AiEditProposal> GenerateProposalAsync(
            string userPrompt,
            AiEditContext context,
            AiAssistantSettings settings,
            CancellationToken ct = default)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (string.IsNullOrWhiteSpace(userPrompt) && context.Attachments.Count == 0)
            {
                return new AiEditProposal
                {
                    Succeeded = false,
                    ErrorCode = AutoLabelErrorCode.InvalidArgument,
                    ErrorMessage = "请输入编辑指令或添加附件后再发送。"
                };
            }

            if (settings == null || !settings.IsConfigured)
            {
                return new AiEditProposal
                {
                    Succeeded = false,
                    ErrorCode = AutoLabelErrorCode.InvalidArgument,
                    ErrorMessage = "AI 助手尚未配置接口地址或模型名称，请先点击右上角设置按钮完成配置。"
                };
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
                AiChatMessage.TextMessage("system", BuildSystemPrompt())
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
                var chatResp = await _chatClient.SendChatAsync(
                    new AiChatRequest { Messages = messages, Temperature = 0.2 },
                    settings,
                    ct).ConfigureAwait(false);

                if (!chatResp.Succeeded)
                {
                    return new AiEditProposal
                    {
                        Succeeded = false,
                        ErrorCode = chatResp.ErrorCode,
                        ErrorMessage = chatResp.ErrorMessage,
                        AutoCorrectionRoundsUsed = round,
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
                    return attempt;
                }

                lastProposal = attempt;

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

            return lastProposal ?? new AiEditProposal
            {
                Succeeded = false,
                ErrorCode = AutoLabelErrorCode.InternalError,
                ErrorMessage = "AI 未能生成通过校验的标签方案。",
                AutoCorrectionRoundsUsed = MaxAutoCorrectionRounds,
                MigrationRisks = migrationRisks,
                BarTenderParseMode = btAttachment?.BarTenderAnalysis?.ParseMode,
                BarTenderSourceSha256 = btAttachment?.BarTenderAnalysis?.SourceSha256
            };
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
                    AutoLabelErrorCode.TemplateCorrupted,
                    "AI 响应未包含合法的 JSON 对象，请返回约定的 JSON 协议格式。",
                    rawContent);
            }

            try
            {
                using var doc = JsonDocument.Parse(cleanedJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return CreateValidationFailureProposal(
                        AutoLabelErrorCode.TemplateCorrupted,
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

                if (mode == "patch" || (string.IsNullOrEmpty(mode) && hasPatch))
                {
                    if (!hasPatch)
                    {
                        return CreateValidationFailureProposal(
                            AutoLabelErrorCode.InvalidArgument,
                            "mode 为 patch 时必须提供 patch 对象。",
                            cleanedJson);
                    }

                    var baseTemplate = currentTemplate != null
                        ? TemplateEditingHelper.CloneTemplate(currentTemplate)
                        : (barTenderInitialDraft != null
                            ? TemplateEditingHelper.CloneTemplate(barTenderInitialDraft)
                            : new LabelTemplate { Name = "AI 新建模板" });

                    TemplateEditingHelper.ApplyPatch(baseTemplate, patchElem);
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
                            AutoLabelErrorCode.InvalidArgument,
                            "mode 为 replace 时必须提供 template 对象。",
                            cleanedJson);
                    }

                    LabelTemplate? parsed;
                    try
                    {
                        parsed = JsonSerializer.Deserialize<LabelTemplate>(templateElem.GetRawText(), TemplateEditingHelper.InputJsonOptions);
                    }
                    catch (JsonException)
                    {
                        return CreateValidationFailureProposal(
                            AutoLabelErrorCode.InvalidArgument,
                            "template 包含未知属性或非法字段类型。",
                            templateElem.GetRawText());
                    }

                    if (parsed == null)
                    {
                        return CreateValidationFailureProposal(
                            AutoLabelErrorCode.TemplateCorrupted,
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
                else
                {
                    return CreateValidationFailureProposal(
                        AutoLabelErrorCode.InvalidArgument,
                        "响应 JSON 必须指定 mode 为 patch、replace 或 message_only。",
                        cleanedJson);
                }

                // Reject any inline base64 data URI accidentally placed in assetFileName.
                foreach (var imgEl in candidate.Elements.OfType<ImageElement>())
                {
                    if (!string.IsNullOrWhiteSpace(imgEl.AssetFileName) &&
                        imgEl.AssetFileName.Contains("base64", StringComparison.OrdinalIgnoreCase))
                    {
                        return CreateValidationFailureProposal(
                            AutoLabelErrorCode.InvalidArgument,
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
                        ? AutoLabelErrorCode.None
                        : (validation.Issues.FirstOrDefault()?.ErrorCode ?? AutoLabelErrorCode.TemplateCorrupted),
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
            catch (AutoLabelException ex)
            {
                return CreateValidationFailureProposal(
                    ex.ErrorCode,
                    AiDiagnosticSanitizer.SanitizeText(ex.Message, "补丁合并失败。"),
                    cleanedJson);
            }
            catch (JsonException)
            {
                return CreateValidationFailureProposal(
                    AutoLabelErrorCode.TemplateCorrupted,
                    "AI 响应的 JSON 语法损坏，无法解析。",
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
                result.Add(AutoLabelErrorCode.TemplateCorrupted, "页面尺寸（labelWidthMm / labelHeightMm）必须为大于 0 的有限数值。");
            }

            foreach (var el in candidate.Elements)
            {
                if (el == null)
                {
                    result.Add(AutoLabelErrorCode.TemplateCorrupted, "模板包含空画布元素。");
                    continue;
                }

                if (double.IsNaN(el.XMm) || double.IsInfinity(el.XMm) ||
                    double.IsNaN(el.YMm) || double.IsInfinity(el.YMm) ||
                    double.IsNaN(el.WidthMm) || double.IsInfinity(el.WidthMm) || el.WidthMm <= 0 ||
                    double.IsNaN(el.HeightMm) || double.IsInfinity(el.HeightMm) || el.HeightMm <= 0)
                {
                    result.Add(
                        AutoLabelErrorCode.TemplateCorrupted,
                        $"元素「{el.Name}」的位置或尺寸非法（widthMm 与 heightMm 必须大于 0）。",
                        elementId: el.Id);
                }

                if (el is TextElement txt && (double.IsNaN(txt.FontSizePt) || double.IsInfinity(txt.FontSizePt) || txt.FontSizePt <= 0))
                {
                    result.Add(
                        AutoLabelErrorCode.TemplateCorrupted,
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
                        AutoLabelErrorCode.TemplateCorrupted,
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
                PrinterName = "AutoLabelAiValidationVirtual",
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

            return result;
        }

        private static string BuildSanitizedCorrectionFeedback(AiEditProposal failedProposal)
        {
            var sb = new StringBuilder();
            sb.AppendLine("你上一轮返回的方案未通过 AutoLabel LabelValidator 校验，请根据以下脱敏错误清单修正后重新返回完整 JSON：");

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

        private static AiEditProposal CreateValidationFailureProposal(
            AutoLabelErrorCode errorCode,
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

        private static string BuildSystemPrompt()
        {
            var schemaJson = LabelSchemaBuilder.BuildCompactAiSchemaJson();
            return
                "You are AutoLabel AI Label Editor Assistant (industrial thermal barcode label designer).\n" +
                "You MUST respond with a single JSON object (no markdown prose outside JSON) following this exact contract:\n" +
                "{\n" +
                "  \"message\": \"简短中文说明你做了哪些修改或生成内容\",\n" +
                "  \"mode\": \"patch\" | \"replace\" | \"message_only\",\n" +
                "  \"patch\": { ... optional when mode is patch ... },\n" +
                "  \"template\": { ... optional when mode is replace ... }\n" +
                "}\n" +
                "Rules:\n" +
                "1. Prefer mode=\"patch\" when editing an existing template; use mode=\"replace\" when creating a brand new label or rebuilding from scratch.\n" +
                "2. All coordinates and dimensions are in millimeters (mm) and must stay strictly inside labelWidthMm x labelHeightMm.\n" +
                "3. Never output base64 image data. For embedded logo/image assets, reference ONLY the provided assetFileName in ImageElement.\n" +
                "4. For BarTender (.btw / BTXML) attachments, refine the provided deterministic local draft and faithfully preserve any migration risks.\n" +
                "5. Label Schema & Constraints:\n" +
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
                if (refImg.ImageBytes != null && refImg.ImageBytes.Length > 0)
                {
                    msg.Parts.Add(AiChatContentPart.FromImage(refImg.ImageBytes, refImg.MimeType));
                }
            }

            if (btAttachment?.BarTenderDraftPreviewPng != null && btAttachment.BarTenderDraftPreviewPng.Length > 0)
            {
                msg.Parts.Add(AiChatContentPart.FromImage(btAttachment.BarTenderDraftPreviewPng, "image/png"));
            }

            return msg;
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
