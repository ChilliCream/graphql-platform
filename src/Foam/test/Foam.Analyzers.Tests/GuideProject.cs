using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The application of a guide page: the types of <see cref="GuideModel"/> and the ones that the page declares.
/// </summary>
internal sealed partial class GuideProject
{
    private const string AssemblyFile = "Assembly.cs";

    private static readonly CSharpParseOptions s_options = new(LanguageVersion.CSharp15);
    private static readonly MetadataReference[] s_references = CreateReferences();

    // The inputs and services that the examples use without declaring them.
    private static readonly (string Type, string Name)[] s_inputs =
    [
        ("int", "Id"),
        ("string", "Name"),
        ("string", "Owner"),
        ("string", "Contact"),
        ("string", "Slug"),
        ("string", "Path"),
        ("bool", "Notify"),
        ("bool", "IsExternal"),
        ("Change", "Change"),
        ("ImmutableArray<int>", "Ids"),
        ("ImmutableArray<Line>", "Lines")
    ];

    private static readonly (string Type, string Name)[] s_services =
    [
        ("ProjectStore", "store"),
        ("IHostApplicationBuilder", "builder"),
        ("WebApplication", "app"),
        ("IStepExecutor", "executor"),
        ("ILogger<FetchListener>", "logger"),
        ("ISender", "sender"),
        ("Project", "project"),
        ("int", "id"),
        ("string", "name"),
        ("string", "owner"),
        ("CancellationToken", "ct")
    ];

    private readonly Dictionary<string, string> _files = [];
    private readonly bool _withAspNetCore;
    private readonly string _namespace;

    public GuideProject(
        string @namespace = "ProjectTracker",
        string imports = "",
        bool withAspNetCore = false,
        params string[] models)
    {
        _namespace = @namespace;
        _files["Usings.cs"] = $"{GuideModel.Usings}\n{imports}";
        _withAspNetCore = withAspNetCore;
        if (withAspNetCore)
        {
            _files["WebUsings.cs"] = """
                global using Microsoft.AspNetCore.Builder;
                global using Microsoft.AspNetCore.Http;
                """;
        }

        foreach (var model in models)
        {
            AddTypes(model);
        }
    }

    /// <summary>
    /// Adds the declarations of a page in the order in which a reader sees them. A later one replaces an earlier one.
    /// </summary>
    public GuideProject AddDeclarations(IEnumerable<GuideExample> examples, string syntax)
    {
        foreach (var example in examples)
        {
            if ((example.Syntax.Length == 0 || example.Syntax == syntax) && !example.IsDont && example.Ids.Length == 0)
            {
                TryAddDeclarations(example.Code);
            }
        }

        return this;
    }

    /// <summary>
    /// Adds the block if it only declares types, and returns whether it does.
    /// </summary>
    public bool TryAddDeclarations(string code)
    {
        var unit = SyntaxFactory.ParseCompilationUnit(code, options: s_options);
        if (unit.ContainsDiagnostics || unit.Members.Any(member => member is not BaseTypeDeclarationSyntax))
        {
            return false;
        }

        if (unit.AttributeLists.Count > 0)
        {
            _files[AssemblyFile] = code;
        }

        AddTypes(code);
        return true;
    }

    /// <summary>
    /// Adds a composition with the expression of a block.
    /// </summary>
    public GuideProject AddComposition(string declaration, string type, string expression)
    {
        AddTypes(
            $$"""
            [Step]
            public sealed partial record {{declaration}}
            {
                private IStep<{{type}}> Execute() =>
            {{expression}};
            }
            """);
        return this;
    }

