using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Helpers;

internal static class CSharpIdentifier
{
    public static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    public static string GetQualifiedName(string namespaceName, string typeName)
        => namespaceName.Length == 0
            ? "global::" + Escape(typeName)
            : "global::" + namespaceName + "." + Escape(typeName);

    public static string GetParameterName(string name)
        => name.Length == 0 ? "_" : Escape(char.ToLowerInvariant(name[0]) + name.Substring(1));
}
