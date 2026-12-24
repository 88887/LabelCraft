using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public sealed class SerialPreviewController
    {
        private readonly LabelTemplate _template;
        private readonly IReadOnlyList<ExpandedLabelData> _labels;
        private readonly BatchDataExpander _expander = new BatchDataExpander();
        private readonly string? _primarySerialFieldId;

        public SerialPreviewController(LabelTemplate template, IReadOnlyList<ExpandedLabelData>? labels)
        {
            _template = template ?? throw new ArgumentNullException(nameof(template));
            _labels = labels ?? Array.Empty<ExpandedLabelData>();
            _primarySerialFieldId = _template.Fields
                .FirstOrDefault(f => f.SourceType == FieldSourceType.SerialNumber)?.Id;
            CurrentIndex = _labels.Count > 0 ? 0 : -1;
        }

        public int TotalCount => _labels.Count;
        public int CurrentIndex { get; private set; }
        public int CurrentOneBasedPage => CurrentIndex >= 0 ? CurrentIndex + 1 : 0;
        public ExpandedLabelData? CurrentLabel => CurrentIndex >= 0 && CurrentIndex < _labels.Count ? _labels[CurrentIndex] : null;

        public bool HasLabels => _labels.Count > 0;
        public bool CanNavigateFirst => HasLabels && CurrentIndex > 0;
        public bool CanNavigatePrevious => HasLabels && CurrentIndex > 0;
        public bool CanNavigateNext => HasLabels && CurrentIndex < _labels.Count - 1;
        public bool CanNavigateLast => HasLabels && CurrentIndex < _labels.Count - 1;

        public string CurrentSerialDisplay
        {
            get
            {
                if (CurrentLabel == null || string.IsNullOrEmpty(_primarySerialFieldId))
                {
                    return string.Empty;
                }

                return CurrentLabel.FieldValues.TryGetValue(_primarySerialFieldId, out var val) ? val ?? string.Empty : string.Empty;
            }
        }

        public string SerialRangeDisplay
        {
            get
            {
                if (!HasLabels || string.IsNullOrEmpty(_primarySerialFieldId))
                {
                    return string.Empty;
                }

                _labels[0].FieldValues.TryGetValue(_primarySerialFieldId, out var firstVal);
                _labels[_labels.Count - 1].FieldValues.TryGetValue(_primarySerialFieldId, out var lastVal);
                if (string.IsNullOrEmpty(firstVal) && string.IsNullOrEmpty(lastVal))
                {
                    return string.Empty;
                }

                return string.Equals(firstVal, lastVal, StringComparison.Ordinal)
                    ? firstVal ?? string.Empty
                    : $"{firstVal} ~ {lastVal}";
            }
        }

        public bool NavigateFirst()
        {
            if (!CanNavigateFirst) return false;
            CurrentIndex = 0;
            return true;
        }

        public bool NavigatePrevious()
        {
            if (!CanNavigatePrevious) return false;
            CurrentIndex--;
            return true;
        }

        public bool NavigateNext()
        {
            if (!CanNavigateNext) return false;
            CurrentIndex++;
            return true;
        }

        public bool NavigateLast()
        {
            if (!CanNavigateLast) return false;
            CurrentIndex = _labels.Count - 1;
            return true;
        }

        public bool TryNavigateToPage(int oneBasedPage, out string? errorMessage)
        {
            if (!HasLabels)
            {
                errorMessage = "当前预览范围为空，无可访问的标签。";
                return false;
            }

            if (oneBasedPage < 1 || oneBasedPage > _labels.Count)
            {
                errorMessage = $"页码 {oneBasedPage} 超出当前预览范围（有效页码：1 ~ {_labels.Count}）。";
                return false;
            }

            CurrentIndex = oneBasedPage - 1;
            errorMessage = null;
            return true;
        }

        public bool TryNavigateByInput(string? input, out string? errorMessage)
        {
            if (!HasLabels)
            {
                errorMessage = "当前预览范围为空，无可访问的标签。";
                return false;
            }

            var trimmed = input?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                errorMessage = $"请输入 1 ~ {_labels.Count} 范围内的整数页码。";
                return false;
            }

            if (trimmed.Length > 1 && trimmed[0] == '0' && trimmed.All(char.IsDigit))
            {
                errorMessage = $"输入「{trimmed}」不是有效页码，请输入 1 ~ {_labels.Count} 范围内的整数页码（不支持带前导零或按流水号跳转）。";
                return false;
            }

            if (trimmed[0] == '+')
            {
                errorMessage = $"输入「{trimmed}」不是有效页码，请输入 1 ~ {_labels.Count} 范围内的整数页码。";
                return false;
            }

            if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var page))
            {
                return TryNavigateToPage(page, out errorMessage);
            }

            errorMessage = $"输入「{trimmed}」不是有效页码，请输入 1 ~ {_labels.Count} 范围内的整数页码。";
            return false;
        }

        public IReadOnlyList<string> GetCurrentFieldLines()
        {
            var current = CurrentLabel;
            if (current == null)
            {
                return Array.Empty<string>();
            }

            var lines = new List<string>(_template.Fields.Count);
            foreach (var f in _template.Fields)
            {
                current.FieldValues.TryGetValue(f.Id, out var val);
                lines.Add($"{f.DisplayName} ({f.SourceType}): {val}");
            }

            return lines;
        }

        public IReadOnlyList<string> GetCurrentBarcodeLines()
        {
            var current = CurrentLabel;
            if (current == null)
            {
                return Array.Empty<string>();
            }

            var lines = new List<string>();
            var barcodeIndex = 0;
            foreach (var element in _template.Elements)
            {
                if (element is BarcodeElement bc)
                {
                    barcodeIndex++;
                    var content = _expander.ResolveElementContent(_template, bc, current);
                    lines.Add($"条码 {barcodeIndex} ({bc.Symbology}): {content}");
                }
            }

            return lines;
        }
    }
}