    /// <summary>
    /// Adds the block in the form in which an application would hold it: a declaration, a member, statements, a
    /// program or the expression of a composition.
    /// </summary>
    public GuideProject AddExample(string code)
    {
        if (TryAddDeclarations(code))
        {
            return this;
        }

        if (SyntaxFactory.ParseMemberDeclaration(code, options: s_options) is MethodDeclarationSyntax { ContainsDiagnostics: false } method)
        {
            _files["Example.cs"] = Namespace(method.Identifier.Text == "Execute"
                ? $"[Step] public sealed partial record Example({Parameters(s_inputs, code)})\n{{\n{code}\n}}"
                : $"public class Example\n{{\n{code}\n}}");
            return this;
        }

        var unit = SyntaxFactory.ParseCompilationUnit(code, options: s_options);
        if (unit is { ContainsDiagnostics: false })
        {
            _files["Example.cs"] = unit.Usings.Count > 0 ? code : Statements(code);
            return this;
        }

        // A block can hold several expressions, each below a comment.
        foreach (var (index, part) in Part().Split(code).Index())
        {
            _files[$"Example{index}.cs"] = FindStepType(part) is { } type
                ? Namespace($"[Step] public sealed partial record Example{index}({Parameters(s_inputs, part)})\n{{\nprivate IStep<{type}> Execute() =>\n{part}\n;\n}}")
                : Namespace($"public static class Example{index}\n{{\npublic static object Create() =>\n{part}\n;\n}}");
        }

        return this;
    }

    public CompilationTest Compile(bool withImplementationOutput = false)
    {
        var test = new CompilationTest(
            _files["Usings.cs"],
            outputKind: _files.Values.Any(IsProgram)
                ? OutputKind.ConsoleApplication
                : OutputKind.DynamicallyLinkedLibrary,
            withResilience: true,
            withMocha: true,
            withImplementationOutput: withImplementationOutput,
            withAspNetCore: _withAspNetCore);
        AddReferences(test);
        foreach (var (path, source) in _files)
        {
            if (path != "Usings.cs")
            {
                test.Add(source, path);
            }
        }

        return test;
    }

    /// <summary>
    /// Returns the compilation of a block that needs nothing else.
    /// </summary>
    public static CompilationTest CompileStandalone(string code)
    {
        var test = new CompilationTest(code, withResilience: true, withMocha: true);
        AddReferences(test);
        return test;
    }

    private static void AddReferences(CompilationTest test)
    {
        var known = test.Compilation.References.Select(reference => Path.GetFileName(reference.Display)).ToHashSet();
        foreach (var reference in s_references)
        {
            if (known.Add(Path.GetFileName(reference.Display)))
            {
                test.AddReference(reference);
            }
        }
    }

    /// <summary>
    /// Returns whether the block is a complete file with namespaces of its own.
    /// </summary>
    public static bool IsStandalone(string code)
        => SyntaxFactory.ParseCompilationUnit(code, options: s_options).Members is { Count: > 0 } members
            && members.All(static member => member is BaseNamespaceDeclarationSyntax { Members.Count: > 0 });

    /// <summary>
    /// Returns whether the block only shows the head of a file.
    /// </summary>
    public static bool HasNoCode(string code)
        => SyntaxFactory.ParseCompilationUnit(code, options: s_options)
            is { ContainsDiagnostics: false, AttributeLists.Count: 0 }
                and ({ Members: [] } or { Members: [FileScopedNamespaceDeclarationSyntax { Members: [] }] });

    private static bool IsProgram(string source)
        => SyntaxFactory.ParseCompilationUnit(source, options: s_options).Members.Any(SyntaxKind.GlobalStatement);

    private void AddTypes(string code)
    {
        var unit = SyntaxFactory.ParseCompilationUnit(code, options: s_options);
        Assert.False(unit.ContainsDiagnostics, code);
        foreach (var type in unit.Members.Cast<BaseTypeDeclarationSyntax>())
        {
            foreach (var (name, declaration) in SplitGroup(type))
            {
                _files[$"{name}.cs"] = Namespace(declaration.ToString(), unit.Usings.ToString());
            }
        }
    }

