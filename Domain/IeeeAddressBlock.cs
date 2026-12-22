namespace MacAllocator.Domain;

public sealed class IeeeAddressBlock
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public long StartValue { get; set; }
    public long EndValue { get; set; }
    public int PrefixLength { get; set; }
    public string RegistrationNumber { get; set; } = "";
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public static bool TryGetRange(MacAddress prefix, int prefixLength, out long endValue, out string error)
    {
        endValue = 0;
        error = "";
        if (prefixLength is not (24 or 28 or 36))
        {
            error = "PrefixLength must be 24 (MA-L), 28 (MA-M), or 36 (MA-S).";
            return false;
        }

        if (!prefix.IsUniversallyAdministeredUnicast)
        {
            error = "The prefix must be a universally administered unicast MAC address.";
            return false;
        }

        var hostMask = (1L << (48 - prefixLength)) - 1;
        if ((prefix.Value & hostMask) != 0)
        {
            error = "The prefix must be aligned: all bits after PrefixLength must be zero.";
            return false;
        }

        endValue = prefix.Value + hostMask;
        return true;
    }
}
