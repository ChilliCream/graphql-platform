using System.Text;

namespace Foam;

internal static class DiagnosticTypeName
{
    private static void Append(StringBuilder name, Type type)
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

            Append(name, element);
            while (type.IsArray)
            {
                name.Append('[').Append(',', type.GetArrayRank() - 1).Append(']');
                type = type.GetElementType()!;
            }
        }
        else if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            Append(name, underlying);
            name.Append('?');
        }
        else if (type.IsGenericParameter)
        {
            name.Append(type.Name);
        }
        else if (type.IsPointer)
        {
            Append(name, type.GetElementType()!);
            name.Append('*');
        }
        else if (type.IsByRef)
        {
            name.Append("ref ");
            Append(name, type.GetElementType()!);
        }
        else
        {
            AppendNamedType(name, type, type.GetGenericArguments());
        }
    }

    private static int AppendNamedType(StringBuilder name, Type type, Type[] arguments)
    {
        var firstArgument = 0;
        if (type.DeclaringType is { } declaringType)
        {
            firstArgument = AppendNamedType(name, declaringType, arguments);
            name.Append('.');
        }
        else if (type.Namespace is { Length: > 0 } typeNamespace)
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
            Append(name, arguments[i]);
        }
        name.Append('>');
        return argumentCount;
    }

    private static ReadOnlySpan<char> ReadAuthoredName(ReadOnlySpan<char> name)
    {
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

    // The authored name alone, without namespace, arity and type arguments.
    public static string FormatName(Type type)
    {
        var name = ReadAuthoredName(type.Name);
        var arity = name.IndexOf('`');
        return (arity < 0 ? name : name[..arity]).ToString();
    }

    public static string Format(Type type)
    {
        var name = new StringBuilder();
        Append(name, type);
        return name.ToString();
    }
}
