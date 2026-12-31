namespace Mocha.Testing;

internal static class MessageTypeName
{
    public static string Format(Type type)
    {
        var name = NameOf(type);
        for (var outer = type.DeclaringType; outer is not null; outer = outer.DeclaringType)
        {
            name = $"{NameOf(outer)}.{name}";
        }

        return type.IsGenericType
            ? $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Format))}>"
            : name;
    }

    // The name of a generic type ends in a backtick and the number of its type parameters.
    private static string NameOf(Type type) => type.Name.Split('`')[0];
}
