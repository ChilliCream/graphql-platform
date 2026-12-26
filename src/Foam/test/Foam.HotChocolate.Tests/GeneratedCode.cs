using System.Runtime.Loader;
using Foam.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Runs the generators of Foam and Hot Chocolate on the same source, as the compiler does.
/// </summary>
internal sealed class GeneratedCode
{
    private const string FileName = "Foam.HotChocolate.g.cs";

    private static readonly CSharpParseOptions s_options = new(LanguageVersion.Preview);
    private static readonly MetadataReference[] s_references = CreateReferences();

    private GeneratorDriver _driver;
    private CSharpCompilation _input;
    private CSharpCompilation _output;

    private GeneratedCode(CSharpCompilation input)
    {
        _input = input;
        _driver = CSharpGeneratorDriver.Create(
            [
                new FoamGenerator().AsSourceGenerator(),
                new GraphQLServerGenerator().AsSourceGenerator(),
                new ResolverReadGenerator().AsSourceGenerator()
            ],
            parseOptions: (CSharpParseOptions)input.SyntaxTrees[0].Options,
            driverOptions: new(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        _output = Run();
    }

    /// <summary>
    /// Gets the file that completes the fields, or null when Foam wrote none.
    /// </summary>
    public string? File
        => _driver.GetRunResult().Results[0].GeneratedSources
            .SingleOrDefault(static source => source.HintName == FileName)
            .SourceText?.ToString();

    /// <summary>
    /// Gets why Foam read the fields of the file again in the last run.
    /// </summary>
    public IncrementalStepRunReason[] FieldReasons
        => [.. _driver.GetRunResult().Results[0].TrackedSteps["Foam.HotChocolate.Fields"]
            .SelectMany(static step => step.Outputs)
            .Select(static output => output.Reason)];

    /// <summary>
    /// Gets the resolvers of each class and method that Foam read in the last run, and why it read them.
    /// </summary>
    public (string[] Resolvers, IncrementalStepRunReason Reason)[] ResolverReads
        => _driver.GetRunResult().Results[2].TrackedSteps.TryGetValue("Foam.HotChocolate.Resolvers", out var steps)
            ? [.. steps
                .SelectMany(static step => step.Outputs)
                .Select(static output => (
                    ((EquatableArray<HotChocolateResolverInfo>)output.Value)
                        .Select(static resolver => $"{resolver.Kind} {resolver.Class}.{resolver.ConfigureMethod}")
                        .ToArray(),
                    output.Reason))]
            : [];

    /// <summary>
    /// Gets the diagnostics of both generators, and the errors and warnings of the compiler.
    /// </summary>
    public string[] Errors
        => [.. _driver.GetRunResult().Diagnostics
            .Concat(_output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning))
            .Select(static diagnostic => diagnostic.ToString())];

    /// <summary>
    /// Gets the partial methods that Hot Chocolate declares and whether Foam implements them.
    /// </summary>
    public (string Name, bool IsImplemented)[] ConfigureMethods
        => [.. _output
            .GetSymbolsWithName(
                static name => name.StartsWith("ConfigureField_", StringComparison.Ordinal),
                SymbolFilter.Member,
                TestContext.Current.CancellationToken)
            .Cast<IMethodSymbol>()
            .Select(static method => (
                $"{method.ContainingType.ToDisplayString()}.{method.Name}",
                method.PartialImplementationPart is not null))
            .Order()];

    public void Replace(string before, string after)
    {
        var tree = _input.SyntaxTrees.Single(tree => tree.ToString().Contains(before, StringComparison.Ordinal));
        _input = _input.ReplaceSyntaxTree(
            tree,
            Parse(
                tree.ToString().Replace(before, after, StringComparison.Ordinal),
                tree.FilePath,
                (CSharpParseOptions)tree.Options));
        _output = Run();
    }

    public MetadataReference EmitReference(params string[] aliases)
        => MetadataReference.CreateFromImage(Emit()).WithAliases(aliases);

    /// <summary>
    /// Loads the assembly and adds its GraphQL types, as a call of the generated <c>Add</c> method does.
    /// </summary>
    public void AddTypes(IRequestExecutorBuilder builder, string moduleName, params byte[][] dependencies)
    {
        var context = new AssemblyLoadContext(_output.AssemblyName, isCollectible: true);
        foreach (var dependency in dependencies)
        {
            using var library = new MemoryStream(dependency);
            context.LoadFromStream(library);
        }

        using var image = new MemoryStream(Emit());
        context
            .LoadFromStream(image)
            .GetType($"Microsoft.Extensions.DependencyInjection.{moduleName}RequestExecutorBuilderExtensions")!
            .GetMethod("Add" + moduleName, [typeof(IRequestExecutorBuilder)])!
            .Invoke(null, [builder]);
    }

    public byte[] Emit()
    {
        var errors = Errors;
        Assert.True(errors.Length == 0, string.Join('\n', errors));
        return Emit(_output);
    }

    /// <summary>
    /// Compiles a library without the generators, for a step whose contract is written by hand.
    /// </summary>
    public static byte[] EmitHandwritten(string assemblyName, string source)
        => Emit(CreateCompilation(assemblyName, [], s_options, source));

    private static byte[] Emit(CSharpCompilation compilation)
    {
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        return image.ToArray();
    }

    private CSharpCompilation Run()
    {
        _driver = _driver.RunGeneratorsAndUpdateCompilation(
            _input,
            out var output,
            out _,
            TestContext.Current.CancellationToken);
        Assert.All(_driver.GetRunResult().Results, static result => Assert.Null(result.Exception));
        return (CSharpCompilation)output;
    }

    private static SyntaxTree Parse(string source, string path, CSharpParseOptions options)
        => CSharpSyntaxTree.ParseText(
            source,
            options,
            path,
            cancellationToken: TestContext.Current.CancellationToken);

    // The assemblies of this test project without the project itself.
    private static MetadataReference[] CreateReferences()
        => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => path != typeof(GeneratedCode).Assembly.Location)
            .Select(static path => MetadataReference.CreateFromFile(path))];

    public static GeneratedCode Create(params string[] sources) => Create("Acme.Board", [], sources);

    public static GeneratedCode Create(string assemblyName, MetadataReference[] references, params string[] sources)
        => new(CreateCompilation(assemblyName, references, s_options, sources));

    /// <summary>
    /// Runs the generators in a project that sets the compiler feature.
    /// </summary>
    public static GeneratedCode CreateWithFeature(string feature, params string[] sources)
        => new(CreateCompilation("Acme.Board", [], s_options.WithFeatures([new(feature, "true")]), sources));

    /// <summary>
    /// Runs the generators in a project that does not reference the given assemblies.
    /// </summary>
    public static GeneratedCode CreateWithout(string[] assemblyNames, params string[] sources)
    {
        var compilation = CreateCompilation("Acme.Board", [], s_options, sources);
        var references = compilation.References
            .Where(reference => assemblyNames.Contains(Path.GetFileNameWithoutExtension(reference.Display)))
            .ToArray();
        Assert.Equal(assemblyNames.Length, references.Length);
        return new(compilation.RemoveReferences(references));
    }

    private static CSharpCompilation CreateCompilation(
        string assemblyName,
        MetadataReference[] references,
        CSharpParseOptions options,
        params string[] sources)
        => CSharpCompilation.Create(
            assemblyName,
            // C# allows a file-local type only in a file with a unique path.
            sources.Select((source, index) => Parse(source, $"Source{index}.cs", options)),
            [.. s_references, .. references],
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
}
