using System;
using System.Collections.Generic;
using System.Text.Json;
using AutoLabel.Core.Editing;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;

namespace AutoLabel.Mcp.Services
{
    public static class TemplateMergeHelper
    {
        internal static JsonSerializerOptions ModelJsonOptions => TemplateEditingHelper.ModelJsonOptions;

        public static string ComputeDesignFingerprint(
            LabelTemplate template,
            IReadOnlyDictionary<string, byte[]>? assets) =>
            TemplateEditingHelper.ComputeDesignFingerprint(template, assets);

        public static Guid ResolveTemplateId(LoadedTemplate loaded) =>
            TemplateEditingHelper.ResolveTemplateId(loaded);

        public static LabelTemplate CloneTemplate(LabelTemplate source) =>
            TemplateEditingHelper.CloneTemplate(source);

        public static Dictionary<string, byte[]> CloneAssets(IReadOnlyDictionary<string, byte[]>? source) =>
            TemplateEditingHelper.CloneAssets(source);

        public static TemplateRuntimeState ReconcileRuntimeState(
            LabelTemplate targetTemplate,
            TemplateRuntimeState? authoritativeState) =>
            TemplateEditingHelper.ReconcileRuntimeState(targetTemplate, authoritativeState);

        public static void NormalizeIdsAndFieldNames(LabelTemplate template) =>
            TemplateEditingHelper.NormalizeIdsAndFieldNames(template);

        public static void ApplyPatch(LabelTemplate target, JsonElement patch) =>
            TemplateEditingHelper.ApplyPatch(target, patch);
    }
}
