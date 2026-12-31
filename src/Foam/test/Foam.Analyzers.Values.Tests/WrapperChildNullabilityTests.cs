using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class WrapperChildNullabilityTests
{
    private const string Wrappers = """
        using Foam;

        namespace Wrappers;

        public static partial class S
        {
            [Step] public sealed partial record Pass<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }

            [Step] public sealed partial record FindText(int Id)
            {
                private string? Execute() => Id > 0 ? "found" : null;
            }
        }
        """;

    private const string ImportedWrapper = """
        using System.Threading.Tasks;
        using Foam;

        namespace Wrappers;

        [StepContract([])]
        public sealed record PassFirst<T>(IStep<T> Next, IStep<int> Label) : IStep<T>
        {
            IPlan<T> IStep<T>.Plan => Next.Plan;

            private ValueTask<Result<T>> Execute(StepContext context) => Next.RunAsync(context);
        }

        public static class LabelStepExtensions
        {
            [StepFactory]
            public static PassFirst<T> PassFirst<T>(this IStep<T> next, IStep<int> label) => new(next, label);
        }
        """;

    [Theory]
    [InlineData("Pass((IStep<Project?>)(Ok(project)))", false)]
    [InlineData("Pass((IStep<Project?>)(Ok(project)))", true)]
    [InlineData("Pass<Project?>(Ok(project))", false)]
    [InlineData("Pass<Project?>(Ok(project))", true)]
    [InlineData("Pass((IStep<Project>)(Id < 3 ? Find(Id) : Ok(project)))", false, "CS8619")]
    [InlineData("Pass((IStep<Project>)(Id < 3 ? Find(Id) : Ok(project)))", true, "CS8619")]
    [InlineData("Pass((IStep<Project?>)(Open(Id)))", false, "CS8619")]
    [InlineData("Pass((IStep<Project?>)(Open(Id)))", true, "CS8619")]
    // The copy repeats the real warnings at the explicit wrapper boundary.
    [InlineData("Pass<Project?>((IStep<Project>)Open(Id))", false, "CS8620", true)]
    [InlineData("Pass<Project?>((IStep<Project>)Open(Id))", true, "CS8620", true)]
    [InlineData("Pass<Project>((IStep<Project?>)Ok(project))", false, "CS8620", true)]
    [InlineData("Pass<Project>((IStep<Project?>)Ok(project))", true, "CS8620", true)]
    [InlineData("Pass<List<Project?>>(Ok(new List<Project> { project })).Map(list => list[0])", false)]
    [InlineData("Pass<List<Project?>>(Ok(new List<Project> { project })).Map(list => list[0])", true)]
    [InlineData("Ok(project).PassFirst<Project?>(Ok(Id))", true)]
    [InlineData("((IStep<Project?>)Find(Id)).PassFirst(Ok(Id))", true)]
    [InlineData(
        "Wrappers.S.FindText(Id).PassFirst(Ok(Id)).Map(text => text is null ? null : new Project(text.Length))",
        true)]
    public void Generate_Should_NotIntroduceWarnings_When_AWrapperChildChangesNullability(
        string wrapper,
        bool imported,
        string? expectedWarning = null,
        bool copiedWarning = false)
    {
        // arrange
        MetadataReference? reference = null;
        if (imported)
        {
            var producer = new CompilationTest(Wrappers, "Wrappers");
            producer.Add(ImportedWrapper, "ImportedWrapper.cs");
            reference = producer.Run().EmitReference();
        }

        // act
        var expected = ReadWarnings(Compile("      "));
        var actual = ReadWarnings(Compile("[Step]"));

        // assert
        if (expectedWarning is null)
        {
            Assert.Empty(expected);
            Assert.Empty(actual);
            return;
        }

        var authored = Assert.Single(expected);
        Assert.Equal(expectedWarning, authored.Id);
        Assert.Equal(copiedWarning ? 2 : 1, actual.Length);
        var site = authored.Location.GetLineSpan();
        var original = Assert.Single(actual, warning => warning.Location.GetLineSpan().Path == site.Path);
        Assert.Equal(authored.Id, original.Id);
        Assert.Equal(site, original.Location.GetLineSpan());
        Assert.Equal(authored.GetMessage(), original.GetMessage());
        if (copiedWarning)
        {
            var copy = Assert.Single(actual, warning => warning.Location.GetLineSpan().Path != site.Path);
            var mapped = copy.Location.GetMappedLineSpan();
            Assert.Equal(authored.Id, copy.Id);
            Assert.Equal(authored.GetMessage(), copy.GetMessage());
            Assert.Equal(site.Path, mapped.Path);
            Assert.Equal(site.StartLinePosition, mapped.StartLinePosition);
        }

        RunResult Compile(string marker)
        {
            var test = new CompilationTest(
                $$"""
                using System.Collections.Generic;
                using Foam;
                using static App.SExtensions;
                using static Foam.Flow;
                using Wrappers;
                using static Wrappers.SExtensions;

                namespace App;

                public sealed record Project(int Id);

                public static partial class S
                {
                    [Step] public readonly partial record struct Find(int Id)
                    {
                        private Project? Execute() => Id > 0 ? new(Id) : null;
                    }

                    [Step] public sealed partial record Open(int Id)
                    {
                        private Project Execute() => new(Id);
                    }
                }

                {{marker}} public sealed partial record Run(int Id)
                {
                    private IStep<Project> Execute()
                        => from project in Ok(new Project(Id))
                           from result in {{wrapper}}.Map(p => p ?? project)
                           select result;
                }
                """,
                reference: reference,
                withImplementationOutput: true);
            if (!imported)
            {
                test.Add(Wrappers, "Wrapper.cs");
            }

            return test.Run();
        }
    }

    private static Diagnostic[] ReadWarnings(RunResult run)
    {
        Assert.Empty(run.GeneratorDiagnostics);
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return [.. diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning)];
    }
}
