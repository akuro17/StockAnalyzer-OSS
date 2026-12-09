using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Settings
{
    public class FilterSettings
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "New Filter";
        public Guid ParentId { get; set; }
        public List<FilterRule> Rules { get; set; } = new();
        public List<FilterSettings> Children { get; set; } = new();
    }

    public class FilterRule
    {
        public string Field { get; set; } = "Tag"; // Default field is "Tag"
        public string Operator { get; set; } = "Contains"; // "Equals", "NotEquals", "Contains", "NotContains"
        public string Value { get; set; } = string.Empty;
        public bool IsCompareToField { get; set; } = false;
        public string CompareMode { get; set; } = "Numeric"; // "Numeric", "String", "Indicator"

        /// <summary>
        /// Upper bound of a range operator (Between/NotBetween), whose lower bound is <see cref="Value"/>; null for every other operator.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SecondaryValue { get; set; }

        /// <summary>A copy carrying every property. Copy rules through this so that no property is left behind.</summary>
        public FilterRule Clone() => (FilterRule)MemberwiseClone();
    }
}
