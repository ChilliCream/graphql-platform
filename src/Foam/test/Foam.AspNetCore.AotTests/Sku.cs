namespace Foam.AspNetCore.AotTests;

internal readonly record struct Sku(string Value)
{
    public static bool TryParse(string? value, out Sku sku)
    {
        sku = new(value ?? "");
        return value?.StartsWith('S') == true;
    }
}
