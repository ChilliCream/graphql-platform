using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.Text.Json;
using static System.Math;

namespace HotChocolate.Types;

/// <summary>
/// The <c>LongitudeType</c> scalar represents a valid decimal degrees longitude number.
/// <a href="https://en.wikipedia.org/wiki/Longitude">Read More</a>
/// </summary>
public class LongitudeType : ScalarType<double, StringValueNode>
{
    /// <summary>
    /// Initializes a new instance of <see cref="LongitudeType"/>
    /// </summary>
    public LongitudeType(
        string name,
        string? description = null,
        BindingBehavior bind = BindingBehavior.Explicit)
        : base(name, bind)
    {
        Description = description;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="LongitudeType"/>
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public LongitudeType()
        : this(
            WellKnownScalarTypes.Longitude,
            ScalarResources.LongitudeType_Description)
    {
    }

    /// <inheritdoc />
    protected override double OnCoerceInputLiteral(StringValueNode valueLiteral)
    {
        if (Longitude.TryDeserialize(valueLiteral.Value, out var runtimeValue))
        {
            return runtimeValue.Value;
        }

        throw ThrowHelper.LongitudeType_InvalidFormat(this);
    }

    /// <inheritdoc />
    protected override double OnCoerceInputValue(JsonElement inputValue, IFeatureProvider context)
    {
        if (Longitude.TryDeserialize(inputValue.GetString()!, out var runtimeValue))
        {
            return runtimeValue.Value;
        }

        throw ThrowHelper.LongitudeType_InvalidFormat(this);
    }

    /// <inheritdoc />
    protected override void OnCoerceOutputValue(double runtimeValue, ResultElement resultValue)
    {
        if (Longitude.TrySerialize(runtimeValue, out var serialized))
        {
            resultValue.SetStringValue(serialized);
            return;
        }

        throw ThrowHelper.LongitudeType_InvalidFormat(this);
    }

    /// <inheritdoc />
    protected override StringValueNode OnValueToLiteral(double runtimeValue)
    {
        if (Longitude.TrySerialize(runtimeValue, out var serialized))
        {
            return new StringValueNode(serialized);
        }

        throw ThrowHelper.LongitudeType_InvalidFormat(this);
    }

    private static class Longitude
    {
        private const double Min = -180.0;
        private const double Max = 180.0;
        private const int MaxPrecision = 8;

        public static bool IsValid(double value) => value is >= Min and <= Max;

        public static bool TryDeserialize(
            string serialized,
            [NotNullWhen(true)] out double? value)
        {
            var coords = LatitudeType.ValidationPattern.Matches(serialized);
            if (coords.Count > 0)
            {
                var minute =
                    double.Parse(coords[0].Groups[2].Value, CultureInfo.InvariantCulture) / 60;
                var second = double.TryParse(
                    coords[0].Groups[4].Value,
                    CultureInfo.InvariantCulture,
                    out var sec)
                    ? sec / 3600
                    : 0;
                var degree = double.Parse(coords[0].Groups[1].Value, CultureInfo.InvariantCulture);
                var result = degree + minute + second;

                // Southern and western coordinates must be negative decimals
                var deserialized = coords[0].Groups[7].Value is "S" or "s" or "W" or "w"
                    ? -result
                    : result;

                value = deserialized;
                return IsValid(deserialized);
            }

            value = null;
            return false;
        }

        public static bool TrySerialize(
            double runtimeValue,
            [NotNullWhen(true)] out string? resultValue)
        {
            if (IsValid(runtimeValue))
            {
                var absoluteValue = Abs(runtimeValue);
                var degree = Floor(absoluteValue);

                var minutesWhole = (absoluteValue - degree) * 60;
                var minutes = Floor(minutesWhole);

                var seconds = Round(
                    (minutesWhole - minutes) * 60,
                    MaxPrecision,
                    MidpointRounding.AwayFromZero);

                // Rounding can produce 60 seconds
                if (seconds >= 60)
                {
                    seconds = 0;
                    minutes++;
                }

                if (minutes >= 60)
                {
                    minutes = 0;
                    degree++;
                }

                var hemisphere = runtimeValue < 0 ? 'W' : 'E';

                resultValue = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{degree}° {minutes}' {seconds:0.########}\" {hemisphere}");

                return true;
            }

            resultValue = null;
            return false;
        }
    }
}
