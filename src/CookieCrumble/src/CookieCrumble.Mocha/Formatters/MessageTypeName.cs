namespace CookieCrumble.Mocha.Formatters;

internal static class MessageTypeName
{
    public static string Format(Type type)
    {
        var name = type.Name;
        for (var outer = type.DeclaringType; outer is not null; outer = outer.DeclaringType)
        {
            name = $"{outer.Name}.{name}";
        }

        return name;
    }
}
