using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit.v3;

namespace Foam.Analyzers.Tests;

public sealed class SnapshotOwnershipTests
{
    [Fact]
    public void Snapshots_Should_HaveAnOwningTest_When_TheyAreStoredInTheProject()
    {
        // arrange
        var projectDirectory = GetProjectDirectory();
        var snapshotDirectory = Path.Combine(projectDirectory, "__snapshots__");
        var methods = typeof(SnapshotOwnershipTests)
            .Assembly.GetTypes()
            .SelectMany(type =>
                type.GetMethods(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            )
            .Where(method => method.IsDefined(typeof(FactAttribute), inherit: true))
            .ToLookup(method => $"{method.ReflectedType!.Name}.{method.Name}", StringComparer.Ordinal);
        var declarations = Directory
            .EnumerateFiles(projectDirectory, "*.cs")
            .SelectMany(file =>
                CSharpSyntaxTree
                    .ParseText(File.ReadAllText(file))
                    .GetRoot()
                    .DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
            )
            .Where(method => method.Parent is TypeDeclarationSyntax)
            .ToLookup(
                method =>
                    $"{((TypeDeclarationSyntax)method.Parent!).Identifier.ValueText}.{method.Identifier.ValueText}",
                StringComparer.Ordinal);

        var owners = methods.ToDictionary(
            group => group.Key,
            group =>
                group.Count() == 1 && declarations[group.Key].Count() == 1
                    ? GetSnapshotNames(group.Key, group.Single(), declarations[group.Key].Single())
                    : [],
            StringComparer.Ordinal);

        // act
        var files = Directory.Exists(snapshotDirectory)
            ? Directory.EnumerateFiles(snapshotDirectory, "*", SearchOption.AllDirectories)
            : [];
        var orphans = files
            .Select(file => Path.GetRelativePath(snapshotDirectory, file))
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Contains("__mismatch__", StringComparer.Ordinal))
            .Where(file => !owners.Any(owner => owner.Value?.Contains(file) ?? MatchesOwner(file, owner.Key)))
            .Order(StringComparer.Ordinal)
            .ToArray();

        // assert
        Assert.True(
            orphans.Length == 0,
            $"Snapshots without an owning test:{Environment.NewLine}" + string.Join(Environment.NewLine, orphans));
    }

    // Another project links this file, so the folder comes from the name of the assembly that runs the test.
    private static string GetProjectDirectory([CallerFilePath] string file = "")
        => Path.Combine(
            Path.GetDirectoryName(Path.GetDirectoryName(file))!,
            typeof(SnapshotOwnershipTests).Assembly.GetName().Name!);

    private static bool MatchesOwner(string file, string owner)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        return stem == owner || stem.StartsWith(owner + "_", StringComparison.Ordinal);
    }

    private static HashSet<string>? GetSnapshotNames(
        string owner,
        MethodInfo method,
        MethodDeclarationSyntax declaration)
    {
        // Foam writes Markdown using GetSnapshot or new Snapshot(). Only resolve postfixes
        // when the test supplies a literal or passes an InlineData string straight through.
        var nodes = declaration.DescendantNodes().ToArray();
        var calls = nodes
            .OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetSnapshot" })
            .Select(call => (Arguments: call.ArgumentList.Arguments, Parameter: "caseName"))
            .Concat(
                nodes
                    .OfType<ObjectCreationExpressionSyntax>()
                    .Where(creation => creation.Type is IdentifierNameSyntax { Identifier.ValueText: "Snapshot" })
                    .Select(creation => (Arguments: creation.ArgumentList?.Arguments ?? default, Parameter: "postFix")))
            .ToArray();

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (arguments, parameter) in calls)
        {
            var postfix =
                arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter)
                ?? arguments.FirstOrDefault(argument => argument.NameColon is null);
            if (postfix is null || postfix.Expression.IsKind(SyntaxKind.NullLiteralExpression))
            {
                names.Add(owner + ".md");
            }
            else if (postfix.Expression is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.StringLiteralExpression))
            {
                names.Add(WithPostfix(owner, literal.Token.ValueText));
            }
            else if (postfix.Expression is IdentifierNameSyntax identifier
                && method.GetCustomAttributes<DataAttribute>().ToArray() is { Length: > 0 } rows
                && Array.FindIndex(method.GetParameters(), p => p.Name == identifier.Identifier.ValueText)
                    is >= 0
                        and var index
                && rows.All(row =>
                    row is InlineDataAttribute data && data.Data.Length > index && (data.Data[index] is null or string)
                ))
            {
                foreach (var row in rows.Cast<InlineDataAttribute>())
                {
                    names.Add(WithPostfix(owner, (string?)row.Data[index]));
                }
            }
            else
            {
                return null;
            }
        }

        return names;
    }

    private static string WithPostfix(string owner, string? postfix)
        => string.IsNullOrEmpty(postfix) ? owner + ".md" : $"{owner}_{postfix}.md";
}
