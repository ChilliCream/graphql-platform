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
                "Load0(Project).Then(a => a is Child s ? S.Note(Describe.Name(s)) : S.Note(\"\"))",
                "N0.S.Load, Child",
                s_child
            },
            {
                "from a in Load0(Project) from b in a is Child s ? S.Note(s.Own) : S.Note(\"\") select b",
                "N0.S.Load, own",
                s_child
            },
            {
                "Load0(Project).Then(a => a is Entity e ? S.Note(Describe.It(e)) : S.Note(\"\"))",
                "N0.S.Load, entity",
                s_child
            },
            {
                "Load0(Project).Then(a => a is int n ? S.Note(Describe.Name(n)) : S.Note(\"\"))",
                "N0.S.Load, Int32",
                s_numberAsObject
            },
            {
                "Load0(Project).Then(a => a is IOwned o ? S.Note(Describe.Name(o)) : S.Note(\"\"))",
                "N0.S.Load, IOwned",
                s_child
            },
            {
                "Load0(Project).Then(a => a is not Child s ? S.Note(\"\") : S.Note(s.Own + Describe.Name(s)))",
                "N0.S.Load, ownChild",
                s_child
            },
            // The step that C# binds has the type of the pattern, or one that cannot match it.
            {
                "Load0(Project).Then(a => a is Child s ? S.Note(s.Own + Describe.Name(s)) : S.Note(\"\"))",
                "N0.S.Load, ownChild",
                ["Project V -> Project = new Child(1)", "Entity V -> string"]
            },
            // A switch, with a guard and with a pattern in the guard.
            {
                "Load0(Project).Then(a => a switch { Child s => S.Note(s.Own + Describe.Name(s)), var p => S.Note(Describe.Name(p)) })",
                "N0.S.Load, ownChild",
                s_child
            },
            {
                "Load0(Project).Then(a => a switch { Child s when s.Own == \"\" => S.Note(s.Own), Project p => S.Note(Describe.Name(p)) })",
                "N0.S.Load, Project",
                s_child
            },
            {
                "Load0(Project).Then(a => a switch { var x when x is Child s => S.Note(s.Own + Describe.Name((s, x))), _ => S.Note(\"\") })",
                "N0.S.Load, ownValueTuple`2",
                s_child
            },
            // Patterns with parts.
            {
                "Load0(Project).Then(a => a is Child { Id: var n } s ? S.Note(s.Own + Describe.Name(n)) : S.Note(\"\"))",
                "N0.S.Load, ownInt32",
                s_child
            },
            {
                "Load0(Project).Then(a => a is { First: Child s } ? S.Note(s.Own + Describe.Name(s)) : S.Note(\"\"))",
                "N0.S.Load, ownChild",
                s_pair
            },
            {
                "Load0(Project).Then(a => a is Pair(Child s, var p) ? S.Note(s.Own + Describe.Name(p)) : S.Note(\"\"))",
                "N0.S.Load, ownProject",
                s_pair
            },
            {
                "Load0(Project).Then(a => a is [Child s, ..] ? S.Note(s.Own + Describe.Name(s)) : S.Note(\"\"))",
                "N0.S.Load, ownChild",
                ["Project V -> Project[] = [new Child(1)]", "Entity V -> Entity[]"]
            },
            {
                "from a in Load0(Project) from b in (a, 1) is (Child s, _) ? S.Note(s.Own + Describe.Name(s)) : S.Note(\"\") select b",
                "N0.S.Load, ownChild",
                s_child
            },
            // A pattern beside the written type.
            {
                "Load0(Project).Then(a => a is Child s and { Id: > 0 } ? S.Note(s.Own) : S.Note(\"\"))",
                "N0.S.Load, own",
                s_child
            },
            {
                "Load0(Project).Then(a => a is Child and var s ? S.Note(s.Own + Describe.Name(s)) : S.Note(\"\"))",
                "N0.S.Load, ownChild",
                s_child
            },
            {
                "Load0(Project).Then(a => a is > 1 and var n ? S.Note(Describe.Name(n)) : S.Note(\"\"))",
                "N0.S.Load, Int32",
                ["Project V -> object = 5", "Entity V -> int"]
            },
            {
                "Load0(Project).Then(a => a is (Child or SubProject) and var s ? S.Note(Describe.Name(s)) : S.Note(\"\"))",
                "N0.S.Load, Object",
                s_childAsObject
            },
            {
                "Load0(Project).Then(a => a is Child s && s is var v && v is Project p ? S.Note(v.Own + Describe.Name(p)) : S.Note(\"\"))",
                "N0.S.Load, ownProject",
                s_child
            },
            // The variable is an error, a resource or the value of a wrapper.
            {
                "Load0(Project).Then(a => a is Child and var s ? Flow.Error(s) : Flow.Ok(\"\"))",
                "N0.S.Load, Child { Id = 1, Own = own }",
                s_child
            },
            {
                "Load0(Project).Then(a => a is Pair { First: var p } ? Flow.Error(p) : Flow.Ok(\"\"))",
                "N0.S.Load, Child { Id = 1, Own = own }",
                ["Project V -> object = new Pair(new Child(1), V)", "Entity V -> Entity"]
            },
            {
                "Load0(Project).Then(a => a is Project p ? Flow.Provide(S.Owned(), p) : S.Note(\"\"))",
                "N0.S.Load, Project",
                s_childAsObject
            },
            {
                "Load0(Project).Then(a => a is Child s ? Library.S.Around(Flow.Ok(s)).Map(x => x.Own) : S.Note(\"\")).Then(t => S.Note(t))",
                "N0.S.Load, own",
                s_child
            },
            // No pattern, but a written type.
            {
                "from a in Load0(Project) let s = a as Child from b in S.Note(s!.Own + Describe.Name(s)) select b",
                "N0.S.Load, ownChild",
                s_child
            },
            {
                "Load0(Project).Map(a => (Child)a).Then(s => S.Note(s.Own + Describe.Name(s)))",
                "N0.S.Load, ownChild",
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
