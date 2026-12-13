using System;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Closed Data Honesty provenance status for pair-trading metrics and fields.
/// </summary>
public enum HonestValueStatus
{
    Calculated = 0,
    Parameterized = 1,
    Unacquired = 2,
    Unassessed = 3,
    ExcludedPretax = 4,
    NotApplicable = 5,
}

/// <summary>
/// Immutable Data Honesty wrapper enforcing that present statuses carry finite non-null values
/// and missing statuses carry null values on nullable type arguments with optional reason diagnostics.
/// </summary>
/// <typeparam name="T">Wrapped value type (must be nullable when constructing missing statuses).</typeparam>
public sealed record HonestValue<T>
{
    private HonestValue(T? value, HonestValueStatus status, string? reason)
    {
        Value = value;
        Status = status;
        Reason = reason;
    }

    public T? Value { get; }

    public HonestValueStatus Status { get; }

    public string? Reason { get; }

    public bool HasValue => Status is HonestValueStatus.Calculated or HonestValueStatus.Parameterized;

    public static bool IsMissingStatus(HonestValueStatus status) =>
        status is HonestValueStatus.Unacquired
            or HonestValueStatus.Unassessed
            or HonestValueStatus.ExcludedPretax
            or HonestValueStatus.NotApplicable;

    public static HonestValue<T> Calculated(T value, string? reason = null)
    {
        T normalized = ValidateAndNormalizePresentValue(value, nameof(value));
        return new HonestValue<T>(normalized, HonestValueStatus.Calculated, reason);
    }

    public static HonestValue<T> Parameterized(T value, string? reason = null)
    {
        T normalized = ValidateAndNormalizePresentValue(value, nameof(value));
        return new HonestValue<T>(normalized, HonestValueStatus.Parameterized, reason);
    }

    public static HonestValue<T> Unacquired(string? reason = null) =>
        CreateMissing(HonestValueStatus.Unacquired, reason);

    public static HonestValue<T> Unassessed(string? reason = null) =>
        CreateMissing(HonestValueStatus.Unassessed, reason);

    public static HonestValue<T> ExcludedPretax(string? reason = null) =>
        CreateMissing(HonestValueStatus.ExcludedPretax, reason);

    public static HonestValue<T> NotApplicable(string? reason = null) =>
        CreateMissing(HonestValueStatus.NotApplicable, reason);

    private static HonestValue<T> CreateMissing(HonestValueStatus status, string? reason)
    {
        if (default(T) is not null)
        {
            throw new InvalidOperationException(
                $"Missing HonestValue status '{status}' requires a nullable type argument instead of non-nullable value type '{typeof(T).Name}'.");
        }

        return new HonestValue<T>(default, status, reason);
    }

    private static T ValidateAndNormalizePresentValue(T value, string paramName)
    {
        if (value is null)
        {
            throw new ArgumentNullException(
                paramName,
                "A present HonestValue must carry a non-null value.");
        }

        if (value is double d)
        {
            if (!double.IsFinite(d))
            {
                throw new ArgumentOutOfRangeException(
                    paramName,
                    value,
                    "A present HonestValue<double> must be finite.");
            }

            if (d == 0.0)
            {
                return (T)(object)0.0;
            }
        }

        if (value is float f && !float.IsFinite(f))
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                "A present HonestValue<float> must be finite.");
        }

        return value;
    }
}
