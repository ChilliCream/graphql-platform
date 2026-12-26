using System.Globalization;

namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    private static readonly string[] s_inputTypes =
    [
        "object",
        "Entity",
        "Project",
        "SubProject",
        "Initiative",
        "IReadable",
        "IOwned",
        "Project?",
        "Entity?",
        "Money",
        "Money?",
        "Kind",
        "Kind?",
        "int",
        "int?",
        "long",
        "short",
        "byte",
        "uint",
        "double",
        "decimal",
        "string",
        "string?",
        "IComparable",
        "Func<int>",
        "(int, long)"
    ];

    private static readonly string[] s_arguments =
    [
        "Project",
        "Sub",
        "Initiative",
        "Entity",
        "Readable",
        "Money",
        "Maybe",
        "Kind",
        "Number",
        "Text",
        "Any",
        "null",
        "default",
        "0",
        "1",
        "300",
        "1L",
        "1.5",
        "1m",
        "'a'",
        "\"a\"",
        "Kind.First",
        "(1, 2)",
        "new(1)",
        "() => 1",
        "(byte)1",
        "(Entity)Project",
        "(int?)null",
        "Number > 1 ? Project : Sub",
        "Number > 1 ? 1 : null"
    ];

    // Types that accept the argument. With two or more of them C# has to apply its rules for the better overload.
    private static readonly (string Argument, string[] Types)[] s_contested =
    [
        ("Project", ["object", "Entity", "Project", "IReadable", "IOwned", "Project?", "Entity?"]),
        ("Sub", ["object", "Entity", "Project", "SubProject", "IReadable", "IOwned", "Entity?"]),
        ("Initiative", ["object", "Entity", "Initiative", "IReadable", "Entity?"]),
        ("Money", ["object", "Money", "Money?", "ValueType"]),
        ("Maybe", ["object", "Money?", "ValueType"]),
        ("Kind", ["object", "Kind", "Kind?", "IComparable", "ValueType", "Enum"]),
        ("Number", ["object", "int", "int?", "long", "long?", "double", "decimal", "float", "IComparable"]),
        ("(short)3", ["object", "short", "int", "long", "double", "decimal", "int?", "short?", "IComparable"]),
        ("Text", ["object", "string", "IComparable", "IEnumerable<char>", "string?", "ReadOnlyMemory<char>"]),
        ("null", ["object?", "Entity?", "Project?", "SubProject?", "Initiative?", "string?", "int?", "Money?"]),
        ("default", ["object?", "Entity?", "int", "Money", "string?", "Project?"]),
        ("0", ["object", "int", "long", "byte", "short", "Kind", "double", "uint", "ulong", "int?", "Kind?"]),
        ("1", ["object", "int", "long", "byte", "sbyte", "short", "uint", "ulong", "double", "decimal", "long?"]),
        ("300", ["object", "long", "short", "ushort", "uint", "ulong", "float", "decimal", "byte"]),
        ("'a'", ["object", "char", "int", "long", "ushort", "uint", "double", "string"]),
        ("(1, 2)", ["object", "(int, long)", "(long, int)", "(int, int)", "(object, int)"]),
        ("() => 1", ["Func<int>", "Func<long>", "Func<object>", "Delegate", "object", "Func<int?>"]),
        ("new List<int>()", ["List<int>", "IEnumerable<int>", "IReadOnlyList<int>", "ICollection<int>", "object"]),
        ("new[] { Sub }", ["SubProject[]", "Entity[]", "IEnumerable<Project>", "IReadOnlyList<Entity>", "object"])
    ];

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    public async Task Link_Should_ChooseAsCSharp_When_TheCallIsRandom(int seed, bool isContested)
    {
        var random = new Random(seed);
        var problems = new List<string>();
        for (var i = 0; i < 50; i++)
        {
            // arrange
            var layout = Pick(random, Enum.GetValues<Layout>());
            var (body, overloads) = CreateCall(random, isContested);

            // act
            var observation = await ObserveAsync(layout, body, "string", overloads);

            // assert
            if (await FindProblemAsync(observation, body, overloads) is { } problem)
            {
                problems.Add($"{problem}: {layout} | {string.Join(" ; ", overloads)} | {body} | {observation}");
            }
        }
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static async Task<string?> FindProblemAsync(
        OverloadObservation observation,
        string body,
        string[] overloads)
    {
        if (observation.HasSilentDifference)
        {
            return "silent difference";
        }
        // C# reports a tied method group as CS0411, which has other causes too.
        var tie = body.EndsWith("(Load)", StringComparison.Ordinal) ? "CS0411" : "CS0121";
        var agrees = observation.FoamDiagnostics.Contains("FOAM202", StringComparison.Ordinal)
            ? observation.CSharpErrors.Contains(tie, StringComparison.Ordinal)
            : !observation.CSharpErrors.Contains("CS0121", StringComparison.Ordinal);
        if (!agrees)
        {
            return "FOAM202 and C# disagree";
        }
        if (observation.CSharpErrors != OverloadObservation.None
            || observation.FoamDiagnostics == OverloadObservation.None)
        {
            return null;
        }

        // Foam can reject the argument itself. It then does so with the chosen step alone.
        var index = observation.CSharp.Split('#')[1][0] - '0';
        var alone = await ObserveAsync(Layout.Classes, body, "string", [overloads[index]]);
        return alone.FoamDiagnostics == observation.FoamDiagnostics ? null : "rejected valid call";
    }

    private static (string Body, string[] Overloads) CreateCall(Random random, bool isContested)
    {
        var arity = random.Next(4) == 0 ? 2 : 1;
        var picks = Enumerable.Range(0, arity).Select(_ => Pick(random, s_contested)).ToArray();
        var overloads = new List<string>();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        var size = random.Next(2, 5);
        // A small pool of types can hold fewer overloads than asked for.
        for (var attempt = 0; attempt < 50 && overloads.Count < size; attempt++)
        {
            var types = picks.Select(pick => Pick(random, isContested ? pick.Types : s_inputTypes)).ToArray();
            if (signatures.Add(string.Join(",", types)))
            {
                overloads.Add(
                    string.Join(
                        ", ",
                        types.Select(static (type, i) => $"{type} V{i.ToString(CultureInfo.InvariantCulture)}"))
                        + (random.Next(6) == 0 ? ", int Count = 3" : ""));
            }
        }

        var arguments = picks.Select(pick => isContested ? pick.Argument : Pick(random, s_arguments)).ToArray();
        var rest = string.Concat(arguments.Skip(1).Select(static argument => ", " + argument));
        var call = $"Load({arguments[0]}{rest})";
        var body = random.Next(5) switch
        {
            0 => call,
            1 => $"from a in {call} select a",
            2 when arity == 1 => $"Flow.Ok({arguments[0]}).Then(Load)",
            3 => $"from x in Flow.Ok(({arguments[0]}, 1)) let y = x.Item1 from a in Load(y{rest}) select a",
            _ => $"Flow.Ok({arguments[0]}).Then(x => Load(x{rest}))"
        };
        return (body, [.. overloads]);
    }

    private static T Pick<T>(Random random, T[] values) => values[random.Next(values.Length)];
}
