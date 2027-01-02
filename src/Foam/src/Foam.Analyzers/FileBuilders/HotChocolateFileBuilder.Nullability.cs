using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.FileBuilders;

internal sealed partial class HotChocolateFileBuilder
{
    // Gives one flag for the type and one for each of its parts, from the outside to the inside.
    private static string GetNullability(string value)
    {
        var flags = new List<string>();
        ReadNullability(SyntaxFactory.ParseTypeName(value), flags);
        return string.Join(", ", flags);
    }

    private static void ReadNullability(TypeSyntax type, List<string> flags)
    {
        flags.Add(type is NullableTypeSyntax ? "true" : "false");
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }
        switch (type)
        {
            case ArrayTypeSyntax array:
                // 'T[][]' is one array syntax with two ranks.
                for (var i = 1; i < array.RankSpecifiers.Count; i++)
                {
                    flags.Add("false");
                }
                ReadNullability(array.ElementType, flags);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements)
                {
                    ReadNullability(element.Type, flags);
                }
                break;
            default:
                foreach (var argument in type
                    .DescendantNodesAndSelf(static node => node is NameSyntax)
                    .OfType<TypeArgumentListSyntax>()
                    .SelectMany(static list => list.Arguments))
                {
                    ReadNullability(argument, flags);
                }
                break;
        }
    }

    private void WriteGetTypeReference()
    {
        Writer.Line("// Hot Chocolate applies the flags to the type and to its type arguments. It does not apply them");
        Writer.Line("// to the items of a dictionary, and finds no items in a nullable struct. For these the lists are");
        Writer.Line("// written out, as Hot Chocolate's generator does it.");
        Writer.Line("private static global::HotChocolate.Types.Descriptors.TypeReference GetTypeReference(");
        Writer.IncreaseIndent();
        Writer.Line("global::HotChocolate.Types.Descriptors.ITypeInspector inspector,");
        Writer.Line("global::System.Type type,");
        Writer.Line("bool?[] nullable)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var output = global::HotChocolate.Types.TypeContext.Output;");
        Writer.Line("var lists = new global::System.Collections.Generic.Stack<bool>();");
        Writer.Line("var hasOtherItems = false;");
        Writer.Line("var item = type;");
        Writer.Line("var flags = nullable;");
        Writer.Line("while (inspector.GetType(global::System.Nullable.GetUnderlyingType(item) ?? item)");
        Writer.IncreaseIndent();
        Writer.Line("is { ElementType: { } element } list)");
        Writer.DecreaseIndent();
        Writer.OpenBlock();
        Writer.Line("var isDictionary = list.TypeArguments.Count == 2");
        Writer.IncreaseIndent();
        Writer.Line("&& element.Definition == typeof(global::System.Collections.Generic.KeyValuePair<,>);");
        Writer.DecreaseIndent();
        Writer.Line("hasOtherItems |= isDictionary || list.Type != item;");
        Writer.Line("lists.Push(inspector.GetType(item, flags).IsNullable);");
        Writer.Line("var itemFlags = global::System.Linq.Enumerable.Skip(flags, 1);");
        Writer.Line("flags = isDictionary ? [false, .. itemFlags] : [.. itemFlags];");
        Writer.Line("item = element.Source;");
        Writer.Close();
        Writer.Open("if (!hasOtherItems)");
        Writer.Line("return global::HotChocolate.Types.Descriptors.TypeReference.Create(");
        Writer.IncreaseIndent();
        Writer.Line("inspector.GetType(type, nullable),");
        Writer.Line("output);");
        Writer.DecreaseIndent();
        Writer.Close();
        Writer.Line();
        Writer.Line("var itemType = inspector.GetType(item, flags);");
        Writer.Line("// Hot Chocolate keeps one type for each name.");
        Writer.Line("var name = $\"{item.AssemblyQualifiedName}:{string.Join(\",\", flags)}\";");
        Writer.Line("var node = AddNullability(");
        Writer.IncreaseIndent();
        Writer.Line("new global::HotChocolate.Language.NamedTypeNode(name),");
        Writer.Line("itemType.IsNullable);");
        Writer.DecreaseIndent();
        Writer.Open("foreach (var isNullable in lists)");
        Writer.Line("node = AddNullability(new global::HotChocolate.Language.ListTypeNode(node), isNullable);");
        Writer.Close();
        Writer.Line("return global::HotChocolate.Types.Descriptors.TypeReference.Create(");
        Writer.IncreaseIndent();
        Writer.Line("global::HotChocolate.Types.Descriptors.TypeReference.Create(itemType, output),");
        Writer.Line("node);");
        Writer.DecreaseIndent();
        Writer.Close();
        Writer.Line();

        Writer.Line("private static global::HotChocolate.Language.ITypeNode AddNullability(");
        Writer.IncreaseIndent();
        Writer.Line("global::HotChocolate.Language.INullableTypeNode type,");
        Writer.Line("bool isNullable)");
        Writer.Line("=> isNullable ? type : new global::HotChocolate.Language.NonNullTypeNode(type);");
        Writer.DecreaseIndent();
    }
}
