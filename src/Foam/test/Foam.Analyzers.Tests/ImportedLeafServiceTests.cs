using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A plan that calls a leaf of another assembly checks the services of that leaf and reports them at the call.
/// </summary>
public sealed partial class ImportedLeafServiceTests
{
    private const string Library = """
        using System.Threading.Tasks;
        using Foam;
        namespace Library;

        public interface IStore<T>;

        public interface IInvoiceStore;

        internal interface IHidden;

        public static partial class S
        {
            [Step] public sealed partial record ReadStore<T> { private int Execute(IStore<T> store) => 1; }

            [Step] public sealed partial record ReadStoreAsync<T>
            {
                private async Task<int> Execute(IStore<T> store) { await Task.Yield(); return 1; }
            }

            [Step] public sealed partial record GetInvoiceById(int Id) { private int Execute(IInvoiceStore store) => Id; }

            [Step] public sealed partial record ReadHiddenAsync
            {
                private async ValueTask<int> Execute(IHidden hidden) { await Task.Yield(); return 1; }
            }

            [Step] public sealed partial record AddOne(int Value) { private int Execute() => Value + 1; }

            [Step] public sealed partial record ReadContext
            {
                private int Execute(StepContext context, IInvoiceStore store) => 1;
            }
        }
        """;

    private const string HandwrittenWrapper = """
        using Foam;
        namespace Library.Handwritten;

        [StepContract([])]
        public sealed record Guard<T>(IStep<T> Next) : IStep<T>
        {
            public static Plan<Guard<T>, T> Plan { get; } = new(
                PlanNode.LeafAsync<Guard<T>, T>(
                    static (ref step, context) => context.InvokeAsync(step.Next),
                    new() { Services = [typeof(IInvoiceStore)] },
                    []));

            IPlan<T> IStep<T>.Plan => Plan;
        }

        public static class GuardStepExtensions
        {
            [StepFactory] public static Guard<T> Guard<T>(this IStep<T> next) => new(next);
        }
        """;

    // Contains a leaf, and a composition that calls a leaf of a third assembly.
    private const string Package = """
        using Foam;
        using Library;
        namespace Packaged;

        public interface ICalledDirectly;

        [Step] public sealed partial record ReadDirect { private int Execute(ICalledDirectly service) => 1; }

        [Step] public sealed partial record ReadInvoice
        {
            private IStep<int> Execute() => Library.S.GetInvoiceById(7);
        }
        """;

    [Theory]
    [InlineData("Library.S.ReadStore<Order>()", "Library.S+ReadStore`1[App.Order]", "Library.IStore`1[App.Order]")]
    [InlineData(
        "Library.S.ReadStoreAsync<Order>()",
        "Library.S+ReadStoreAsync`1[App.Order]",
        "Library.IStore`1[App.Order]")]
    [InlineData("Library.S.GetInvoiceById(7)", "Library.S+GetInvoiceById", "Library.IInvoiceStore")]
    [InlineData("new Library.S.GetInvoiceById(7)", "Library.S+GetInvoiceById", "Library.IInvoiceStore")]
    [InlineData("Library.S.ReadHiddenAsync()", "Library.S+ReadHiddenAsync", "Library.IHidden")]
    public void Validate_Should_ReportTheServiceAtTheCall_When_AnImportedLeafNeedsIt(
        string call,
        string step,
        string service)
    {
        // arrange
        var library = EmitLibrary();

        // act
        var missing = Validate(call, isRegistered: false, library);
        var registered = Validate(call, isRegistered: true, library);

        // assert
        Assert.Equal([$"{service} for {step} at {CallSite(call)}"], missing.MissingServices);
        Assert.Empty(missing.UncheckedSteps);
        Assert.Equal("FOAM922", missing.Error);
        registered.AssertPassed();
    }