    // A page can replace one step in a partial group without replacing the other steps.
    private static IEnumerable<(string Name, BaseTypeDeclarationSyntax Type)> SplitGroup(BaseTypeDeclarationSyntax type)
    {
        if (type is ClassDeclarationSyntax { Members.Count: > 0 } group
            && group.Modifiers.Any(SyntaxKind.PartialKeyword)
            && group.Members.Any(member => member is BaseTypeDeclarationSyntax))
        {
            foreach (var member in group.Members.OfType<BaseTypeDeclarationSyntax>())
            {
                foreach (var (name, declaration) in SplitGroup(member))
                {
                    yield return ($"{group.Identifier.Text}.{name}", group.WithMembers([declaration]));
                }
            }

            var members = group.Members.Where(member => member is not BaseTypeDeclarationSyntax).ToArray();
            if (members.Length > 0)
            {
                yield return (group.Identifier.Text, group.WithMembers([.. members]));
            }

            yield break;
        }

        var arity = type is TypeDeclarationSyntax { TypeParameterList.Parameters.Count: var count } ? count : 0;
        yield return ($"{type.Identifier.Text}.{arity}", type);
    }

    private string Namespace(string code, string usings = "") => $"{usings}\nnamespace {_namespace};\n{code}\n";

    private string Statements(string code)
    {
        // The same name stands for the collection where the page registers services, and for the provider afterwards.
        var services = code.Contains("services.", StringComparison.Ordinal) ? "IServiceCollection" : "IServiceProvider";
        return Namespace(
            $$"""
            public static class Example
            {
                public static async Task RunAsync({{Parameters([(services, "services"), .. s_services], code)}})
                {
            {{code}}
                    await Task.CompletedTask;
                }
            }
            """,
            "using Mocha.Mediator;");
    }

    // Only what the code uses and does not declare itself.
    private static string Parameters((string Type, string Name)[] candidates, string code)
        => string.Join(
            ", ",
            candidates
                .Where(input => Regex.IsMatch(code, $@"(?<![\w.]){input.Name}\b(?! =>)")
                    && !Regex.IsMatch(code, $@"\b(var|int|Project) {input.Name}\b"))
                .Select(input => $"{input.Type} {input.Name}"));

    // Asks the compiler which value the step has, because a page shows only the expression.
    private string? FindStepType(string expression)
    {
        var run = Compile().Run();
        var tree = CSharpSyntaxTree.ParseText(
            Namespace($"public static class Probe\n{{\npublic static void Run({Parameters(s_inputs, expression)})\n{{\nvar probe =\n{expression}\n;\n}}\n}}"),
            (CSharpParseOptions)run.Output.SyntaxTrees.First().Options,
            cancellationToken: TestContext.Current.CancellationToken);
        var model = run.Output.AddSyntaxTrees(tree).GetSemanticModel(tree);
        var value = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<EqualsValueClauseSyntax>().First().Value;
        var type = model.GetTypeInfo(value, TestContext.Current.CancellationToken).Type;
        var step = type is INamedTypeSymbol { Name: "IStep", Arity: 1 } self
            ? self
            : type?.AllInterfaces.FirstOrDefault(candidate => candidate is { Name: "IStep", Arity: 1 });
        return step?.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static MetadataReference[] CreateReferences()
    {
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == runtime);
        var libraries = new[]
        {
            typeof(Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions),
            typeof(Microsoft.Extensions.Hosting.IHostApplicationBuilder),
            typeof(Microsoft.Extensions.Logging.ILogger),
            typeof(Microsoft.Extensions.Time.Testing.FakeTimeProvider),
            typeof(Testing.CallLog),
            typeof(Testing.Compilation.FoamCompilation),
            typeof(Diagnostic),
            typeof(Assert),
            typeof(FactAttribute),
            typeof(TestContext)
        };
        return
        [
            .. platform
                .Concat(libraries.Select(type => type.Assembly.Location))
                .Distinct()
                .Select(path => MetadataReference.CreateFromFile(path))
        ];
    }

    [GeneratedRegex(@"\n\n(?=//)")]
    private static partial Regex Part();
}
