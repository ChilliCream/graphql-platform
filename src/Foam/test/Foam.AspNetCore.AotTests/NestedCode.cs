namespace Foam.AspNetCore.AotTests;

internal readonly record struct NestedCode<T>(string Value)
{
    public static bool TryParse(string? value, out NestedCode<T> code)
    {
        code = new("nested-" + value);
        return value is not null;
    }
}
