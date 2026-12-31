using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class HiddenOperationNameTests
{
    private const string Source = """
        using System.Collections.Immutable;
        using System.IO;
        using Foam;
        using static Foam.Flow;
        using static Shop.SExtensions;
        IMPORT
        namespace Shop;

        public sealed record Empty(string Field);
        public abstract record Rules
        {
            INHERITED
        }
        public static partial class S
        {
            [Step] public sealed partial record ParseEmail(string Value)
            {
                private Result<string> Execute() => Value != "" ? Flow.Ok(Value) : Flow.Error(new Empty("email"));
            }
            [Step] public sealed partial record ParsePassword(string Value)
            {
                private Result<string> Execute() => Value != "" ? Flow.Ok(Value) : Flow.Error(new Empty("password"));
            }
            [Step] public sealed partial record Open(string Value)
            {
                private MemoryStream Execute() => new();
            }
        }
        DECLARATIONS
        """;

    private const string Call = "OPERATION(ParseEmail(E), ParsePassword(P))";

    private const string UserStep = """
        public static partial class S
        {
            [Step] public sealed partial record OPERATION(string Order)
            {
                private string Execute() => Order;
            }
        }
        """;

    private const string OneInputStep = """
        public static partial class S
        {
            [Step] public sealed partial record OPERATION(int Order)
            {
                private int Execute() => Order;
            }
        }
        """;

    private const string TwoInputStep = """
        public static partial class S
        {
            [Step] public sealed partial record OPERATION(int First, int Second)
            {
                private int Execute() => First + Second;
            }
        }
        """;

    private const string OkStep = """
        public static partial class S
        {
            [Step] public sealed partial record Ok(string Value)
            {
                private int Execute() => 1;
            }
        }
        """;

    private const string Member = """private static bool OPERATION(string value) => value != "";""";

    private const string Inherited = """protected static bool OPERATION(string value) => value != "";""";

    private const string IfNullExtension = """
        public static class UserExtensions
        {
            public static IStep<int> IfNull(this IStep<string?> source, int n) => Flow.Ok(n);
        }
        """;

    private const string IfNullMember = """
        public static partial class S
        {
            public sealed partial record ParseEmail
            {
                public IStep<int> IfNull(int n) => Flow.Ok(n);
            }
        }
        """;

    private static readonly string[] s_operationNames =
    [
        "Ok",
        "Error",
        "Provide",
        "Using",
        "ForEach",
        "ParallelForEach",
        "WhenAll",
        "Validate",
        "When"
    ];

    // 'Flow.Ok' and 'Flow.Error' take a value of every type, so C# prefers them when the step needs a conversion.
    private static readonly string[] s_conversionOperations = [.. s_operationNames.Except(["Ok", "Error"])];

    // Two compositions that call only STEP first, and two that call another hiding step before it.
    private static readonly string[] s_stepPositions =
    [
        "STEP(E).Then(x => CALL)",
        "from x in STEP(E) from r in CALL select r",
        "from z in OTHER(E) from x in STEP(P) from r in CALL select r",
        "OTHER(E).Then(z => STEP(P).Then(x => CALL))"
    ];

    public static TheoryData<string> OperationNames => [.. s_operationNames];

    // The operation, a call of it, and a composition that returns an 'int' with the call at CALL.
    public static TheoryData<string, string, string> Operations
        => new()
        {
            { "Ok", "Ok(E)", "CALL.Map(value => value.Length)" },
            {
                "Error",
                "Error(new Empty(x))",
                "ParseEmail(E).Then(x => x == \"\" ? CALL : Flow.Ok(x)).Map(value => value.Length)"
            },
            { "Provide", "Provide(ParseEmail(E), P)", "CALL.Map(value => value.Length)" },
            { "Using", "Using(Open(E), stream => ParsePassword(P))", "CALL.Map(value => value.Length)" },
            { "ForEach", "ForEach(new[] { E }, item => ParseEmail(item))", "CALL.Map(value => value.Length)" },
            {
                "ParallelForEach",
                "ParallelForEach(new[] { E }, item => ParseEmail(item))",
                "CALL.Map(value => value.Length)"
            },
            { "WhenAll", Call.Replace("OPERATION", "WhenAll"), "CALL.Map((a, b) => a.Length + b.Length)" },
            { "Validate", Call.Replace("OPERATION", "Validate"), "CALL.Map((a, b) => a.Length + b.Length)" },
            { "When", "When(E == P, Flow.Ok())", "CALL.Map(_ => 1)" }
        };

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Generate_Should_ReportOnlyTheQualifiedCall_When_TheHidingStepHasAsManyInputsAsTheCall(
        string operation,
        string call,
        string body)
    {
        // arrange
        var test = Compile(operation, TwoInputStep + "\n" + Place(body.Replace("CALL", call)));

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Generate_Should_ReportOnlyTheQualifiedCall_When_TheHidingStepHasOneInput(
        string operation,
        string call,
        string body)
    {
        // arrange
        var test = Compile(operation, OneInputStep + "\n" + Place(body.Replace("CALL", call)));
        var expected = SurplusArgument(operation) is { } surplus
            ? Unmatched(operation, call, surplus, "Shop", "Order")
            : RejectedByStep(operation, call, "Shop");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([expected], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task Generate_Should_ReportOnlyTheQualifiedCall_When_AReferencedStepHidesTheOperation(
        string operation,
        string call,
        string body)
    {
        // arrange
        var test = Compile(operation, Place(body.Replace("CALL", call)), EmitLibrary(operation, OneInputStep));
        var expected = SurplusArgument(operation) is { } surplus
            ? Unmatched(operation, call, surplus, "Lib", "order")
            : RejectedByStep(operation, call, "Lib");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([expected], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public void Generate_Should_Build_When_TheCallIsQualifiedNextToTheUserStep(
        string operation,
        string call,
        string body)
    {
        // arrange
        var test = Compile(operation, TwoInputStep + "\n" + Place(body.Replace("CALL", "Flow." + call)));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(Errors(run));
        Assert.DoesNotContain(run.GeneratorDiagnostics, static item => item.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_Build_When_ABareCallTargetsTheUserStep(string operation)
    {
        // arrange
        var test = Compile(operation, UserStep + "\n" + Place("OPERATION(E).Map(o => o.Length)"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public void Generate_Should_NameTheQualifiedCall_When_AMemberHidesTheOperation(
        string operation,
        string call,
        string body)
    {
        // arrange
        // A declared member 'Error' is reserved, so every operation uses an inherited member.
        var test = Compile(operation, Place(body.Replace("CALL", call), baseList: " : Rules"), inherited: Inherited);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([HiddenByMember(operation, call)], Messages(run.GeneratorDiagnostics));
    }

    [Theory]
    [InlineData("Validate", Member, "")]
    [InlineData("Validate", "", ", bool Validate")]
    [InlineData("WhenAll", Member, "")]
    [InlineData("WhenAll", "", ", bool WhenAll")]
    public void Generate_Should_NameTheQualifiedCall_When_ADeclaredMemberOrAnInputHidesTheOperation(
        string operation,
        string member,
        string input)
    {
        // arrange
        var test = Compile(operation, Place($"{Call}.Map((a, b) => a.Length + b.Length)", member, input));

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            [HiddenByMember(operation, Call.Replace("OPERATION", operation))],
            Messages(run.GeneratorDiagnostics));
    }

    // 'Flow' has an operation of each of these names and argument counts, so C# must give each call to the step.
    [Theory]
    [InlineData("Validate", "string First, string Second, int Retries = 0", "Validate(E, P)")]
    [InlineData("Validate", "string First, string Second", "Validate(second: P, first: E)")]
    [InlineData("Validate", "string First, string Second", "Validate(first: E, P)")]
    [InlineData("Validate", "string First, string Second", "Validate(null!, default!)")]
    [InlineData("Validate", "long First, long Second", "Validate(1, 2)")]
    [InlineData("Validate", "Empty First, Empty Second", "Validate(new(E), new(P))")]
    [InlineData("Validate", "object First, object Second", "Validate(ParseEmail(E), P)")]
    [InlineData("Validate", "IStep<string> Child, string Other", "Validate(ParseEmail(E), P)")]
    [InlineData("Validate", "IStep<string> Child, string Other", "Validate(ParseEmail(E).Map(x => x), P)")]
    [InlineData("Validate", "S.ParseEmail First, string Second", "Validate(ParseEmail(E), P)")]
    [InlineData("Validate", "S.ParseEmail First, string Second", "Validate(new S.ParseEmail(E), P)")]
    [InlineData("Validate", "string[] First, ImmutableArray<int> Second", "Validate([E, P], [1])")]
    [InlineData(
        "Validate",
        "string First, System.Func<string, IStep<string>> Second",
        "Validate(E, x => ParseEmail(x))")]
    [InlineData("Using", "string First, string Second", "Using(E, P)")]
    [InlineData("Ok", "int First", "Ok(E.Length)")]
    [InlineData("Validate", "string[] First, string Second", "Validate(([E]), P)")]
    [InlineData("Validate", "string[] First, string Second", "Validate([E]!, P)")]
    [InlineData("Validate", "(string[], int) First, string Second", "Validate(([E], 1), P)")]
    [InlineData("Validate", "(int, string?) First, string Second", "Validate((1, null), P)")]
    [InlineData("Validate", "(int, string?) First, string Second", "Validate((1, default), P)")]
    [InlineData("Validate", "(int, Empty) First, string Second", "Validate((1, new(E)), P)")]
    [InlineData("Validate", "(int, System.Func<string, string>) First, string Second", "Validate((1, x => x), P)")]
    [InlineData("Validate", "System.FormattableString First, string Second", "Validate($\"{E}\", P)")]
    [InlineData("Validate", "System.IFormattable First, string Second", "Validate($\"{E}\", P)")]
    [InlineData("Validate", "System.IFormattable First, string Second", "Validate(($\"{E}\")!, P)")]
    [InlineData("Validate", "(byte, string) First, string Second", "Validate((1, E), P)")]
    [InlineData("Validate", "(System.FormattableString, int) First, string Second", "Validate(($\"{E}\", 1), P)")]
    [InlineData("Validate", "(byte, string)? First, string Second", "Validate((1, E), P)")]
    [InlineData("Validate", "byte First, string Second", "Validate(E switch { \"\" => 1, _ => 2 }, P)")]
    [InlineData(
        "Validate",
        "System.FormattableString First, string Second",
        "Validate(E switch { \"\" => $\"\", _ => $\"{E}\" }, P)")]
    [InlineData(
        "Validate",
        "byte First, string Second",
        "Validate(E switch { \"\" => 1, _ => throw new System.InvalidOperationException() }, P)")]
    public void Generate_Should_Build_When_TheHidingStepTakesTheArguments(string operation, string inputs, string call)
    {
        // arrange
        var test = Compile(operation, Step(inputs) + "\n" + Place(call));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    public static MatrixTheoryData<string, (string Input, string Argument)> UnfitParts
        => new(
            s_operationNames,
            [("(byte, string)", "(1, 2)"), ("(int, int)", "(1, 2, 3)"), ("string", "E switch { \"\" => 1, _ => 2 }")]);

    // The call itself is not valid C#, so only the generated code must be free of errors.
    [Theory]
    [MemberData(nameof(UnfitParts))]
    public async Task Generate_Should_ReportTheQualifiedCall_When_TheHidingStepCannotTakeAPartOfAnArgument(
        string operation,
        (string Input, string Argument) part)
    {
        // arrange
        var call = Fit(operation, $"{operation}({part.Argument}, P)");
        var (local, referenced) = CompileBoth(operation, $"{part.Input} First, string Second", call);

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(await localRun.AnalyzeAsync()));
        Assert.Equal([RejectedByStep(operation, call, "Lib")], Messages(await referencedRun.AnalyzeAsync()));
        Assert.Empty(GeneratedErrors(localRun));
        Assert.Empty(GeneratedErrors(referencedRun));
    }

    public static MatrixTheoryData<string, (string Input, string Argument)> ConvertedParts
        => new(
            s_conversionOperations,
            [
                ("(byte, string)", "(1, E)"),
                ("(byte, string)?", "(1, E)"),
                ("(int, string?)", "(1, null)"),
                ("(System.FormattableString, int)", "($\"{E}\", 1)"),
                ("byte", "E switch { \"\" => 1, _ => 2 }"),
                ("System.IFormattable", "$\"{E}\""),
                ("string[]", "([E])")
            ]);

    [Theory]
    [MemberData(nameof(ConvertedParts))]
    public void Generate_Should_Build_When_TheHidingStepTakesEachPartOfAnArgument(
        string operation,
        (string Input, string Argument) part)
    {
        // arrange
        var (local, referenced) = CompileBoth(
            operation,
            $"{part.Input} First, string Second",
            $"OPERATION({part.Argument}, P)");

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    public static MatrixTheoryData<string, (string Input, string Argument)> MethodsOfAStepCall
        => new(
            s_operationNames,
            [
                ("string", "ParseEmail(E).ToString()"),
                ("string", "ParseEmail(E).ToString().Trim()"),
                ("int", "ParseEmail(E).GetHashCode()"),
                ("string", "Own(E).Text()"),
                ("string", "S.Own(E).Text()"),
                ("string", "Own(E).Map(P)"),
                ("string", "Own(E).Then(x => x)"),
                ("string", "Own(E).Do(P)"),
                ("string", "Own(E).OrElse(P)"),
                ("string", "ParseEmail(E).Tag()"),
                ("string", "ParseEmail(E).Map(x => x).Tag()"),
                ("string", "ParseEmail(E).Map(P)"),
                ("string", "ParseEmail(E).Map(x => x).MapError(P)"),
                ("string", "ParseEmail(E).When(P)"),
                ("string", "ParseEmail(E).Finally(P)")
            ]);

    // Until the factory of the inner step exists, C# does not know what a method call on it returns. The record, its
    // base type and the extensions of the user can also declare the name of a fluent operation.
    [Theory]
    [MemberData(nameof(MethodsOfAStepCall))]
    public void Generate_Should_Build_When_TheHidingStepTakesTheResultOfAMethodOnAStepCall(
        string operation,
        (string Input, string Argument) row)
    {
        // arrange
        const string declarations = """
            public abstract record Named
            {
                public string OrElse(string value) => value;
            }
            public static partial class S
            {
                [Step] public sealed partial record Own(string Value) : Named
                {
                    public System.Func<string, string> Do => value => value;
                    public string Text() => Value;
                    public string Map(string value) => value;
                    public string Then(System.Func<string, string> map) => map(Value);
                    private int Execute() => 1;
                }
            }
            """;
        const string extensions = """
            global using Texts;
            namespace Texts
            {
                public static class TextExtensions
                {
                    public static string Tag<T>(this Foam.IStep<T> step) => "";
                    public static int Tag<T>(this Foam.IStep<T> step, int value) => value;
                    public static string Map(this Foam.IStep<string> step, string value) => value;
                    public static string MapError(this Foam.IStep<string> step, string value) => value;
                    public static string When(this Foam.IStep<string> step, string value) => value;
                    public static string Finally(this Foam.IStep<string> step, string value) => value;
                }
            }
            """;
        var (local, referenced) = CompileBoth(
            operation,
            $"{row.Input} First, string Second",
            Fit(operation, $"OPERATION({row.Argument}, P)"),
            declarations);
        local.Add(extensions, "Extensions.cs");
        referenced.Add(extensions, "Extensions.cs");

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_Build_When_AMemberHidesTheStepInTheArgument(string operation)
    {
        // arrange
        var step = Step(Fit(operation, "string First, string Second"));
        var place = Place(
            Fit(operation, "OPERATION(ParseEmail(E), P)"),
            "private static string ParseEmail(string value) => value; private static int ParseEmail(int value) => value;");
        var local = Compile(operation, step + "\n" + place);
        var referenced = Compile(operation, place, EmitLibrary(operation, step));

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    public static MatrixTheoryData<string, string> CallsNamedLikeAStep
        => new(
            s_operationNames,
            [
                "OPERATION(ParseEmail(1), P)",
                "ParsePassword(P).Then(x => OPERATION(ParseEmail(1), P))",
                "Format(E).Then(ParseEmail => OPERATION(ParseEmail(P), P))",
                "from ParseEmail in Format(E) from r in OPERATION(ParseEmail(P), P) select r"
            ]);

    // C# calls the imported method or the variable, not the step 'ParseEmail'.
    [Theory]
    [MemberData(nameof(CallsNamedLikeAStep))]
    public void Generate_Should_Build_When_AnImportedMethodOrAVariableIsNamedLikeAStep(string operation, string body)
    {
        // arrange
        const string declarations = """
            public static partial class S
            {
                [Step] public sealed partial record Format(string Value)
                {
                    private System.Func<string, string> Execute() => text => text + Value;
                }
            }
            """;
        const string methods = """
            global using static Texts.TextMethods;
            namespace Texts
            {
                public static class TextMethods
                {
                    public static string ParseEmail(int value) => "";
                }
            }
            """;
        var (local, referenced) = CompileBoth(
            operation,
            "string First, string Second",
            Fit(operation, body),
            declarations);
        local.Add(methods, "Methods.cs");
        referenced.Add(methods, "Methods.cs");

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    [Theory]
    [InlineData("Validate")]
    [InlineData("WhenAll")]
    public async Task Generate_Should_ReportOnlyTheQualifiedCall_When_OneArgumentIsABareStepCall(string operation)
    {
        // arrange
        var call = $"{operation}(ParseEmail(E).Map(x => x), ParsePassword(P))";
        var test = Compile(operation, TwoInputStep + "\n" + Place(call + ".Map((a, b) => a.Length + b.Length)"));

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    [Fact]
    public async Task Generate_Should_ReportTheQualifiedCall_When_TwoCallsReadTheSameLambdaVariable()
    {
        // arrange
        var test = Compile(
            "Error",
            OneInputStep
                + "\n"
                + Place(
                    "ParseEmail(E).Then(x => x == \"\" ? OPERATION(new Empty(x)) "
                        + ": x == \"a\" ? OPERATION(new Empty(x)) : Flow.Ok(x)).Map(value => value.Length)"));

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var rejected = RejectedByStep("Error", "Error(new Empty(x))", "Shop");
        Assert.Equal([rejected, rejected], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    // Only a call that comes before a variable can decide its type.
    [Fact]
    public async Task Generate_Should_ReportTheQualifiedCall_When_AnotherHidingStepIsCalledAfterTheVariable()
    {
        // arrange
        var test = Compile(
            "Error",
            OneInputStep
                + "\n"
                + Step("string First, string Second").Replace("OPERATION", "Validate")
                + "\n"
                + Place(
                    "ParseEmail(E).Then(x => x == \"\" ? OPERATION(new Empty(x)) : Flow.Ok(x))"
                        + ".Then(y => Validate(y, P))"));

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([RejectedByStep("Error", "Error(new Empty(x))", "Shop")], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    public static MatrixTheoryData<string, (string Prior, string Input)> ValuesOfAStepRecord
        => new(
            s_conversionOperations,
            [
                ("S.ParseEmail[]", "IStep<string>[]"),
                ("ImmutableArray<S.ParseEmail>", "System.Collections.Generic.IEnumerable<IStep<string>>"),
                ("Bag", "System.Collections.Generic.IEnumerable<IStep<string>>")
            ]);

    // The record of a step gets its step interfaces from the generator.
    [Theory]
    [MemberData(nameof(ValuesOfAStepRecord))]
    public void Generate_Should_Build_When_TheHidingStepTakesValuesOfAStepRecord(
        string operation,
        (string Prior, string Input) row)
    {
        // arrange
        var (local, referenced) = CompileBoth(
            operation,
            $"{row.Input} First, string Second",
            "OPERATION(Prior, P)",
            "public sealed class Bag : System.Collections.Generic.List<S.ParseEmail>;",
            $", {row.Prior} Prior");

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    public static MatrixTheoryData<string, (string Input, string Body)> ValuesOfAnotherHidingStep
        => new(
            s_operationNames,
            [
                ("S.OTHER", "OPERATION(OTHER(E), P)"),
                ("int", "from a in OTHER(E) from r in OPERATION(a, P) select r"),
                ("int", "OTHER(E).Then(a => OPERATION(a, P))"),
                ("int", "OTHER(E).Map(a => a).Then(b => OPERATION(b, P))"),
                ("int", "from a in OTHER(E) from r in OPERATION(a + 1, P) select r"),
                ("S.OTHER[]", "OPERATION(new[] { OTHER(E) }, P)"),
                ("S.OTHER", "OPERATION(E == \"\" ? OTHER(E) : OTHER(P), P)")
            ]);

    // Until the factory of the other step exists, C# gives a call of it to 'Flow', so the types that follow from it
    // are wrong.
    [Theory]
    [MemberData(nameof(ValuesOfAnotherHidingStep))]
    public void Generate_Should_Build_When_TheHidingStepTakesAValueFromAnotherHidingStep(
        string operation,
        (string Input, string Body) row)
    {
        // arrange
        var test = Compile(
            operation,
            OtherStep(operation)
                + "\n"
                + Step(Fit(operation, $"{row.Input} First, string Second"))
                + "\n"
                + Place(Fit(operation, row.Body)));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // The step cannot take the arguments, so only Foam's operation can be meant.
    [Theory]
    [MemberData(nameof(Operations))]
    public void Generate_Should_NameTheMember_When_AMemberAndAStepHideTheOperation(
        string operation,
        string call,
        string body)
    {
        // arrange
        var place = Place(body.Replace("CALL", call), baseList: " : Rules");
        var local = Compile(operation, TwoInputStep + "\n" + place, inherited: Inherited);
        var referenced = Compile(operation, place, EmitLibrary(operation, TwoInputStep), Inherited);

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([HiddenByMember(operation, call)], Messages(localRun.GeneratorDiagnostics));
        Assert.Equal([HiddenByMember(operation, call)], Messages(referencedRun.GeneratorDiagnostics));
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_NameTheFactoryOfTheStep_When_AMemberHidesAStepThatTakesTheArguments(string operation)
    {
        // arrange
        var call = Fit(operation, $"{operation}(E, P)");
        var step = Step(Fit(operation, "string First, string Second"));
        var place = Place(call, baseList: " : Rules");
        var local = Compile(operation, step + "\n" + place, inherited: Inherited);
        var referenced = Compile(operation, place, EmitLibrary(operation, step), Inherited);

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([HiddenByMember(operation, call, "Shop")], Messages(localRun.GeneratorDiagnostics));
        Assert.Equal([HiddenByMember(operation, call, "Lib")], Messages(referencedRun.GeneratorDiagnostics));
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_NameOnlyTheOperation_When_AMemberHidesAStepThatCannotTakeTheVariable(string operation)
    {
        // arrange
        var call = Fit(operation, $"{operation}(x, P)");
        var step = Step(Fit(operation, "int First, string Second"));
        var place = Place($"ParseEmail(E).Then(x => {call})", baseList: " : Rules");
        var local = Compile(operation, step + "\n" + place, inherited: Inherited);
        var referenced = Compile(operation, place, EmitLibrary(operation, step), Inherited);

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([HiddenByMember(operation, call)], Messages(localRun.GeneratorDiagnostics));
        Assert.Equal([HiddenByMember(operation, call)], Messages(referencedRun.GeneratorDiagnostics));
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_Build_When_TheFactoryOfTheStepIsQualifiedNextToTheMember(string operation)
    {
        // arrange
        var call = Fit(operation, $"S.{operation}(E, P)");
        var step = Step(Fit(operation, "string First, string Second"));
        var local = Compile(
            operation,
            step + "\n" + Place("global::Shop." + call, baseList: " : Rules"),
            inherited: Inherited);
        var referenced = Compile(
            operation,
            Place("global::Lib." + call, baseList: " : Rules"),
            EmitLibrary(operation, step),
            Inherited);

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    // C# skips a member that it cannot call or access, and finds the step.
    [Theory]
    [InlineData("public bool Validate => true;")]
    [InlineData("private static bool Validate(string value) => true;")]
    [InlineData("public static class Validate;")]
    public void Generate_Should_Build_When_TheMemberNextToTheStepCannotBeCalled(string member)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Shop.SExtensions;
            namespace Shop;

            public abstract record Rules
            {
                {{member}}
            }
            {{Step("string First, string Second").Replace("OPERATION", "Validate")}}
            {{Place("Validate(E, P)", baseList: " : Rules")}}
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public async Task Generate_Should_ReportOnlyTheQualifiedCall_When_TheStepIsRecursive(string operation)
    {
        // arrange
        var (call, body) = RecursiveCall(operation);
        var test = Compile(
            operation,
            TwoInputStep
                + $$"""

                [Step] public sealed partial record Place(string E, string P, int N)
                {
                    private IStep<string> Execute() => N == 0 ? Flow.Ok(E) : {{body}};
                }
                [Step] public sealed partial record Caller(string E)
                {
                    private IStep<string> Execute() => new Place(E, E, 1);
                }
                """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyTheQualifiedCall_When_TwoStepsCallEachOther()
    {
        // arrange
        var test = Compile(
            "Validate",
            TwoInputStep
                + $$"""

                [Step] public sealed partial record Place(string E, string P, int N)
                {
                    private IStep<string> Execute()
                        => N == 0 ? Flow.Ok(E) : {{Call}}.Then((a, b) => new Other(a, b, N - 1));
                }
                [Step] public sealed partial record Other(string E, string P, int N)
                {
                    private IStep<string> Execute() => N == 0 ? Flow.Ok(E) : new Place(E, P, N - 1);
                }
                """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(
            [RejectedByStep("Validate", Call.Replace("OPERATION", "Validate"), "Shop")],
            Messages(diagnostics));
        Assert.Empty(Errors(run));
    }

    public static MatrixTheoryData<string, string> StepVariables
        => new(
            s_operationNames,
            [
                "ParseEmail(E).Then(x => CALL)",
                "OTHER(E).Then(z => ParseEmail(P)).Then(x => CALL)",
                "from z in OTHER(E) from x in ParseEmail(P) from r in CALL select r"
            ]);

    // The step that C# calls declares the type of the variable, so an earlier call of a hiding step cannot change it.
    [Theory]
    [MemberData(nameof(StepVariables))]
    public async Task Generate_Should_ReportTheQualifiedCall_When_TheStepCannotTakeTheVariableOfAStep(
        string operation,
        string body)
    {
        // arrange
        var call = Fit(operation, $"{operation}(x, P)");
        var (local, referenced) = CompileBoth(
            operation,
            "int First, string Second",
            body.Replace("CALL", call),
            OtherStep(operation));

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(await localRun.AnalyzeAsync()));
        Assert.Equal([RejectedByStep(operation, call, "Lib")], Messages(await referencedRun.AnalyzeAsync()));
        Assert.Empty(GeneratedErrors(localRun));
        Assert.Empty(GeneratedErrors(referencedRun));
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public async Task Generate_Should_ReportTheQualifiedCall_When_TheHidingStepIsImportedTwice(string operation)
    {
        // arrange
        var call = Fit(operation, $"{operation}(x, P)");
        var (local, referenced) = CompileBoth(
            operation,
            "int First, string Second",
            $"ParseEmail(E).Then(x => {call})");
        local.Add("global using static Shop.SExtensions;", "Usings.cs");
        referenced.Add("global using static Lib.SExtensions;", "Usings.cs");

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(await localRun.AnalyzeAsync()));
        Assert.Equal([RejectedByStep(operation, call, "Lib")], Messages(await referencedRun.AnalyzeAsync()));
        Assert.Empty(GeneratedErrors(localRun));
        Assert.Empty(GeneratedErrors(referencedRun));
    }

    // The type of the variable is the type of the step that C# calls, also when the input compilation has another one.
    [Theory]
    [InlineData("int First, string Second", "Ok(E).Then(x => Validate(x, P))")]
    [InlineData("int First, string Second", "Ok(E).Map(x => x).Then(y => Validate(y, P))")]
    [InlineData("long First, string Second", "Ok(E).Then(x => Validate(x, P))")]
    [InlineData("int? First, string Second", "Ok(E).Then(x => Validate(x, P))")]
    [InlineData("object First, string Second", "Ok(E).Then(x => Validate(x, P))")]
    [InlineData("Code First, string Second", "Ok(E).Then(x => Validate(x, P))")]
    [InlineData("Code First, string Second", "ParseEmail(E).Then(x => Validate(x, P))")]
    [InlineData("System.IComparable First, string Second", "ParseEmail(E).Then(x => Validate(x, P))")]
    public void Generate_Should_Build_When_TheHidingStepTakesTheVariableOfAStep(string inputs, string body)
    {
        // arrange
        const string code = """
            public readonly record struct Code
            {
                public static implicit operator Code(int value) => new();
                public static implicit operator Code(string value) => new();
            }
            """;
        var test = Compile("Validate", code + "\n" + OkStep + "\n" + Step(inputs) + "\n" + Place(body));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_Should_NotBlameTheStep_When_AGenericStepPassesTheValueOfAnotherHidingStep(
        bool isReferenced)
    {
        // arrange
        const string echo = """
            public static partial class S
            {
                [Step] public sealed partial record Echo<T>(T Value)
                {
                    private T Execute() => Value;
                }
            }
            """;
        var test = Compile(
            "Validate",
            OkStep
                + "\n"
                + (isReferenced ? "" : echo + "\n")
                + Step("int First, string Second")
                + "\n"
                + Place("Ok(E).Then(a => Echo(a)).Then(b => Validate(b, P))"),
            isReferenced ? EmitLibrary("Validate", echo) : null);

        // act
        var messages = Messages(await test.Run(allowAuthoredErrors: true).AnalyzeAsync());

        // assert
        Assert.DoesNotContain(messages, static message => message.Contains("cannot take these arguments"));
    }

    [Fact]
    public void Generate_Should_Build_When_AGenericStepOfTheSameNameTakesTheVariable()
    {
        // arrange
        var test = Compile(
            "Validate",
            Step("int First, string Second")
                + """

                public static partial class S
                {
                    [Step] public sealed partial record OPERATION<T>(T First, string Second)
                    {
                        private int Execute() => 2;
                    }
                }
                """
                + "\n"
                + Place("ParseEmail(E).Then(x => Validate<string>(x, P))"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    public static MatrixTheoryData<string, string> PatternVariables
        => new(
            s_operationNames,
            [
                "OTHER(E).Then(a => a switch { var b => OPERATION(b, P) })",
                "OTHER(E).Then(a => (a + 1) switch { 0 => OPERATION(a, P), var b => OPERATION(b, P) })",
                "OTHER(E).Then(a => a is var b ? OPERATION(b, P) : OPERATION(a, P))",
                "OTHER(E).Then(a => (a, E) switch { var (b, _) => OPERATION(b, P) })",
                "OTHER(E).Then(a => a switch { { } b => OPERATION(b, P) })",
                "from a in OTHER(E) from r in a switch { var b => OPERATION(b, P) } select r"
            ]);

    // The variable gets its type from the value that the pattern reads.
    [Theory]
    [MemberData(nameof(PatternVariables))]
    public async Task Generate_Should_NotBlameTheStep_When_APatternVariableComesFromAnotherHidingStep(
        string operation,
        string body)
    {
        // arrange
        var (local, referenced) = CompileBoth(
            operation,
            "int First, string Second",
            Fit(operation, body),
            OtherStep(operation));

        // act
        var localMessages = Messages(await local.Run(allowAuthoredErrors: true).AnalyzeAsync());
        var referencedMessages = Messages(await referenced.Run(allowAuthoredErrors: true).AnalyzeAsync());

        // assert
        Assert.DoesNotContain(localMessages, static message => message.Contains("cannot take these arguments"));
        Assert.DoesNotContain(referencedMessages, static message => message.Contains("cannot take these arguments"));
    }

    // The pattern writes the type of the variable, so an earlier call of a hiding step cannot change it.
    [Theory]
    [MemberData(nameof(OperationNames))]
    public async Task Generate_Should_ReportTheQualifiedCall_When_APatternWritesTheTypeOfTheVariable(string operation)
    {
        // arrange
        var call = Fit(operation, $"{operation}(x, P)");
        var (local, referenced) = CompileBoth(
            operation,
            "int First, string Second",
            $"OTHER(E).Then(z => (object)z switch {{ string x => {call}, _ => Flow.Ok(1) }})",
            OtherStep(operation));

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal([RejectedByStep(operation, call, "Shop")], Messages(await localRun.AnalyzeAsync()));
        Assert.Equal([RejectedByStep(operation, call, "Lib")], Messages(await referencedRun.AnalyzeAsync()));
        Assert.Empty(GeneratedErrors(localRun));
        Assert.Empty(GeneratedErrors(referencedRun));
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_Build_When_ALambdaIsWrittenBeforeTheCallThatTypesItsParameter(string operation)
    {
        // arrange
        var (local, referenced) = CompileBoth(
            operation,
            "System.IO.MemoryStream First, string Second",
            Fit(operation, "Flow.Using(body: stream => OPERATION(stream, P), acquire: OTHER(E))"),
            """
            public static partial class S
            {
                [Step] public sealed partial record OTHER(string Value)
                {
                    private MemoryStream Execute() => new();
                }
            }
            """);

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    public static MatrixTheoryData<string, string, (string Input, string Argument)> UninferredArguments
        => new(
            s_operationNames,
            [
                "ParseEmail(E).Then(x => CALL)",
                "from z in OTHER(E) from x in ParseEmail(P) from r in CALL select r",
                "OTHER(E).Then(z => ParseEmail(P).Then(x => CALL))"
            ],
            [
                ("string", "Helper.Same(x)"),
                ("int", "Helper.Same(x.Length)"),
                (
                    "System.Collections.Generic.KeyValuePair<string, int>",
                    "System.Collections.Generic.KeyValuePair.Create(x, 1)"),
                ("(string, int)", "(Helper.Same(x), 1)")
            ]);

    // Until the factory of 'ParseEmail' exists, C# cannot infer the type argument of a generic method that takes 'x'.
    [Theory]
    [MemberData(nameof(UninferredArguments))]
    public void Generate_Should_Build_When_TheHidingStepTakesTheResultOfAGenericMethod(
        string operation,
        string body,
        (string Input, string Argument) row)
    {
        // arrange
        var (local, referenced) = CompileBoth(
            operation,
            $"{row.Input} First, string Second",
            body.Replace("CALL", Fit(operation, $"OPERATION({row.Argument}, P)")),
            OtherStep(operation) + "\npublic static class Helper { public static T Same<T>(T value) => value; }");

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    public static MatrixTheoryData<string, string, (string Input, string Step, string Argument)> MisinferredArguments
        => new(
            s_operationNames,
            s_stepPositions,
            [
                ("System.Collections.Generic.List<long>", "Count", "Helper.List(x, 1)"),
                ("long[]", "Count", "Helper.Array(x, 1)"),
                ("System.Collections.Generic.List<object>", "Box", "Helper.List(x, E)"),
                ("System.Collections.Generic.List<long>", "Count", "Helper.Child(new S.Count(E + x), 1)"),
                ("string", "Count", "Helper.Overloaded(new S.Count(E + x))"),
                ("System.Collections.Generic.List<long>", "Count", "Helper.Children(new Bag(E + x), 1)"),
                ("System.Collections.Generic.List<long>", "Count", "Helper.Children(new Bag[] { new(E + x) }[0], 1)"),
                (
                    "System.Collections.Generic.List<long>",
                    "Count",
                    "Helper.Nested(new System.Collections.Generic.List<Bag> { new(E + x) }, 1)"),
                ("string", "Count", "Helper.OverloadedChildren(new Bag(E + x))")
            ]);

    public static MatrixTheoryData<string, string, (string Input, string Step, string Argument)> ValuesOfABag
        => new(
            s_conversionOperations,
            s_stepPositions,
            [
                ("System.Collections.Generic.IEnumerable<IStep<long>>[]", "Count", "new Bag[] { new(E + x) }"),
                (
                    "System.Collections.Generic.IEnumerable<System.Collections.Generic.IEnumerable<IStep<long>>>",
                    "Count",
                    "new System.Collections.Generic.List<Bag> { new(E + x) }")
            ]);

    // Until the generator ran, 'x' has no type and 'Count' is no 'IStep<long>', so C# picks a type from the rest.
    // 'Bag' names 'Count' only through its base class.
    [Theory]
    [MemberData(nameof(MisinferredArguments))]
    [MemberData(nameof(ValuesOfABag))]
    public void Generate_Should_Build_When_CSharpInfersAnotherTypeBeforeTheStepsAreGenerated(
        string operation,
        string body,
        (string Input, string Step, string Argument) row)
    {
        // arrange
        const string declarations = """
            public static partial class S
            {
                [Step] public sealed partial record Count(string Value)
                {
                    private long Execute() => 1;
                }
                [Step] public sealed partial record Box(string Value)
                {
                    private object Execute() => Value;
                }
            }
            public sealed class Bag : System.Collections.Generic.List<S.Count>
            {
                public Bag(string value) => Add(new S.Count(value));
            }
            public static class Helper
            {
                public static System.Collections.Generic.List<T> List<T>(T first, T second) => [first, second];
                public static T[] Array<T>(params T[] items) => items;
                public static System.Collections.Generic.List<T> Child<T>(IStep<T> child, T value) => [value];
                public static int Overloaded(object value) => 1;
                public static string Overloaded(IStep<long> child) => "";
                public static System.Collections.Generic.List<T> Children<T>(
                    System.Collections.Generic.IEnumerable<IStep<T>> children,
                    T value) => [value];
                public static System.Collections.Generic.List<T> Nested<T>(
                    System.Collections.Generic.IEnumerable<System.Collections.Generic.IEnumerable<IStep<T>>> children,
                    T value) => [value];
                public static int OverloadedChildren(object value) => 1;
                public static string OverloadedChildren(
                    System.Collections.Generic.IEnumerable<IStep<long>> children) => "";
            }
            """;
        var (local, referenced) = CompileBoth(
            operation,
            $"{row.Input} First, string Second",
            body.Replace("STEP", row.Step).Replace("CALL", Fit(operation, $"OPERATION({row.Argument}, P)")),
            OtherStep(operation) + "\n" + declarations);

        // act
        var localRun = local.Run();
        var referencedRun = referenced.Run();

        // assert
        localRun.AssertValid();
        referencedRun.AssertValid();
    }

    // The type of 'new S.ParseEmail(E)' is known, although the record has no step interface yet.
    // 'Ok' and 'Error' also report FOAM205, because they would return the step as a value.
    [Theory]
    [MemberData(nameof(OperationNames))]
    public async Task Generate_Should_ReportTheQualifiedCall_When_TheStepCannotTakeANewStepRecord(string operation)
    {
        // arrange
        var call = Fit(operation, $"{operation}(new S.ParseEmail(E), P)");
        var (local, referenced) = CompileBoth(operation, "int First, string Second", call);

        // act
        var localRun = local.Run(allowAuthoredErrors: true);
        var referencedRun = referenced.Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(RejectedByStep(operation, call, "Shop"), Messages(await localRun.AnalyzeAsync()));
        Assert.Contains(RejectedByStep(operation, call, "Lib"), Messages(await referencedRun.AnalyzeAsync()));
        Assert.Empty(GeneratedErrors(localRun));
        Assert.Empty(GeneratedErrors(referencedRun));
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_Build_When_TheReferencedStepTakesAValueFromAnotherHidingStep(string operation)
    {
        // arrange
        var test = Compile(
            operation,
            OtherStep(operation)
                + "\n"
                + Place(Fit(operation, "from a in OTHER(E) from r in OPERATION(a, P) select r")),
            EmitLibrary(operation, Step(Fit(operation, "int First, string Second"))));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_Build_When_ABareCallOfTheUserStepStandsNextToTheQualifiedCall()
    {
        // arrange
        var test = Compile(
            "Validate",
            UserStep
                + "\n"
                + Place(
                    "from a in OPERATION(E) from b in Flow.OPERATION(ParseEmail(a), ParsePassword(P)) select a.Length"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public async Task Generate_Should_ReportTheQualifiedCall_When_AStepCallsTheOperationOfItsOwnName()
    {
        // arrange
        var test = Compile(
            "Validate",
            $$"""
            public static partial class S
            {
                [Step] public sealed partial record OPERATION(string E, string P)
                {
                    private IStep<(string, string)> Execute() => {{Call}};
                }
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(
            [
                "FOAM201: 'Shop.S.Validate' cannot compose 'Validate(ParseEmail(E), ParsePassword(P))'. "
                    + "The step 'Shop.S.Validate' hides 'Flow.Validate' and cannot take these arguments. "
                    + "Write 'Flow.Validate(...)' for Foam's operation, or pass arguments that 'Shop.S.Validate' accepts."
                    + DiagnosticMessages.Docs("FOAM201")
            ],
            Messages(diagnostics));
    }

    [Fact]
    public void Generate_Should_Build_When_AGenericHidingStepTakesTheArguments()
    {
        // arrange
        var test = Compile(
            "Validate",
            """
            public static partial class S
            {
                [Step] public sealed partial record OPERATION<T>(T First, T Second)
                {
                    private int Execute() => 1;
                }
            }
            """
                + "\n"
                + Place("Validate(E, P)"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Validate")]
    [InlineData("WhenAll")]
    public void Generate_Should_Build_When_TheCallIsQualifiedInsideAStepOfThatName(string operation)
    {
        // arrange
        var test = Compile(
            operation,
            $$"""
            [Step] public sealed partial record OPERATION(string E, string P)
            {
                private IStep<int> Execute() => Flow.{{Call}}.Map((a, b) => a.Length + b.Length);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Validate")]
    [InlineData("WhenAll")]
    public void Generate_Should_Build_When_TheCallIsQualifiedNextToTheMember(string operation)
    {
        // arrange
        var test = Compile(operation, Place($"Flow.{Call}.Map((a, b) => a.Length + b.Length)", Member));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [MemberData(nameof(OperationNames))]
    public void Generate_Should_Build_When_ABareCallTargetsTheReferencedStep(string operation)
    {
        // arrange
        var test = Compile(operation, Place("OPERATION(E).Map(o => o.Length)"), EmitLibrary(operation, UserStep));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Validate")]
    [InlineData("WhenAll")]
    public void Generate_Should_Build_When_TheCallIsQualifiedNextToTheReferencedStep(string operation)
    {
        // arrange
        var test = Compile(
            operation,
            Place($"Flow.{Call}.Map((a, b) => a.Length + b.Length)"),
            EmitLibrary(operation, OneInputStep));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheArgumentAdvice_When_TheStepHidesNoOperation()
    {
        // arrange
        var test = Compile("Read", UserStep + "\n" + Place("OPERATION(E, 5)"));

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            [
                "FOAM204: 'Read(E, 5)' cannot bind argument '5'. 'Shop.S.Read' accepts 'Order'. "
                    + "Match that argument to the declared input list."
                    + DiagnosticMessages.Docs("FOAM204")
            ],
            Messages(run.GeneratorDiagnostics)
                .Where(static message => message.StartsWith("FOAM204", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_UseTheUserFactory_When_ThePreviousBranchUsesFlowOk(bool imported)
    {
        // arrange
        const string body =
            "from text in E == P ? Flow.Ok(ParseEmail(E)) : ParsePassword(P) "
            + "from length in Ok(text) select length.Length";
        var test = imported
            ? Compile("Ok", Place(body), EmitLibrary("Ok", UserStep))
            : Compile("Ok", UserStep + "\n" + Place(body));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Ok<string, Never>", "Ok", ", bool Ok", "")]
    [InlineData("Ok<string, Never>", "Ok(E)", "", Inherited)]
    [InlineData("Flow.Ok", "Ok(E)", "", Inherited)]
    [InlineData("Ok<string, Never>", "Rules.Ok(E)", "", Inherited)]
    public void Generate_Should_KeepOtherNamesInTheCondition_When_AnArmRunsThroughOk(
        string target,
        string condition,
        string input,
        string inherited)
    {
        // arrange
        var test = Compile(
            "Ok",
            Place(
                $"({condition} ? {target}(ParseEmail(E)) : ParsePassword(P)).Map(value => value.Length)",
                input: input,
                baseList: inherited.Length > 0 ? " : Rules" : ""),
            inherited: inherited);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_LeaveTheCallAmbiguous_When_BothRunnableOkFactoriesAreImported(bool imported)
    {
        // arrange
        const string step = """
            public static partial class S
            {
                [Step] public sealed partial record OPERATION<T, TKind>(IRunnable<T, TKind> Next)
                {
                    private T Execute() => default!;
                }
            }
            """;
        var place = Place("(E == P ? Ok<string, Never>(ParseEmail(E)) : ParsePassword(P)).Map(value => value.Length)");
        var test = imported ? Compile("Ok", place, EmitLibrary("Ok", step)) : Compile("Ok", step + "\n" + place);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(Errors(run), static diagnostic => diagnostic.Id == "CS0121");
    }

    [Theory]
    [InlineData("Flow.Ok<string?>(E).IfNull(1)", IfNullExtension, true)]
    [InlineData("ParseEmail(E).IfNull(1)", IfNullExtension)]
    [InlineData("new S.ParseEmail(E).IfNull(1)", IfNullMember, true)]
    [InlineData("ParseEmail(E).IfNull(1)", IfNullMember)]
    [InlineData(
        "ParseEmail(E).IfNull(1)",
        """
            public static class UserExtensions
            {
                public static IStep<int> IfNull(this S.ParseEmail source, int n) => Flow.Ok(n);
            }
            """)]
    [InlineData(
        "ParseEmail(E).IfNull(1).Map(value => value.Length)",
        """
            public static partial class S
            {
                [Step] public sealed partial record IfNull<T>(IStep<T> Next, int Count)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            """)]
    public async Task Generate_Should_NotReportTheFrameworkDiagnostic_When_IfNullBindsToAUserMethod(
        string body,
        string declaration,
        bool boundBeforeGeneration = false)
    {
        // arrange
        var test = Compile("IfNull", declaration + "\n" + Place(body));

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var diagnostics = await run.AnalyzeAsync();
        string[] expected = boundBeforeGeneration ? ["FOAM201", "FOAM206", "FOAM212"] : ["FOAM201", "FOAM206"];
        Assert.Equal(expected, diagnostics.Select(static diagnostic => diagnostic.Id).Order());
        Assert.Empty(Errors(run));
    }

    private static CompilationTest Compile(
        string operation,
        string declarations,
        MetadataReference? reference = null,
        string inherited = "")
        => new(
            Source
                .Replace("IMPORT", reference is null ? "" : "using static Lib.SExtensions;")
                .Replace("INHERITED", inherited)
                .Replace("DECLARATIONS", declarations)
                .Replace("OPERATION", operation)
                .Replace("OTHER", OtherName(operation)),
            reference: reference);

    // The hiding step in the project of the composition, and the same step in a referenced project.
    private static (CompilationTest Local, CompilationTest Referenced) CompileBoth(
        string operation,
        string inputs,
        string body,
        string declarations = "",
        string input = "")
    {
        var step = Step(Fit(operation, inputs));
        var place = declarations + "\n" + Place(body, input: input);
        return (Compile(operation, step + "\n" + place), Compile(operation, place, EmitLibrary(operation, step)));
    }

    // 'Flow.Ok' and 'Flow.Error' take one argument. Every other operation takes two.
    private static string Fit(string operation, string code)
        => operation is "Ok" or "Error" ? code.Replace(", string Second", "").Replace(", P)", ")") : code;

    // A second step with the name of an operation.
    private static string OtherName(string operation) => operation == "Ok" ? "Error" : "Ok";

    private static string OtherStep(string operation) => OkStep.Replace("Ok(", OtherName(operation) + "(");

    private static MetadataReference EmitLibrary(string operation, string step) => new CompilationTest(
            $$"""
            using Foam;
            namespace Lib;

            {{step.Replace("OPERATION", operation)}}
            """,
            "Lib").Run().EmitReference();

    private static string Place(string body, string member = "", string input = "", string baseList = "")
        => $$"""
            [Step] public sealed partial record Place(string E, string P{{input}}){{baseList}}
            {
                {{member}}
                private IStep<int> Execute() => {{body}};
            }
            """;

    // The call that the step with two inputs cannot take, and a body that also calls 'Place' again.
    private static (string Call, string Body) RecursiveCall(string operation)
    {
        const string next = "new Place(E, P, N - 1)";
        var call = Operations.Single(row => row.Data.Item1 == operation).Data.Item2;
        return operation switch
        {
            "Error" => (call, $"ParseEmail(E).Then(x => x == \"\" ? {call} : Flow.Ok(x)).Then(a => {next})"),
            "WhenAll" or "Validate" => (call, $"{call}.Then((a, b) => {next})"),
            _ => (call, $"{call}.Then(a => {next})")
        };
    }

    // The argument of the call that a step with one input has no input for.
    private static string? SurplusArgument(string operation)
        => operation switch
        {
            "Ok" or "Error" => null,
            "Provide" => "P",
            "Using" => "stream => ParsePassword(P)",
            "ForEach" or "ParallelForEach" => "item => ParseEmail(item)",
            "When" => "Flow.Ok()",
            _ => "ParsePassword(P)"
        };

    private static string Step(string inputs)
    {
        var execute = inputs.StartsWith("IStep<string> Child", StringComparison.Ordinal)
            ? "private IStep<int> Execute() => Child.Map(value => value.Length);"
            : "private int Execute() => 1;";
        return $$"""
            public static partial class S
            {
                [Step] public sealed partial record OPERATION({{inputs}})
                {
                    {{execute}}
                }
            }
            """;
    }

    private static string RejectedByStep(string operation, string call, string ns)
        => $"FOAM201: 'Shop.Place' cannot compose '{call}'. "
        + $"The step '{ns}.S.{operation}' hides 'Flow.{operation}' and cannot take these arguments. "
        + $"Write 'Flow.{operation}(...)' for Foam's operation, or pass arguments that '{ns}.S.{operation}' accepts."
        + DiagnosticMessages.Docs("FOAM201");

    private static string Unmatched(string operation, string call, string argument, string ns, string input)
        => $"FOAM204: '{call}' cannot bind argument '{argument}'. '{ns}.S.{operation}' accepts '{input}'. "
        + $"Match that argument to the declared input list, or write 'Flow.{operation}(...)' for Foam's operation."
        + DiagnosticMessages.Docs("FOAM204");

    // The namespace of a step that the member hides too and that can take the arguments.
    private static string HiddenByMember(string operation, string call, string? ns = null)
        => $"FOAM201: 'Shop.Place' cannot compose '{call}'. "
        + $"C# finds the member '{operation}' of 'Shop.Place' before 'Flow.{operation}'. "
        + (
            ns is null
                ? $"Write 'Flow.{operation}(...)'."
                : $"Write 'Flow.{operation}(...)' for Foam's operation, "
                    + $"or 'global::{ns}.S.{operation}(...)' for the step '{ns}.S.{operation}'.")
        + DiagnosticMessages.Docs("FOAM201");

    private static string[] Messages(IEnumerable<Diagnostic> diagnostics)
        => [.. diagnostics.Select(static item => $"{item.Id}: {item.GetMessage()}").Order(StringComparer.Ordinal)];

    private static IEnumerable<Diagnostic> GeneratedErrors(RunResult run)
        => Errors(run).Where(static item => item.Location.SourceTree?.FilePath != "Steps.cs");

    private static IEnumerable<Diagnostic> Errors(RunResult run)
        => run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static item => item.Severity == DiagnosticSeverity.Error);
}
