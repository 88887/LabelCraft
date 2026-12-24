using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LabelCraft.Core.Models
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LayerPrintMode
    {
        Always = 0,
        Never = 1,
        Conditional = 2
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LayerConditionLogicalOperator
    {
        And = 0,
        Or = 1
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LayerConditionOperator
    {
        Equals = 0,
        NotEquals = 1,
        Contains = 2,
        NotContains = 3,
        IsEmpty = 4,
        IsNotEmpty = 5,
        GreaterThan = 6,
        GreaterThanOrEqual = 7,
        LessThan = 8,
        LessThanOrEqual = 9
    }

    public sealed class LayerConditionRule
    {
        public string SourceName { get; set; } = string.Empty;
        public LayerConditionOperator Operator { get; set; } = LayerConditionOperator.Equals;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CompareValue { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IgnoreCase { get; set; }

        public LayerConditionRule Clone() => new LayerConditionRule
        {
            SourceName = SourceName ?? string.Empty,
            Operator = Operator,
            CompareValue = CompareValue,
            IgnoreCase = IgnoreCase
        };
    }

    public sealed class LayerConditionGroup
    {
        public LayerConditionLogicalOperator LogicalOperator { get; set; } = LayerConditionLogicalOperator.And;
        public List<LayerConditionRule> Rules { get; set; } = new List<LayerConditionRule>();

        public LayerConditionGroup Clone()
        {
            var copy = new LayerConditionGroup
            {
                LogicalOperator = LogicalOperator,
                Rules = new List<LayerConditionRule>()
            };
            if (Rules != null)
            {
                foreach (var rule in Rules)
                {
                    if (rule != null)
                    {
                        copy.Rules.Add(rule.Clone());
                    }
                }
            }
            return copy;
        }
    }

    /// <summary>
    /// REQ-DES-12 / ADR-0009: Label layer model.
    /// Index 0 in LabelTemplate.Layers is the bottommost layer; higher indices are closer to the top.
    /// </summary>
    public sealed class LabelLayer
    {
        public const string DefaultLayerId = "layer-default";
        public const string DefaultLayerName = "层 1";
        public const double DefaultDesignOpacity = 1.0;
        public const double MinDesignOpacity = 0.1;
        public const double MaxDesignOpacity = 1.0;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = DefaultLayerName;
        public bool IsVisible { get; set; } = true;
        public bool IsLocked { get; set; }
        public LayerPrintMode PrintMode { get; set; } = LayerPrintMode.Always;
        public double DesignOpacity { get; set; } = DefaultDesignOpacity;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Notes { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public LayerConditionGroup? PrintWhen { get; set; }

        [JsonIgnore]
        public bool HasNonDefaultProperties =>
            !string.Equals(Name, DefaultLayerName, StringComparison.Ordinal) ||
            !IsVisible ||
            IsLocked ||
            PrintMode != LayerPrintMode.Always ||
            double.IsNaN(DesignOpacity) ||
            double.IsInfinity(DesignOpacity) ||
            Math.Abs(DesignOpacity - DefaultDesignOpacity) > 1e-6 ||
            !string.IsNullOrEmpty(Notes) ||
            PrintWhen != null;

        public static LabelLayer CreateImplicitDefault() => new LabelLayer
        {
            Id = DefaultLayerId,
            Name = DefaultLayerName,
            IsVisible = true,
            IsLocked = false,
            PrintMode = LayerPrintMode.Always,
            DesignOpacity = DefaultDesignOpacity
        };

        public LabelLayer Clone() => new LabelLayer
        {
            Id = Id ?? string.Empty,
            Name = Name ?? string.Empty,
            IsVisible = IsVisible,
            IsLocked = IsLocked,
            PrintMode = PrintMode,
            DesignOpacity = DesignOpacity,
            Notes = Notes,
            PrintWhen = PrintWhen?.Clone()
        };
    }
}