    [Fact]
    public void ThrowIfInvalid_Should_Pass_When_AnImportedLeafNeedsNoService()
    {
        // arrange
        var library = EmitLibrary();

        // act
        var result = Validate("Library.S.AddOne(1)", isRegistered: false, library);

        // assert
        result.AssertPassed();
    }

    [Fact]
    public void Validate_Should_LeaveTheCallUnchecked_When_AnImportedLeafTakesTheContext()
    {
        // arrange
        const string call = "Library.S.ReadContext()";
        var library = EmitLibrary();

        // act
        var missing = Validate(call, isRegistered: false, library);
        var registered = Validate(call, isRegistered: true, library);

        // assert
        Assert.Equal([$"Library.IInvoiceStore for Library.S+ReadContext at {CallSite(call)}"], missing.MissingServices);
        Assert.Equal([$"Library.S+ReadContext at {CallSite(call)}"], missing.UncheckedSteps);
        Assert.Empty(registered.MissingServices);
        Assert.Equal([$"Library.S+ReadContext at {CallSite(call)}"], registered.UncheckedSteps);
        Assert.Equal("FOAM922", registered.Error);
    }

    [Theory]
    [InlineData("Library.S.ReadContext().Guard()", "Library.S+ReadContext")]
    [InlineData("Opaque.Guard()", "App.Caller")]
    public void Validate_Should_CheckTheWrapperAndItsChild_When_AnImportedHandwrittenLeafRunsAChild(
        string call,
        string uncheckedStep)
    {
        // arrange
        var library = EmitLibrary();

        // act
        var result = Validate(call, isRegistered: false, library);

        // assert
        Assert.Contains(
            $"Library.IInvoiceStore for Library.Handwritten.Guard`1[System.Int32] at {CallSite(call)}",
            result.MissingServices);
        Assert.StartsWith($"{uncheckedStep} at Steps.cs(", Assert.Single(result.UncheckedSteps));
    }

    [Fact]
    public void Validate_Should_ReportTheServiceAtTheCall_When_ThePackageWasBuiltWithoutLeafPlans()
    {
        // arrange
        const string call = "new Packaged.ReadDirect()";
        var library = EmitLibrary();
        var package = EmitWithoutLeafPlans(CompilePackage(library));

        // act
        var missing = Validate(call, isRegistered: false, library, package);
        var registered = Validate(call, isRegistered: true, library, package);

        // assert
        Assert.Equal(
            [$"Packaged.ICalledDirectly for Packaged.ReadDirect at {CallSite(call)}"],
            missing.MissingServices);
        Assert.Empty(missing.UncheckedSteps);
        registered.AssertPassed();
    }

    [Fact]
    public void Validate_Should_LeaveALeafOfAThirdAssemblyUnchecked_When_OnlyThePackageWasBuiltWithoutLeafPlans()
    {
        // arrange
        const string call = "new Packaged.ReadInvoice()";
        var library = EmitLibrary();
        var run = CompilePackage(library);

        // act
        var before = Validate(call, isRegistered: false, library, EmitWithoutLeafPlans(run));
        var rebuilt = Validate(call, isRegistered: false, library, Emit(run));

        // assert
        Assert.Empty(before.MissingServices);
        Assert.Equal(["Library.S+GetInvoiceById at Steps.cs(11,37)"], before.UncheckedSteps);
        Assert.Equal(
            ["Library.IInvoiceStore for Library.S+GetInvoiceById at Steps.cs(11,37)"],
            rebuilt.MissingServices);
        Assert.Empty(rebuilt.UncheckedSteps);
    }

    private static string ConsumerSource(string call)
    {
        var input = call.Contains("Opaque", StringComparison.Ordinal) ? "(IStep<int> Opaque)" : "";
        return $$"""
            using Foam;
            using Library.Handwritten;
            using Library;
            namespace App;
            public sealed class Order;
            [Step] public sealed partial record Caller{{input}} { private IStep<int> Execute() => {{call}}; }
            """;
    }

