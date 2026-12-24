using System;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Batch
{
    public static class SerialRuleChangeEvaluator
    {
        /// <summary>
        /// Evaluates rule changes against existing SerialProgress per REQ-DES-05:
        /// - Prefix or Suffix changed -> RequiresManualConfirmation = true.
        /// - Prefix &amp; Suffix unchanged, DigitLength increased -> keep LastUsedNumber, zero-pad automatically.
        /// - DigitLength decreased -> RequiresManualConfirmation = true.
        /// - InitialStart changed alone -> does NOT affect existing progress.
        /// </summary>
        public static bool RequiresManualConfirmation(TemplateField? field, TemplateRuntimeState? state)
        {
            if (field == null || field.SourceType != FieldSourceType.SerialNumber || field.SerialRule == null || state == null)
            {
                return false;
            }

            if (!state.SerialProgressMap.TryGetValue(field.Id, out var progress) || progress == null)
            {
                return false;
            }

            var newPrefix = field.SerialRule.Prefix ?? string.Empty;
            var newSuffix = field.SerialRule.Suffix ?? string.Empty;
            var newDigits = field.SerialRule.DigitLength;
            var newDirection = field.SerialRule.Direction;
            var newRadix = field.SerialRule.EffectiveRadix;
            var newResetAt = field.SerialRule.ResetAt;
            var newCopiesPerNumber = field.SerialRule.EffectiveCopiesPerNumber;

            var oldDirection = progress.RuleDirectionSnapshot ?? SerialDirection.Ascending;
            var oldRadix = progress.RuleRadixSnapshot ?? 10;
            var oldResetAt = progress.RuleResetAtSnapshot;
            var oldCopiesPerNumber = progress.RuleCopiesPerNumberSnapshot ?? 1;

            return progress.RequiresManualConfirmation ||
                   !string.Equals(progress.RulePrefixSnapshot ?? string.Empty, newPrefix, StringComparison.Ordinal) ||
                   !string.Equals(progress.RuleSuffixSnapshot ?? string.Empty, newSuffix, StringComparison.Ordinal) ||
                   newDigits < progress.RuleDigitLengthSnapshot ||
                   newDirection != oldDirection ||
                   newRadix != oldRadix ||
                   newResetAt != oldResetAt ||
                   newCopiesPerNumber != oldCopiesPerNumber;
        }

        public static SerialRuleConfirmation? CreateConfirmation(TemplateField? field, TemplateRuntimeState? state)
        {
            if (field == null || field.SourceType != FieldSourceType.SerialNumber || field.SerialRule == null || state == null)
            {
                return null;
            }

            if (!state.SerialProgressMap.TryGetValue(field.Id, out var progress) || progress == null)
            {
                return null;
            }

            return new SerialRuleConfirmation
            {
                RulePrefix = field.SerialRule.Prefix ?? string.Empty,
                RuleSuffix = field.SerialRule.Suffix ?? string.Empty,
                RuleDigitLength = field.SerialRule.DigitLength,
                RuleDirection = field.SerialRule.Direction,
                RuleRadix = field.SerialRule.EffectiveRadix,
                RuleResetAt = field.SerialRule.ResetAt,
                RuleCopiesPerNumber = field.SerialRule.EffectiveCopiesPerNumber,
                ProgressLastUsedNumber = progress.LastUsedNumber,
                ProgressRulePrefixSnapshot = progress.RulePrefixSnapshot ?? string.Empty,
                ProgressRuleSuffixSnapshot = progress.RuleSuffixSnapshot ?? string.Empty,
                ProgressRuleDigitLengthSnapshot = progress.RuleDigitLengthSnapshot,
                ProgressRequiresManualConfirmation = progress.RequiresManualConfirmation,
                ProgressCopiesUsed = progress.CopiesUsed,
                ProgressRuleDirectionSnapshot = progress.RuleDirectionSnapshot,
                ProgressRuleRadixSnapshot = progress.RuleRadixSnapshot,
                ProgressRuleResetAtSnapshot = progress.RuleResetAtSnapshot,
                ProgressRuleCopiesPerNumberSnapshot = progress.RuleCopiesPerNumberSnapshot
            };
        }

        public static bool MatchesConfirmation(
            TemplateField? field,
            TemplateRuntimeState? state,
            SerialRuleConfirmation? confirmation)
        {
            if (confirmation == null || field == null || field.SourceType != FieldSourceType.SerialNumber || field.SerialRule == null || state == null)
            {
                return false;
            }

            if (!state.SerialProgressMap.TryGetValue(field.Id, out var progress) || progress == null)
            {
                return false;
            }

            return string.Equals(confirmation.RulePrefix ?? string.Empty, field.SerialRule.Prefix ?? string.Empty, StringComparison.Ordinal) &&
                   string.Equals(confirmation.RuleSuffix ?? string.Empty, field.SerialRule.Suffix ?? string.Empty, StringComparison.Ordinal) &&
                   confirmation.RuleDigitLength == field.SerialRule.DigitLength &&
                   confirmation.RuleDirection == field.SerialRule.Direction &&
                   confirmation.RuleRadix == field.SerialRule.EffectiveRadix &&
                   confirmation.RuleResetAt == field.SerialRule.ResetAt &&
                   confirmation.RuleCopiesPerNumber == field.SerialRule.EffectiveCopiesPerNumber &&
                   confirmation.ProgressLastUsedNumber == progress.LastUsedNumber &&
                   string.Equals(confirmation.ProgressRulePrefixSnapshot ?? string.Empty, progress.RulePrefixSnapshot ?? string.Empty, StringComparison.Ordinal) &&
                   string.Equals(confirmation.ProgressRuleSuffixSnapshot ?? string.Empty, progress.RuleSuffixSnapshot ?? string.Empty, StringComparison.Ordinal) &&
                   confirmation.ProgressRuleDigitLengthSnapshot == progress.RuleDigitLengthSnapshot &&
                   confirmation.ProgressRequiresManualConfirmation == progress.RequiresManualConfirmation &&
                   confirmation.ProgressCopiesUsed == progress.CopiesUsed &&
                   confirmation.ProgressRuleDirectionSnapshot == progress.RuleDirectionSnapshot &&
                   confirmation.ProgressRuleRadixSnapshot == progress.RuleRadixSnapshot &&
                   confirmation.ProgressRuleResetAtSnapshot == progress.RuleResetAtSnapshot &&
                   confirmation.ProgressRuleCopiesPerNumberSnapshot == progress.RuleCopiesPerNumberSnapshot;
        }

        public static void ApplyRuleChange(TemplateField field, TemplateRuntimeState state)
        {
            if (field == null || field.SourceType != FieldSourceType.SerialNumber || field.SerialRule == null)
            {
                return;
            }

            if (!state.SerialProgressMap.TryGetValue(field.Id, out var progress))
            {
                return;
            }

            var newPrefix = field.SerialRule.Prefix ?? string.Empty;
            var newSuffix = field.SerialRule.Suffix ?? string.Empty;
            var newDigits = field.SerialRule.DigitLength;
            var newDirection = field.SerialRule.Direction;
            var newRadix = field.SerialRule.EffectiveRadix;
            var newResetAt = field.SerialRule.ResetAt;
            var newCopiesPerNumber = field.SerialRule.EffectiveCopiesPerNumber;

            var oldDirection = progress.RuleDirectionSnapshot ?? SerialDirection.Ascending;
            var oldRadix = progress.RuleRadixSnapshot ?? 10;
            var oldResetAt = progress.RuleResetAtSnapshot;
            var oldCopiesPerNumber = progress.RuleCopiesPerNumberSnapshot ?? 1;

            var prefixChanged = !string.Equals(progress.RulePrefixSnapshot ?? string.Empty, newPrefix, StringComparison.Ordinal);
            var suffixChanged = !string.Equals(progress.RuleSuffixSnapshot ?? string.Empty, newSuffix, StringComparison.Ordinal);
            var digitsDecreased = newDigits < progress.RuleDigitLengthSnapshot;
            var p2RuleChanged = newDirection != oldDirection ||
                                newRadix != oldRadix ||
                                newResetAt != oldResetAt ||
                                newCopiesPerNumber != oldCopiesPerNumber;

            if (prefixChanged || suffixChanged || digitsDecreased || p2RuleChanged)
            {
                progress.RequiresManualConfirmation = true;
            }

            progress.RulePrefixSnapshot = newPrefix;
            progress.RuleSuffixSnapshot = newSuffix;
            progress.RuleDigitLengthSnapshot = newDigits;
            progress.RuleDirectionSnapshot = newDirection != SerialDirection.Ascending ? newDirection : (SerialDirection?)null;
            progress.RuleRadixSnapshot = newRadix != 10 ? newRadix : (int?)null;
            progress.RuleResetAtSnapshot = newResetAt;
            progress.RuleCopiesPerNumberSnapshot = newCopiesPerNumber != 1 ? newCopiesPerNumber : (int?)null;
        }
    }
}
