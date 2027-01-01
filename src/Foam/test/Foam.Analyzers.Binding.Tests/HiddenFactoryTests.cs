using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# finds a member of the composition before an imported factory of the same name, and a helper method of another
/// import can fit better. The call then does not run the step, so Foam reports it instead of generating a plan. Each
/// composition is checked with the steps in the same project and in a referenced one.
/// </summary>
public sealed class HiddenFactoryTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Lib;
        public static partial class S
        {
            [Step] public partial record GetName(int Id) { private string Execute() => "g" + Id; }
            [Step] public partial record FindName(int Id) { private string? Execute() => Id > 0 ? "n" + Id : null; }
            [Step] public partial record Count(int Id) { private int Execute() => Id; }
            [Step] public partial record GetLong(int Id) { private long Execute() => Id; }
            [Step] public partial record Show(string Text) { private string Execute() => Text; }
            [Step] public partial record Read(object Id) { private string Execute() => "r" + Id; }
            [Step] public partial record Within<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
            [Step] public partial record Lead<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n is null ? Value : n); }
            [Step] public partial record Titled(string Title, IStep<int> Next) { private IStep<int> Execute() => Next.Map(n => n + Title.Length); }
        }
        """;

    private static readonly Lazy<byte[]> s_library = new(static () =>
    {
        var run = new CompilationTest(Library, "Shared").Run();
        run.AssertValid();
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image).Success);
        return image.ToArray();
    });

    [Theory]
    [InlineData(
        "private static IStep<string> Lead(string value, Result<string> next) => GetName(9);",
        "Lead(\"a\", Ok(\"x\"))",
        "Lead")]
    [InlineData(
        "private static IStep<string?> Lead(string? value, Result<string> next) => FindName(9);",
        "FindName(Id).Then(s => Lead(s, Ok(\"x\")))",
        "Lead")]
    [InlineData(
        "private static IStep<long> Lead(int value, IStep<long> next) => GetLong(9);",
        "Lead(1, GetLong(Id))",
        "Lead")]
    [InlineData("private static IStep<T> Lead<T>(T value, IStep<T> next) => next;", "Lead(\"a\", GetName(Id))", "Lead")]
    [InlineData("private IStep<string> Within(IStep<string> next) => GetName(9);", "Within(GetName(Id))", "Within")]
    [InlineData(
        "private static IStep<int> Titled(string value, Result<int> next) => Count(9);",
        "Titled(\"ab\", Ok(Id))",
        "Titled")]
    public void Generate_Should_RejectTheDeclaration_When_APrivateMethodTakesAStepAndHidesTheFactory(
        string member,
        string body,
        string name)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // arrange
            var test = Create(body, isReferenced, member);

            // act
            var run = test.Run();

            // assert
            var token = TestContext.Current.CancellationToken;
            var issue = Assert.Single(run.GeneratorDiagnostics);
            var text = run.Input.SyntaxTrees.First().GetText(token);
            Assert.Equal(("FOAM231", name), (issue.Id, text.ToString(issue.Location.SourceSpan)));
            Assert.Contains("takes the step 'next'", issue.GetMessage(), StringComparison.Ordinal);
            Assert.Empty(
                run.Output.GetDiagnostics(token).Where(static item => item.Severity == DiagnosticSeverity.Error));
        }
    }

    [Theory]
    // A method can return a generic step with the type argument of the plan or with another one.
    [InlineData(
        "private static Lib.S.Lead<string> Lead(string value, IStep<string> next) => new(value, next);",
        "{0}",
        "Lead(\"a\", GetName(Id))",
        "Lead(string, Foam.IStep<string>)")]
    [InlineData(
        "private static Lib.S.Lead<long> Lead(int value, IStep<int> next) => new(value, GetLong(9));",
        "{0}",
        "Lead(1, Count(Id))",
        "Lead(int, Foam.IStep<int>)")]
    [InlineData(
        "private Func<string, IStep<string>, IStep<string>> Lead => (v, n) => Show(v);",
        "{0}",
        "Lead(\"a\", GetName(Id))",
        "Lead")]
    [InlineData(
        "internal static IStep<string> GetName(int id) => Show(\"m\" + id);",
        "{0}",
        "GetName(Id)",
        "GetName(int)")]
    [InlineData(
        "internal static IStep<string> GetName(int id) => Show(\"m\" + id);",
        "Within({0})",
        "GetName(Id)",
        "GetName(int)")]
    [InlineData(
        "internal static IStep<string> Show(string value) => GetName(9);",
        "GetName(Id).Then({0})",
        "Show",
        "Show(string)")]
    public void Generate_Should_RejectTheCall_When_AMemberHidesTheStep(
        string member,
        string body,
        string call,
        string selected)
    {
        var repair = call == "Show" ? "text => global::Lib.S.Show(text)" : $"global::Lib.S.{call.Split('(')[0]}(...)";
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(string.Format(CultureInfo.InvariantCulture, body, call), isReferenced, member).Run();

            // assert
            AssertRejected(run, call, "App.Caller." + selected, repair);
        }
    }

    [Theory]
    [InlineData("{0}.Then(GetName => GetName(Id))")]
    [InlineData("from GetName in {0} from y in GetName(Id) select y")]
    [InlineData("from f in {0} let GetName = f from y in GetName(Id) select y")]
    [InlineData("{0}.Then(f => f is {{ }} GetName ? GetName(Id) : Show(\"y\"))")]
    [InlineData("{0}.Then(f => f switch {{ var GetName => GetName(Id) }})")]
    [InlineData("{0}.Then(f => Same(f, out var GetName) ? GetName(Id) : Show(\"y\"))")]
    public void Generate_Should_RejectTheCall_When_ADelegateFromAStepHidesTheStep(string body)
    {
        const string source = "Within(Ok<Func<int, IStep<string>>>(x => Show(\"q\" + x)))";
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(
                string.Format(CultureInfo.InvariantCulture, body, source),
                isReferenced,
                helper: "bool Same<T>(T value, out T same) => (same = value) is not null").Run();

            // assert
            var token = TestContext.Current.CancellationToken;
            var issue = Assert.Single(run.GeneratorDiagnostics);
            var text = run.Input.SyntaxTrees.First().GetText(token);
            Assert.Equal(("FOAM201", "GetName(Id)"), (issue.Id, text.ToString(issue.Location.SourceSpan)));
            Assert.Empty(
                run.Output.GetDiagnostics(token).Where(static item => item.Severity == DiagnosticSeverity.Error));
        }
    }

    [Theory]
    [InlineData("private static IStep<string> Lead(string value, Result<string> next) => GetName(9);", "Lead(\"a\", Ok(\"x\"))")]
    [InlineData("private static IStep<long> Lead(int value, IStep<long> next) => GetLong(9);", "Lead(1, GetLong(Id))")]
    [InlineData("internal static IStep<string> GetName(int id) => Show(\"m\" + id);", "GetName(Id)")]
    [InlineData("internal static IStep<string> Show(string value) => GetName(9);", "GetName(Id).Then(Show)")]
    public async Task Generate_Should_RunTheStep_When_TheCallNamesTheFactory(string member, string body)
    {
        var name = member[(member.IndexOf('>') + 2)..member.IndexOf('(')];
        var qualified = body.Contains(name + "(", StringComparison.Ordinal)
            ? body.Replace(name + "(", $"Lib.S.{name}(", StringComparison.Ordinal)
            : body.Replace($"Then({name})", $"Then(value => Lib.S.{name}(value))", StringComparison.Ordinal);
        await AssertSameAsync(qualified, member);
    }

    // C# skips a member that it cannot call, and the name can mean the member where no step is composed.
    [Theory]
    [InlineData("private int Lead => 3;", "Lead(\"a\", GetName(Id)).Map(y => y + this.Lead)")]
    [InlineData("private readonly int Lead = 3;", "Lead(\"a\", GetName(Id)).Map(y => y + this.Lead)")]
    [InlineData("private static string Lead(string value) => \"m\" + value;", "GetName(Id).Map(y => Lead(y))")]
    public async Task Generate_Should_RunTheStep_When_TheMemberDoesNotTakeTheCall(string member, string body)
        => await AssertSameAsync(body, member);

    [Theory]
    [InlineData("Read(Id)", "Read(Id)", "global::Lib.S.Read(...)")]
    [InlineData("Count(Id).Then(Read)", "Read", "id => global::Lib.S.Read(id)")]
    public void Generate_Should_RejectTheCall_When_AnImportedHelperFitsBetter(string body, string call, string repair)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, isReferenced, helper: "IStep<string> Read(int id) => GetName(9)").Run();

            // assert
            AssertRejected(run, call, "App.Helpers.Read(int)", repair);
        }
    }

    [Theory]
    [InlineData("Read(Id)", "IStep<string> Read(string id) => GetName(9)")]
    [InlineData("GetName(Id)", "IStep<string> GetName(object id) => Show(\"m\")")]
    [InlineData("Lead(\"a\", GetName(Id))", "IStep<string> Lead(string value) => Show(value)")]
    public async Task Generate_Should_RunTheStep_When_ItFitsBetterThanAnImportedHelper(string body, string helper)
        => await AssertSameAsync(body, helper: helper);

    [Fact]
    public void Generate_Should_RejectTheCall_When_AnInheritedMemberHidesTheStep()
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create("GetName(Id)", isReferenced, isDerived: true).Run();

            // assert
            AssertRejected(run, "GetName(Id)", "App.Base.GetName(int)", "global::Lib.S.GetName(...)");
        }
    }

    // A composition cannot declare a local function, whatever its name is.
    [Fact]
    public void Generate_Should_RejectTheStatement_When_ALocalFunctionHidesTheStep()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static App.SExtensions;
            namespace App;
            public static partial class S
            {
                [Step] public partial record GetName(int Id) { private string Execute() => "g" + Id; }
            }
            [Step] public partial record Caller(int Id)
            {
                private IStep<string> Execute()
                {
                    static IStep<string> GetName(int id) => Flow.Ok("l" + id);
                    return GetName(Id);
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM211", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static item => item.Severity == DiagnosticSeverity.Error));
    }

    private static void AssertRejected(RunResult run, string call, string selected, string repair)
    {
        var token = TestContext.Current.CancellationToken;
        var issue = Assert.Single(run.GeneratorDiagnostics);
        var text = run.Input.SyntaxTrees.First().GetText(token);
        Assert.Equal(("FOAM201", call), (issue.Id, text.ToString(issue.Location.SourceSpan)));
        Assert.StartsWith(
            $"'App.Caller' cannot compose '{call}'. C# finds '{selected}' before the step 'Lib.",
            issue.GetMessage(),
            StringComparison.Ordinal);
        Assert.Contains(
            $"Write '{repair}' for the step, or rename the other member.",
            issue.GetMessage(),
            StringComparison.Ordinal);
        Assert.Empty(run.Output.GetDiagnostics(token).Where(static item => item.Severity == DiagnosticSeverity.Error));
    }

    private static async Task AssertSameAsync(string body, string member = "", string helper = "")
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, isReferenced, member, helper).Run();

            // assert
            run.AssertValid();
            var library = isReferenced ? s_library.Value : null;
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", -5);
        }
    }

    private static CompilationTest Create(
        string body,
        bool isReferenced,
        string member = "",
        string helper = "",
        bool isDerived = false)
    {
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            using static App.Helpers;
            using static Foam.Flow;
            using Lib;
            using static Lib.SExtensions;
            namespace App;
            [Step] public partial record Caller(int Id){{(isDerived ? " : Base" : "")}}
            {
                {{member}}
                private IStep<string> Execute() => ({{body}}).Map(y => y + "!");
            }
            public abstract record Base
            {
                protected static IStep<string> GetName(int id) => Lib.S.Show("b" + id);
            }
            public static class Helpers
            {
                {{(helper.Length == 0 ? "" : $"public static {helper};")}}
            }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
