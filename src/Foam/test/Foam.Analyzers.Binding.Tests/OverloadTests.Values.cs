namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    // Before generation C# binds the call to the referenced step, whose value has another type.
    private const string ReferencedValue = """
        #nullable enable
        namespace N0
        {
            using Foam;
            using Model;
            public static partial class S
            {
                [Step] public sealed partial record Load(Project V)
                {
                    private Result<Project> Execute() => Flow.Ok(new Project(V.Id));
                }
            }
        }
        namespace App
        {
            public static class Describe
            {
                public static string It(Model.Entity value) => "entity";
                public static string It(Model.Project value) => "project";
                public static string All(System.Collections.Generic.List<Model.Entity> value) => "entities";
                public static string All(System.Collections.Generic.List<Model.Project> value) => "projects";
                public static string Many(System.Collections.Generic.IEnumerable<Model.Entity> value) => "entities";
                public static string Many(System.Collections.Generic.IEnumerable<Model.Project> value) => "projects";
                public static string Pair((Model.Entity, int) value) => "entity";
                public static string Pair((Model.Project, int) value) => "project";
                public static string Name<T>(T value) => typeof(T).Name;
            }
            public static partial class S
            {
                [Foam.Step] public sealed partial record Note(string Text)
                {
                    private Foam.Result<string> Execute() => Foam.Flow.Ok(Model.Ran.Add(Text, Text));
                }
            }
        }
        """;

    [Theory]
    [InlineData("from a in Load(Project) from b in S.Note(Describe.It(a)) select b", "project")]
    [InlineData("from a in Load(Project) let c = a from b in S.Note(Describe.It(c)) select b", "project")]
    [InlineData("from a in Load(Project) let c = Describe.It(a) from b in S.Note(c) select b", "project")]
    [InlineData("from a in Load(Project) let c = Describe.Name(a) from b in S.Note(c) select b", "Project")]
    [InlineData("Load(Project).Map(a => Describe.It(a)).Then(a => S.Note(a))", "project")]
    [InlineData("Load(Project).Map(a => a).Then(a => S.Note(Describe.It(a)))", "project")]
    [InlineData("Load(Project).Map(a => (a, 1)).Then((a, n) => S.Note(Describe.It(a)))", "project")]
    [InlineData("Load(Project).Map(a => (a, 1)).Then(t => S.Note(Describe.Pair(t)))", "project")]
    [InlineData(
        "from t in Flow.WhenAll(Load(Project), Load(Project)) from b in S.Note(Describe.It(t.Item1)) select b",
        "project")]
    [InlineData("Flow.WhenAll(Load(Project), Load(Project)).Then((a, c) => S.Note(Describe.It(a)))", "project")]
    [InlineData(
        "Flow.WhenAll(Load(Project), Load(Project)).Map(t => Describe.It(t.Item1)).Then(a => S.Note(a))",
        "project")]
    [InlineData("Flow.ForEach(new[] { Project }, p => Load(p)).Then(all => S.Note(Describe.Name(all[0])))", "Project")]
    [InlineData(
        "Load(Project).Then(a => Flow.ForEach(new[] { a }, i => S.Note(Describe.It(i)))).Map(all => all[0])",
        "project")]
    [InlineData(
        "from a in Load(Project) let l = new[] { a } "
            + "from b in Flow.ForEach(l, i => S.Note(Describe.It(i))) select b[0]",
        "project")]
    [InlineData("Load(Project).Then(a => a is var v ? S.Note(Describe.It(v)) : S.Note(\"none\"))", "project")]
    [InlineData(
        "Load(Project).Then(a => a switch { { Id: 0 } => S.Note(\"none\"), var v => S.Note(Describe.It(v)) })",
        "project")]
    [InlineData("(Number > 3 ? Load(Project) : Load(Project)).Then(a => S.Note(Describe.It(a)))", "project")]
    [InlineData("S.Keep(Load(Project)).Then(a => S.Note(Describe.It(a)))", "project")]
    [InlineData("Load(Project).Keep().Then(a => S.Note(Describe.It(a)))", "project")]
    [InlineData("Flow.Ok(Project).Then(Load).Then(a => S.Note(Describe.It(a)))", "project")]
    [InlineData("Load(Project).Do(a => S.Note(Describe.It(a)).Map(x => default(Unit))).Map(a => \"\")", "project")]
    [InlineData("from a in (from c in Load(Project) select c) from b in S.Note(Describe.It(a)) select b", "project")]
    public async Task Link_Should_UseTheTypeOfTheLocalStep_When_AReferencedOverloadReturnsAnotherType(
        string body,
        string expected)
    {
        // arrange
        var library = new CompilationTest(
            OverloadObservation.Model
                + """

                namespace N1
                {
                    using Foam;
                    using Model;
                    public static partial class S
                    {
                        [Step] public sealed partial record Load(Entity V)
                        {
                            private Result<Entity> Execute() => Flow.Ok(V);
                        }
                    }
                }
                """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(ReferencedValue, reference: library.EmitReference());
        test.Add(DeclareCaller(body, "string", Import(2)), "Caller.cs");
        var qualified = test.Fork();
        var qualifiedBody = body.Replace("Then(Load)", "Then(value => Load(value))", StringComparison.Ordinal)
            .Replace("Load", "N0.S.Load", StringComparison.Ordinal);
        qualified.Replace("Caller.cs", DeclareCaller(qualifiedBody, "string", Import(2)));

        // act, assert
        await CheckEqualsQualifiedAsync(test, qualified, library, expected);
    }
}
