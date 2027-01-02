namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    [Theory]
    [InlineData("using static N0.SExtensions;\nusing static N1.SExtensions;", "", "Load(Project)", "#0")]
    [InlineData("using static N0.SExtensions;", "using static N1.SExtensions;", "Load(Initiative)", "#1")]
    // Both scopes have a step that fits. The nearer one wins, also when the farther one fits better.
    [InlineData("using static N2.SExtensions;", "using static N0.SExtensions;", "Load(Project)", "#0")]
    [InlineData("using static N0.SExtensions;", "using static N2.SExtensions;", "Load(Project)", "#2")]
    [InlineData("using static N0.SExtensions;", "using static N3.SExtensions;", "Load(Project)", "#3")]
    [InlineData("using static N0.SExtensions;", "using static N3.SExtensions;", "Flow.Ok(Project).Then(Load)", "#3")]
    [InlineData("using static N0.SExtensions;\nusing static N3.SExtensions;", "", "Load(Project)", "FOAM202 / CS0121")]
    // C# does not look at the farther scope when the nearer one has a step of that name.
    [InlineData(
        "using static N0.SExtensions;",
        "using static N1.SExtensions;",
        "Load(Project)",
        "FOAM210 / CS1503, CS1503 (generated)")]
    [InlineData(
        "using static N0.SExtensions;\nusing static N1.SExtensions;",
        "using static N0.SExtensions;",
        "Load(Project)",
        "#0")]
    public async Task Link_Should_FollowTheScopes_When_TheImportsAreInSeveral(
        string outer,
        string inner,
        string body,
        string expected)
    {
        foreach (var isGlobal in new[] { false, true })
        {
            // arrange
            var test = new CompilationTest(
                OverloadObservation.Model
                    + Declare(
                        ["Project V", "Initiative V", "Entity V", "Project V"],
                        Layout.Classes,
                        static _ => true));
            test.Add(DeclareCaller(body, "string", isGlobal ? "" : outer, inner), "Caller.cs");
            if (isGlobal)
            {
                test.Add(outer.Replace("using static", "global using static", StringComparison.Ordinal), "Imports.cs");
            }

            // act
            var observation = await OverloadObservation.ReadAsync(test, entry: Entry);

            // assert
            AssertOutcome(expected, observation.WithIndexes());
        }
    }

    [Theory]
    [InlineData("Wrap(Load(Project))", "W0.S.Wrap, #0", "IStep<string> V", "IStep<int> V")]
    [InlineData("Wrap(Load(Project), 1)", "W1.S.Wrap, #0", "IStep<string> V, string Tag", "IStep<string> V, int Tag")]
    [InlineData("Wrap(Load(Project), 1)", "W1.S.Wrap`1, #0", "<T>IStep<T> V, string Tag", "<T>IStep<T> V, int Tag")]
    [InlineData("Load(Project).Wrap(1)", "W0.S.Wrap`1, #0", "<T>IStep<T> V, int Tag")]
    // The extension form does not choose between overloads.
    [InlineData("Load(Project).Wrap()", "FOAM202 / -", "IStep<string> V", "IStep<int> V")]
    [InlineData("Load(Project).Wrap(1)", "FOAM202 / -", "IStep<string> V, string Tag", "IStep<string> V, int Tag")]
    [InlineData("Load(Project).Wrap(1)", "FOAM202 / -", "<T>IStep<T> V, string Tag", "<T>IStep<T> V, int Tag")]
    public async Task Link_Should_ChooseTheWrapper_When_ItIsCalledAsAFactory(
        string body,
        string expected,
        params string[] wrappers)
    {
        // arrange
        var source = OverloadObservation.Model + Declare(s_two, Layout.Classes, static _ => true);
        var imports = Import(2);
        for (var i = 0; i < wrappers.Length; i++)
        {
            var generic = wrappers[i].StartsWith('<') ? "<T>" : "";
            var inputs = wrappers[i][generic.Length..];
            var wrapper = $$"""

                namespace W{{i}}
                {
                    using Foam;
                    [Step] public sealed partial record Wrap{{generic}}({{inputs}})
                    {
                        private {{inputs[..(inputs.IndexOf('>', StringComparison.Ordinal) + 1)]}} Execute() => V;
                    }
                }
                """;
            source += WithGroup(wrapper);
            imports += wrappers.Length == 1 ? $"using W{i};\n" : $"using W{i};\nusing static W{i}.SExtensions;\n";
        }
        var test = new CompilationTest(source);
        test.Add(DeclareCaller(body, "string", imports), "Caller.cs");

        // act
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry);

        // assert
        AssertOutcome(expected, observation.WithIndexes());
    }

    [Fact]
    public async Task Link_Should_ChooseTheStep_When_AnOverloadCallsAnother()
    {
        // arrange
        var test = new CompilationTest(
            OverloadObservation.Model
                + """

                namespace N0
                {
                    using N1;
                    using Foam;
                    using Model;
                    public static partial class S
                    {
                        [Step] public sealed partial record Load(Project V)
                        {
                            private IStep<string> Execute()
                                => from a in Flow.Ok(new Initiative(V.Id))
                               from b in N1.S.Load(a)
                               select b;
                        }
                    }
                }
                namespace N1
                {
                    using Foam;
                    using Model;
                    public static partial class S
                    {
                        [Step] public sealed partial record Load(Initiative V)
                        {
                            private Result<string> Execute() => Flow.Ok(Ran.Add("N1.S.Load", ""));
                        }
                    }
                }
                """);
        test.Add(DeclareCaller("Load(Project)", "string", Import(2)), "Caller.cs");

        // act
        var outer = await OverloadObservation.ReadAsync(test, entry: Entry);
        var inner = await OverloadObservation.ReadAsync(test, "N0.S+Load");

        // assert
        AssertChosen("N0.S.Load", "N1.S.Load", outer);
        AssertChosen("N1.S.Load", OverloadObservation.None, inner);
    }

    // Foam chooses before its own nested types exist. C# binds the call again with them.
    [Theory]
    [InlineData("Load(default(Other.Fail.Error))", "Other.Fail.Error V", "string V")]
    [InlineData("Load(default(Other.Fail.Error))", "string V", "Other.Fail.Error V")]
    [InlineData("Load(default(Other.Fail.Error))", "object V", "Other.Fail.Error V")]
    [InlineData("Load(default(Other.Fail.Error))", "object V", "string V")]
    public async Task Link_Should_NotDifferSilently_When_TheArgumentHasAGeneratedType(
        string body,
        params string[] overloads)
    {
        // arrange
        const string fail = """

            namespace Other
            {
                using Foam;
                [Step] public sealed partial record Fail
                {
                    private Result<int> Execute() => Flow.Error(new Model.Missing());
                }
            }
            """;

        // act
        var observation = await ObserveAsync(Layout.Classes, body, "string", overloads, fail);

        // assert
        Assert.False(observation.HasSilentDifference, observation.ToString());
    }
}
