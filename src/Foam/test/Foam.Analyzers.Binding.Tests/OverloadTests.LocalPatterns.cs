namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    private const string PatternModel = """

        namespace Model
        {
            public sealed record Child(int Id) : Project(Id) { public string Own => "own"; }
            public sealed record Pair(Project First, Project Second);
        }
        """;

    // The value of the local step is a Child at run time, so the pattern with the written type matches.
    private static readonly string[] s_child = ["Project V -> Project = new Child(1)", "Entity V -> Entity"];
    private static readonly string[] s_childAsObject = ["Project V -> object = new Child(1)", "Entity V -> Entity"];
    private static readonly string[] s_numberAsObject = ["Project V -> object = 5", "Entity V -> Entity"];
    private static readonly string[] s_pair = ["Project V -> Pair = new Pair(new Child(1), V)", "Entity V -> Entity"];

    public static TheoryData<string, string, string[]> LocalPatterns { get; } =
        new()
        {
            {
                "Load0(Project).Then(a => a is Child s ? Steps.Note(Describe.Name(s)) : Steps.Note(\"\"))",
                "N0.Load, Child",
                s_child
            },
            {
                "from a in Load0(Project) from b in a is Child s ? Steps.Note(s.Own) : Steps.Note(\"\") select b",
                "N0.Load, own",
                s_child
            },
            {
                "Load0(Project).Then(a => a is Entity e ? Steps.Note(Describe.It(e)) : Steps.Note(\"\"))",
                "N0.Load, entity",
                s_child
            },
            {
                "Load0(Project).Then(a => a is int n ? Steps.Note(Describe.Name(n)) : Steps.Note(\"\"))",
                "N0.Load, Int32",
                s_numberAsObject
            },
            {
                "Load0(Project).Then(a => a is IOwned o ? Steps.Note(Describe.Name(o)) : Steps.Note(\"\"))",
                "N0.Load, IOwned",
                s_child
            },
            {
                "Load0(Project).Then(a => a is not Child s ? Steps.Note(\"\") : Steps.Note(s.Own + Describe.Name(s)))",
                "N0.Load, ownChild",
                s_child
            },
            // The step that C# binds has the type of the pattern, or one that cannot match it.
            {
                "Load0(Project).Then(a => a is Child s ? Steps.Note(s.Own + Describe.Name(s)) : Steps.Note(\"\"))",
                "N0.Load, ownChild",
                ["Project V -> Project = new Child(1)", "Entity V -> string"]
            },
            // A switch, with a guard and with a pattern in the guard.
            {
                "Load0(Project).Then(a => a switch { Child s => Steps.Note(s.Own + Describe.Name(s)), var p => Steps.Note(Describe.Name(p)) })",
                "N0.Load, ownChild",
                s_child
            },
            {
                "Load0(Project).Then(a => a switch { Child s when s.Own == \"\" => Steps.Note(s.Own), Project p => Steps.Note(Describe.Name(p)) })",
                "N0.Load, Project",
                s_child
            },
            {
                "Load0(Project).Then(a => a switch { var x when x is Child s => Steps.Note(s.Own + Describe.Name((s, x))), _ => Steps.Note(\"\") })",
                "N0.Load, ownValueTuple`2",
                s_child
            },
            // Patterns with parts.
            {
                "Load0(Project).Then(a => a is Child { Id: var n } s ? Steps.Note(s.Own + Describe.Name(n)) : Steps.Note(\"\"))",
                "N0.Load, ownInt32",
                s_child
            },
            {
                "Load0(Project).Then(a => a is { First: Child s } ? Steps.Note(s.Own + Describe.Name(s)) : Steps.Note(\"\"))",
                "N0.Load, ownChild",
                s_pair
            },
            {
                "Load0(Project).Then(a => a is Pair(Child s, var p) ? Steps.Note(s.Own + Describe.Name(p)) : Steps.Note(\"\"))",
                "N0.Load, ownProject",
                s_pair
            },
            {
                "Load0(Project).Then(a => a is [Child s, ..] ? Steps.Note(s.Own + Describe.Name(s)) : Steps.Note(\"\"))",
                "N0.Load, ownChild",
                ["Project V -> Project[] = [new Child(1)]", "Entity V -> Entity[]"]
            },
            {
                "from a in Load0(Project) from b in (a, 1) is (Child s, _) ? Steps.Note(s.Own + Describe.Name(s)) : Steps.Note(\"\") select b",
                "N0.Load, ownChild",
                s_child
            },
            // A pattern beside the written type.
            {
                "Load0(Project).Then(a => a is Child s and { Id: > 0 } ? Steps.Note(s.Own) : Steps.Note(\"\"))",
                "N0.Load, own",
                s_child
            },
            {
                "Load0(Project).Then(a => a is Child and var s ? Steps.Note(s.Own + Describe.Name(s)) : Steps.Note(\"\"))",
                "N0.Load, ownChild",
                s_child
            },
            {
                "Load0(Project).Then(a => a is > 1 and var n ? Steps.Note(Describe.Name(n)) : Steps.Note(\"\"))",
                "N0.Load, Int32",
                ["Project V -> object = 5", "Entity V -> int"]
            },
            {
                "Load0(Project).Then(a => a is (Child or SubProject) and var s ? Steps.Note(Describe.Name(s)) : Steps.Note(\"\"))",
                "N0.Load, Object",
                s_childAsObject
            },
            {
                "Load0(Project).Then(a => a is Child s && s is var v && v is Project p ? Steps.Note(v.Own + Describe.Name(p)) : Steps.Note(\"\"))",
                "N0.Load, ownProject",
                s_child
            },
            // The variable is an error, a resource or the value of a wrapper.
            {
                "Load0(Project).Then(a => a is Child and var s ? Flow.Error(s) : Flow.Ok(\"\"))",
                "N0.Load, Child { Id = 1, Own = own }",
                s_child
            },
            {
                "Load0(Project).Then(a => a is Pair { First: var p } ? Flow.Error(p) : Flow.Ok(\"\"))",
                "N0.Load, Child { Id = 1, Own = own }",
                ["Project V -> object = new Pair(new Child(1), V)", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Then(a => a is Project p ? Flow.Provide(Steps.Owned(), p) : Steps.Note(\"\"))",
                "N0.Load, Project",
                s_childAsObject
            },
            {
                "Load0(Project).Then(a => a is Child s ? Library.Steps.Around(Flow.Ok(s)).Map(x => x.Own) : Steps.Note(\"\")).Then(t => Steps.Note(t))",
                "N0.Load, own",
                s_child
            },
            // No pattern, but a written type.
            {
                "from a in Load0(Project) let s = a as Child from b in Steps.Note(s!.Own + Describe.Name(s)) select b",
                "N0.Load, ownChild",
                s_child
            },
            {
                "Load0(Project).Map(a => (Child)a).Then(s => Steps.Note(s.Own + Describe.Name(s)))",
                "N0.Load, ownChild",
                s_child
            }
        };

    [Theory]
    [MemberData(nameof(LocalPatterns))]
    public async Task Link_Should_EqualTheQualifiedCall_When_APatternReadsTheValue(
        string body,
        string expected,
        string[] overloads)
    {
        // arrange
        var (test, qualified, library) = CreateLocalCall(body, overloads);

        // act, assert
        await CheckEqualsQualifiedAsync(test, qualified, library, expected);
    }
}
