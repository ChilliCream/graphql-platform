using System.Reflection;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ErrorVisibilityTests
{
    [Theory]
    [InlineData("internal", false)]
    [InlineData("internal", true)]
    [InlineData("public", false)]
    public void Generate_Should_ProjectOnlyVisibleNestedGenericErrors(string accessibility, bool recover)
    {
        // arrange
        var expression = recover ? "Load(X).OrElse(_ => Ok(42))" : "Load(X)";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public static class Types { {{accessibility}} sealed record Oops; }
            public class Envelope<T> { public sealed record Case<U>; }
            public static partial class S
            {
                [Step] internal partial record Load(int X)
                {
                    private Result<int> Execute() => X > 5
                        ? Error(new Envelope<Types.Oops[]>.Case<int>())
                        : Ok(X);
                }
            }
            [Step] public partial record Read(int X)
            {
                private IStep<int> Execute() => {{expression}};
            }
            public static class Entry
            {
                public static int Run() => new StepExecutor().ExecuteAsync<int>(new Read(7)).AsTask().GetAwaiter().GetResult().Value;
            }
            """);

        // act
        var run = test.Run();

        // assert
        const string errorName = "global::Envelope<global::Types.Oops[]>.Case<global::System.Int32>";
        var token = TestContext.Current.CancellationToken;
        var leaf = run.Output.GetTypeByMetadataName("S+Load")!;
        var root = run.Output.GetTypeByMetadataName("Read")!;
        var contracts = root.GetAttributes().Where(static a => a.AttributeClass?.Name == "StepContractAttribute");
        var typedInterfaces = root.AllInterfaces.Where(static i => i is { Name: "IStep", Arity: 2 });
        Assert.Single(leaf.GetTypeMembers("Error"));
        Assert.Contains($"typeof({errorName})", run.GetSource("Foam.Leaf.S.Load"));
        Assert.Contains(root.AllInterfaces, static i => i is { Name: "IStep", Arity: 1 });
        if (accessibility == "internal" && !recover)
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM222", issue.Id);
            Assert.Equal("Load(X)", run.Input.SyntaxTrees.Single().GetText(token).ToString(issue.Location.SourceSpan));
            Assert.Contains($"inaccessible type '{errorName}' used in 'Read'", issue.GetMessage());
            Assert.Empty(run.Output.GetDiagnostics(token).Where(static d => d.Severity >= DiagnosticSeverity.Warning));
            Assert.Empty(root.GetTypeMembers("Error"));
            Assert.Empty(contracts);
            Assert.Empty(typedInterfaces);
            return;
        }

        run.AssertValid();
        Assert.Single(contracts);
        var errorArgument = Assert.Single(typedInterfaces).TypeArguments[1];
        var source = run.GetSource("Foam.Root.Read");
        if (recover)
        {
            Assert.Empty(root.GetTypeMembers("Error"));
            Assert.Equal("Foam.Never", errorArgument.ToDisplayString());
            Assert.DoesNotContain($"typeof({errorName})", source);
            using var stream = new MemoryStream();
            var emitted = run.Output.Emit(stream, cancellationToken: token);
            Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
            var assembly = Assembly.Load(stream.ToArray());
            Assert.Equal(42, assembly.GetType("Entry")!.GetMethod("Run")!.Invoke(null, null));
        }
        else
        {
            Assert.True(
                SymbolEqualityComparer.Default.Equals(Assert.Single(root.GetTypeMembers("Error")), errorArgument));
            Assert.Contains($"typeof({errorName})", source);
        }
    }

    [Theory]
    [InlineData("private", false, false)]
    [InlineData("protected", false, false)]
    [InlineData("private protected", false, false)]
    [InlineData("private", true, false)]
    [InlineData("protected", true, false)]
    [InlineData("private protected", true, false)]
    [InlineData("private", false, true)]
    [InlineData("protected", false, true)]
    [InlineData("private protected", false, true)]
    [InlineData("private", true, true)]
    [InlineData("protected", true, true)]
    [InlineData("private protected", true, true)]
    public void Generate_Should_CheckRestrictedRecoveryErrorsOnlyWhenTheyEscape(
        string accessibility,
        bool explicitError,
        bool recover)
    {
        // arrange
        var site = explicitError ? "Error(new Hidden())" : "new Hidden()";
        var handler = explicitError ? $"OrElse(_ => (Result<int>){site})" : $"MapError(_ => {site})";
        var recovery = recover ? ".OrElse(_ => Ok(42))" : "";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public sealed record Missing;
            public static partial class S
            {
                [Step] public partial record Load
                {
                    private Result<int> Execute() => Error(new Missing());
                }
            }
            [Step] public partial record Read
            {
                {{accessibility}} sealed record Hidden;
                private IStep<int> Execute() => Load().{{handler}}{{recovery}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        var token = TestContext.Current.CancellationToken;
        var root = run.Output.GetTypeByMetadataName("Read")!;
        var contracts = root.GetAttributes().Where(static a => a.AttributeClass?.Name == "StepContractAttribute");
        var typedInterfaces = root.AllInterfaces.Where(static i => i is { Name: "IStep", Arity: 2 });
        Assert.Contains(root.AllInterfaces, static i => i is { Name: "IStep", Arity: 1 });
        Assert.Empty(root.GetTypeMembers("Error"));
        if (recover)
        {
            run.AssertValid();
            Assert.Single(contracts);
            Assert.Equal("Foam.Never", Assert.Single(typedInterfaces).TypeArguments[1].ToDisplayString());
        }
        else
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM222", issue.Id);
            Assert.Equal(site, run.Input.SyntaxTrees.Single().GetText(token).ToString(issue.Location.SourceSpan));
            Assert.Contains("inaccessible type 'global::Read.Hidden' used in 'Read'", issue.GetMessage());
            Assert.Empty(run.Output.GetDiagnostics(token).Where(static d => d.Severity >= DiagnosticSeverity.Warning));
            Assert.Empty(contracts);
            Assert.Empty(typedInterfaces);
        }
    }

    [Theory]
    [InlineData("Mapped().OrElse(error => error) : Local()", "public")]
    [InlineData("Local() : Mapped().OrElse(error => error)", "public")]
    [InlineData("Mapped().OrElse(error => error) : Local()", "internal")]
    [InlineData("Local() : Mapped().OrElse(error => error)", "internal")]
    public void Generate_Should_JoinImportedRuntimeBoundsAndLocalExposure(string branches, string visibility)
    {
        var producer = new CompilationTest(
            """
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Foam;
            [assembly: InternalsVisibleTo("Consumer")]
            namespace Library;

            internal record Bound;
            internal sealed record Derived : Bound;

            [StepContract(typeof(Bound), RuntimeTagBounds = new[] { typeof(Bound) })]
            public sealed record Mapped : IStep<int>
            {
                private static readonly Plan<Mapped, int> s_plan = new(
                    PlanNode.LeafAsync<Mapped, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Error(new Derived()));
            }

            public static class Steps
            {
                [StepFactory] public static Mapped Mapped() => new();
            }
            """,
            "Producer").Run();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Library;
            using static Foam.Flow;
            using static Library.Steps;
            using static App.SExtensions;
            namespace App;

            public static partial class S
            {
                [Step] internal sealed partial record Local
                {
                    private Result<int> Execute() => Error(new Bound());
                }
            }

            [Step] {{visibility}} sealed partial record Read(bool First)
            {
                private IStep<int> Execute() => (First ? {{branches}}).OrElse(error => error);
            }
            """,
            "Consumer",
            producer.EmitReference(metadataOnly: true));

        var run = test.Run();

        if (visibility == "public")
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM222", issue.Id);
            var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
            Assert.Equal("Local()", text.ToString(issue.Location.SourceSpan));
            Assert.Empty(run.Output.GetTypeByMetadataName("App.Read")!.GetTypeMembers("Error"));
        }
        else
        {
            run.AssertValid();
            var contract = Assert.Single(
                run.Output.GetTypeByMetadataName("App.Read")!.GetAttributes(),
                static attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
            var bounds = Assert.Single(contract.NamedArguments, static argument => argument.Key == "RuntimeTagBounds");
            Assert.Equal(
                "Library.Bound",
                Assert
                    .IsType<ITypeSymbol>(Assert.Single(bounds.Value.Values).Value, exactMatch: false)
                    .ToDisplayString());
        }
    }

    [Theory]
    [InlineData("private")]
    [InlineData("protected")]
    [InlineData("private protected")]
    public void AtExposure_Should_RecordRestrictedErrorsForPublicAndInternalSteps(string accessibility)
    {
        // arrange
        var compilation = new CompilationTest(
            $$"""
            public class Types { {{accessibility}} sealed record Oops; }
            """).Compilation;
        var type = compilation.GetTypeByMetadataName("Types+Oops")!;
        var site = LocationInfo.At(Assert.Single(type.Locations));

        // act
        var error = ErrorTypeInfo.From(type, compilation);

        // assert
        Assert.Equal(site, error.AtExposure("public", site).InaccessibleSite);
        Assert.Equal(site, error.AtExposure("internal", site).InaccessibleSite);
    }
}
