using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ReferencedErrorIdentityTests
{
    private const string Imports = """
        using Foam;
        using static Foam.Flow;

        """;

    private const string FirstLibrary = """
        namespace Shared { public interface IFault; }
        namespace First
        {
            public sealed record Rejected : Shared.IFault;

            [Step]
            public sealed partial record Fail(int Value)
            {
                private Result<int> Execute() => Error(new Rejected());
            }
        }
        """;

    private const string SecondLibrary = """
        namespace Second;

        public sealed record Denied : Shared.IFault;

        [Step]
        public sealed partial record Fail(int Value)
        {
            private Result<int> Execute() => Error(new Denied());
        }
        """;

    private const string Consumer = """
        #pragma warning disable CS8509
        [Step]
        public sealed partial record Run(int Value)
        {
            private IStep<int> Execute() => new Second.Fail(Value)
                .Then(value => new First.Fail(value))
                .OrElse(error => error switch { Shared.IFault fault => Ok(70) });
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_RejectTheSwitch_When_TheOtherErrorImplementsADifferentInterface(bool metadataOnly)
    {
        // arrange
        var first = Library(FirstLibrary, "First").EmitReference(metadataOnly);
        var second = Library(
            "namespace Shared { internal interface IFault; }\nnamespace Second {\n"
            + SecondLibrary.Replace("namespace Second;", "", StringComparison.Ordinal) + "}",
            "Second").EmitReference(metadataOnly);
        var test = CreateConsumer(first, second);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM310"], run.GeneratorDiagnostics.Select(issue => issue.Id).Distinct().ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_AcceptTheSwitch_When_BothErrorsImplementTheSameInterface(bool metadataOnly)
    {
        // arrange
        var first = Library(FirstLibrary, "First").EmitReference(metadataOnly);
        var second = Library(SecondLibrary, "Second", first).EmitReference(metadataOnly);
        var test = CreateConsumer(first, second);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    private const string FailingLibrary = """
        namespace Shared { public sealed record Gone; }
        namespace First
        {
            [Step] public sealed partial record Fail(int Value)
            {
                private Result<int> Execute() => Error(new Shared.Gone());
            }
        }
        """;

    private const string HandlingLibrary = """
        namespace Shared { internal sealed record Gone; }
        namespace Second
        {
            [Step] public sealed partial record Safe(IStep<int> Next)
            {
                private IStep<int> Execute() => Next.OrElse(error => error switch
                {
                    Shared.Gone gone => Ok(70),
                    _ => error
                });
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_PreserveTheError_When_AnImportedWrapperHandlesAnotherTypeOfTheSameName(bool metadataOnly)
    {
        // arrange
        var first = Library(FailingLibrary, "First").EmitReference(metadataOnly);
        var second = Library(HandlingLibrary, "Second").EmitReference(metadataOnly);
        var test = new CompilationTest(
            Imports
                + """
                [Step] public sealed partial record Run(int Value)
                {
                    private IStep<int> Execute() => new Second.Safe(new First.Fail(Value));
                }
                """,
            reference: first,
            withImplementationOutput: true);
        test.AddReference(second);

        // act
        var run = test.Run();

        // assert
        var errors = run
            .Output.GetTypeByMetadataName("Run")!
            .GetAttributes()
            .Single(static attribute => attribute.AttributeClass?.Name == "StepContractAttribute")
            .ConstructorArguments[0]
            .Values;
        var error = Assert.IsType<ITypeSymbol>(Assert.Single(errors).Value, exactMatch: false);
        Assert.Equal("First", error.ContainingAssembly.Name);
    }

    [Fact]
    public void Link_Should_RejectTheContract_When_AnImportedHandlerWouldBeExportedAsAnotherType()
    {
        // arrange
        var first = Library(FailingLibrary, "First").EmitReference();
        var second = Library(HandlingLibrary, "Second").EmitReference();
        var test = new CompilationTest(
            Imports
                + """
                [Step] public sealed partial record Forward(IStep<int> Next)
                {
                    private IStep<int> Execute() => new Second.Safe(Next);
                }
                """,
            reference: first,
            withImplementationOutput: true);
        test.AddReference(second);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM222"], run.GeneratorDiagnostics.Select(issue => issue.Id).Distinct().ToArray());
    }

    [Fact]
    public void Link_Should_RejectTheContract_When_TwoErrorsUseTheSameGeneratedName()
    {
        // arrange
        var first = Library(FailingLibrary, "First").EmitReference().WithAliases(["Remote"]);
        var second = Library(
                FailingLibrary.Replace("namespace First", "namespace Second", StringComparison.Ordinal),
                "Second")
            .EmitReference()
            .WithAliases(["Remote"]);
        var test = new CompilationTest(
            "extern alias Remote;\n"
                + Imports
                + """
                [Step] public sealed partial record Run(int Value)
                {
                    private IStep<int> Execute() => new Remote::First.Fail(Value)
                        .Then(value => new Remote::Second.Fail(value));
                }
                """,
            reference: first,
            withImplementationOutput: true);
        test.AddReference(second);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(
            "Generated code cannot distinguish the error types named 'Remote::Shared.Gone'. "
                + "Give one of the error types a distinct name or use an assembly alias. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam201 "
                + "or docs/diagnostics/foam201.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Fact]
    public void Link_Should_RejectTheSwitch_When_OnlyTheApplicationErrorDerivesFromThePatternType()
    {
        // arrange
        var second = Library(
                """
                namespace Shared { public abstract record Base; }
                namespace Second
                {
                    public sealed record Denied : Shared.Base;
                    [Step] public sealed partial record Fail(int Value)
                    {
                        private Result<int> Execute() => Error(new Denied());
                    }
                }
                """,
                "Second")
            .EmitReference();
        var test = new CompilationTest(
            Imports
                + """
                #pragma warning disable CS0436, CS8509
                namespace Shared { public abstract record Base; }
                public sealed record Rejected : Shared.Base;
                [Step] public sealed partial record Fail(int Value)
                {
                    private Result<int> Execute() => Error(new Rejected());
                }
                [Step] public sealed partial record Run(int Value)
                {
                    private IStep<int> Execute() => new Second.Fail(Value)
                        .Then(value => new Fail(value))
                        .OrElse(error => error switch { Shared.Base fault => Ok(70) });
                }
                """,
            reference: second,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM310"], run.GeneratorDiagnostics.Select(issue => issue.Id).Distinct().ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Link_Should_AcceptTheSwitch_When_TheBaseTypeIsShared(bool metadataOnly, bool newerVersion)
    {
        // arrange
        const string shared = "namespace Shared; public class Errors<T> { public abstract record Base<TValue>; }";
        const string library = """
            namespace Second;
            public sealed record Denied : Shared.Errors<string>.Base<(int Key, string Text)>;
            [Step] public sealed partial record Fail(int Value)
            {
                private Result<int> Execute() => Error(new Denied());
            }
            """;
        var original = Library("[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")]\n" + shared, "Shared")
            .EmitReference(metadataOnly);
        var second = Library(library, "Second", original).EmitReference(metadataOnly);
        var reference = newerVersion
            ? Library("[assembly: System.Reflection.AssemblyVersion(\"2.0.0.0\")]\n" + shared, "Shared")
                .EmitReference(metadataOnly)
            : original;
        var test = new CompilationTest(
            "extern alias Remote;\n"
                + Imports
                + """
                #pragma warning disable CS8509
                public sealed record Rejected : Remote::Shared.Errors<string>.Base<(int Number, string Name)>;
                [Step] public sealed partial record Fail(int Value)
                {
                    private Result<int> Execute() => Error(new Rejected());
                }
                [Step] public sealed partial record Run(int Value)
                {
                    private IStep<int> Execute() => new Second.Fail(Value)
                        .Then(value => new Fail(value))
                        .OrElse(error => error switch
                        {
                            Remote::Shared.Errors<string>.Base<(int, string)> fault => Ok(70)
                        });
                }
                """,
            reference: reference.WithAliases(["Remote"]),
            withImplementationOutput: true);
        test.AddReference(second);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    private static CompilationTest CreateConsumer(MetadataReference first, MetadataReference second)
    {
        var test = new CompilationTest(Imports + Consumer, reference: first, withImplementationOutput: true);
        test.AddReference(second);
        return test;
    }

    private static RunResult Library(string source, string name, MetadataReference? reference = null)
    {
        var run = new CompilationTest(Imports + source, name, reference, withImplementationOutput: true).Run();
        run.AssertValid();
        return run;
    }
}
