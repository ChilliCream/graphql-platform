using System.Text;

namespace Foam;

internal static class DiagnosticTypeName
{
    private const string PrivateCompositionPrefix = "__FoamStep_";

    private static void Append(StringBuilder name, Type type, Func<Type, bool> qualify)
    {
        if (GetKeyword(type) is { } keyword)
        {
            name.Append(keyword);
        }
        else if (type.IsArray)
        {
            var element = type.GetElementType()!;
            while (element.IsArray)
            {
                element = element.GetElementType()!;
            }

            Append(name, element, qualify);
            while (type.IsArray)
            {
                name.Append('[').Append(',', type.GetArrayRank() - 1).Append(']');
                type = type.GetElementType()!;
            }
        }
        else if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            Append(name, underlying, qualify);
            name.Append('?');
        }
        else if (type.IsGenericParameter)
        {
            name.Append(type.Name);
        }
        else if (type.IsPointer)
        {
            Append(name, type.GetElementType()!, qualify);
            name.Append('*');
        }
        else if (type.IsByRef)
        {
            name.Append("ref ");
            Append(name, type.GetElementType()!, qualify);
        }
        else
        {
            AppendNamedType(name, type, type.GetGenericArguments(), qualify, qualifyContainingType: false);
        }
    }

    private static int AppendNamedType(
        StringBuilder name,
        Type type,
        Type[] arguments,
        Func<Type, bool> qualify,
        bool qualifyContainingType)
    {
        var qualified = qualify(type) || qualifyContainingType;
        var firstArgument = 0;
        if (type.DeclaringType is { } declaringType)
        {
            firstArgument = AppendNamedType(name, declaringType, arguments, qualify, qualified);
            name.Append('.');
        }
        else if (qualified && type.Namespace is { Length: > 0 } typeNamespace)
        {
            name.Append(typeNamespace).Append('.');
        }

        var authoredName = ReadAuthoredName(type.Name);
        var arityMarker = authoredName.IndexOf('`');
        if (arityMarker < 0)
        {
            name.Append(authoredName);
            return firstArgument;
        }

        var argumentCount = type.GetGenericArguments().Length;
        name.Append(authoredName[..arityMarker]).Append('<');
        for (var i = firstArgument; i < argumentCount; i++)
        {
            if (i != firstArgument)
            {
                name.Append(", ");
            }
            Append(name, arguments[i], qualify);
        }
        name.Append('>');
        return argumentCount;
    }

    private static ReadOnlySpan<char> ReadAuthoredName(ReadOnlySpan<char> name)
    {
        if (name.StartsWith(PrivateCompositionPrefix, StringComparison.Ordinal))
        {
            return name[PrivateCompositionPrefix.Length..];
        }

        // Roslyn prefixes file-local metadata names with <file>F and a SHA-256 hash.
        if (!name.IsEmpty
            && name[0] == '<'
            && name.IndexOf(">F", StringComparison.Ordinal) is > 0 and var marker
            && name.Length > marker + 68
            && name.Slice(marker + 66, 2).SequenceEqual("__"))
        {
            foreach (var digit in name.Slice(marker + 2, 64))
            {
                if (!char.IsAsciiHexDigit(digit))
                {
                    return name;
                }
            }
            return name[(marker + 68)..];
        }
        return name;
    }

    private static string? GetKeyword(Type type)
        => type == typeof(bool) ? "bool"
        : type == typeof(byte) ? "byte"
        : type == typeof(sbyte) ? "sbyte"
        : type == typeof(short) ? "short"
        : type == typeof(ushort) ? "ushort"
        : type == typeof(int) ? "int"
        : type == typeof(uint) ? "uint"
        : type == typeof(long) ? "long"
        : type == typeof(ulong) ? "ulong"
        : type == typeof(nint) ? "nint"
        : type == typeof(nuint) ? "nuint"
        : type == typeof(float) ? "float"
        : type == typeof(double) ? "double"
        : type == typeof(decimal) ? "decimal"
        : type == typeof(char) ? "char"
        : type == typeof(string) ? "string"
        : type == typeof(object) ? "object"
        : type == typeof(void) ? "void" : null;

    public static bool IsPrivateComposition(Type type)
        => type.IsNestedPrivate
        && type.Name.StartsWith(PrivateCompositionPrefix, StringComparison.Ordinal)
        && typeof(IUnobservedStep).IsAssignableFrom(type);

    public static string FormatName(Type type)
    {
        var name = ReadAuthoredName(type.Name);
        var arity = name.IndexOf('`');
        if (arity >= 0)
        {
            name = name[..arity];
        }

        return type.DeclaringType is { } declaringType
            ? string.Concat(FormatName(declaringType), ".", name)
            : name.ToString();
    }

    public static string Format(Type type) => Format(type, static _ => true);

    public static string Format(Type type, Func<Type, bool> qualify)
    {
        var name = new StringBuilder();
        Append(name, type, qualify);
        return name.ToString();
    }

    public static string Shorten(string typeName, Func<string, string, bool> qualify)
    {
        // Some contracts carry C# names as strings, including qualified names within type arguments.
        var name = new StringBuilder(typeName.Length);
        var index = 0;
        var qualifiedStart = 0;
        while (index < typeName.Length)
        {
            var start = index;
            while (index < typeName.Length && (char.IsLetterOrDigit(typeName[index]) || typeName[index] is '_' or '@'))
            {
                index++;
            }

            if (index == start)
            {
                name.Append(typeName[index++]);
            }
            else if (index < typeName.Length && typeName[index] == '.')
            {
                index++;
                continue;
            }
            else if (typeName.AsSpan(index).StartsWith("::", StringComparison.Ordinal))
            {
                index += 2;
            }
            else if (GetMetadataKeyword(typeName.AsSpan(qualifiedStart, index - qualifiedStart)) is { } keyword)
            {
                name.Append(keyword);
            }
            else
            {
                var shortName = typeName[start..index];
                var fullName = typeName[qualifiedStart..index];
                name.Append(qualify(shortName, fullName) ? fullName : shortName);
            }

            qualifiedStart = index;
        }

        return name.ToString();
    }

    private static string? GetMetadataKeyword(ReadOnlySpan<char> qualifiedName)
        => qualifiedName switch
        {
            "System.Boolean" => "bool",
            "System.Byte" => "byte",
            "System.SByte" => "sbyte",
            "System.Int16" => "short",
            "System.UInt16" => "ushort",
            "System.Int32" => "int",
            "System.UInt32" => "uint",
            "System.Int64" => "long",
            "System.UInt64" => "ulong",
            "System.IntPtr" => "nint",
            "System.UIntPtr" => "nuint",
            "System.Single" => "float",
            "System.Double" => "double",
            "System.Decimal" => "decimal",
            "System.Char" => "char",
            "System.String" => "string",
            "System.Object" => "object",
            "System.Void" => "void",
            _ => null
        };
}