    private static string CallSite(string call)
    {
        var lines = ConsumerSource(call).ReplaceLineEndings("\n").Split('\n');
        return $"Steps.cs({lines.Length},{lines[^1].IndexOf(call, StringComparison.Ordinal) + 1})";
    }

    private static byte[] EmitLibrary()
    {
        var test = new CompilationTest(Library, "Library");
        test.Add(HandwrittenWrapper, "Guard.cs");
        return Emit(test.Run());
    }

    private static RunResult CompilePackage(byte[] library)
        => new CompilationTest(Package, "Packaged", MetadataReference.CreateFromImage(library)).Run();

    private static Validation Validate(string call, bool isRegistered, params byte[][] libraries)
    {
        var test = new CompilationTest(ConsumerSource(call));
        foreach (var library in libraries)
        {
            test.AddReference(MetadataReference.CreateFromImage(library));
        }

        var context = new AssemblyLoadContext(nameof(ImportedLeafServiceTests), isCollectible: true);
        try
        {
            foreach (var library in libraries)
            {
                context.LoadFromStream(new MemoryStream(library));
            }

            var caller = context
                .LoadFromStream(new MemoryStream(Emit(test.Run())))
                .GetType("App.Caller", throwOnError: true)!;
            var plan = caller.GetProperty("Plan", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
            var result = (PlanValidationResult)
                plan.GetType().GetMethod("Validate")!.Invoke(plan, [new Probe(isRegistered)])!;
            return Validation.Create(result);
        }
        finally
        {
            context.Unload();
        }
    }

    private static byte[] Emit(RunResult run)
    {
        run.AssertValid();
        return Emit(run.Output);
    }

    private static byte[] Emit(CSharpCompilation compilation)
    {
        using var image = new MemoryStream();
        var result = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return image.ToArray();
    }

    // Gives the generated calls the contract of a generator that does not link the plan of a leaf.
    private static byte[] EmitWithoutLeafPlans(RunResult run)
    {
        run.AssertValid();
        var token = TestContext.Current.CancellationToken;
        var compilation = run.Output;
        var removed = 0;
        foreach (var tree in run.Output.SyntaxTrees)
        {
            var text = LeafPlanMember().Replace(
                tree.GetText(token).ToString(),
                _ =>
                {
                    removed++;
                    return "";
                });
            var replacement = CSharpSyntaxTree.ParseText(
                text,
                (CSharpParseOptions)tree.Options,
                tree.FilePath,
                cancellationToken: token);
            compilation = compilation.ReplaceSyntaxTree(tree, replacement);
        }

        Assert.Equal(1, removed);
        return Emit(compilation);
    }

    [GeneratedRegex(@"LeafPlan = static \(\) => [\w.:]+\.Plan\.Root, ")]
    private static partial Regex LeafPlanMember();

    private sealed class Probe(bool isRegistered) : IServiceProvider, IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => isRegistered;

        public object? GetService(Type serviceType) => throw new NotSupportedException();
    }

    // The types of a result belong to an assembly that is unloaded, so the tests compare their names.
    private sealed record Validation(string[] MissingServices, string[] UncheckedSteps, string? Error)
    {
        public void AssertPassed()
        {
            Assert.Empty(MissingServices);
            Assert.Empty(UncheckedSteps);
            Assert.Null(Error);
        }

        private static string Format(PlanServiceSite site)
            => $"{site.StepType} at {site.Location?.Path}({site.Location?.Line},{site.Location?.Column})";

        public static Validation Create(PlanValidationResult result)
        {
            Assert.True(result.IsAvailable);
            var missing = result.MissingServices.SelectMany(service =>
                service.Steps.Select(site => $"{service.ServiceType} for {Format(site)}")
            );
            var error = Record.Exception(result.ThrowIfInvalid);
            return new([.. missing], [.. result.UncheckedSteps.Select(Format)], (string?)error?.Data["foam.code"]);
        }
    }
}
