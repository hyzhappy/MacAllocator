using System.Globalization;

namespace MacAllocator.Domain;

public readonly record struct MacAddress
{
    public const long MaxValue = 0xFFFFFFFFFFFF;
    public long Value { get; }
    public bool IsUniversallyAdministeredUnicast => ((Value >> 40) & 3) == 0;

    public MacAddress(long value)
    {
        if (value < 0 || value > MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "MAC must fit in 48 bits.");
        }

        Value = value;
    }

    public static bool TryParse(string? text, out MacAddress address)
    {
        address = default;
        if (text is null)
        {
            return false;
        }

        string digits;
        if (text.Length == 12)
        {
            digits = text;
        }
        else if (text.Length == 17 && (text[2] == ':' || text[2] == '-'))
        {
            var separator = text[2];
            for (var index = 2; index < 17; index += 3)
            {
                if (text[index] != separator)
                {
                    return false;
                }
            }

            digits = text.Replace(separator.ToString(), "", StringComparison.Ordinal);
        }
        else
        {
            return false;
        }

        if (digits.Length != 12 || digits.Any(character => !Uri.IsHexDigit(character)) ||
            !long.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        address = new MacAddress(value);
        return true;
    }

    public override string ToString()
    {
        var hex = Value.ToString("X12", CultureInfo.InvariantCulture);
        return string.Join(":", Enumerable.Range(0, 6).Select(index => hex.Substring(index * 2, 2)));
    }
}
