using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The value of an earlier step has no type until the factories exist. The factory of a referenced step exists already, so
/// C# binds its call without that value and can infer another type argument than it does in the end. Each case runs with
/// the generic steps in the same project and in a referenced one.
/// </summary>
public sealed class GenericStepInferenceTests
{
    private const string Checks = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;

        namespace Checks;

        public interface IAnimal;
        public class Animal : IAnimal;
        public class Dog : Animal;

        public sealed record NotADog;
        public static partial class S
        {
            [Step] public sealed partial record CheckDog([Ensures<Dog>] Dog Dog)
            {
                private static bool IsDog([Proves<Dog>] Dog dog) => true;
                private IStep<Unit> Execute() => IsDog(Dog) ? Ok() : Error(new NotADog());
            }
            [Step] public readonly partial record struct NeedDog([Requires<Dog>] Dog Dog) { private string Execute() => ""; }
            [Step] public readonly partial record struct NeedAnimal([Requires<Animal>] Animal Animal)
            {
                private string Execute() => "";
            }
            [Step] public readonly partial record struct NeedInt([Requires<int>] int Value) { private string Execute() => ""; }
            [Step] public readonly partial record struct NeedLong([Requires<long>] long Value) { private string Execute() => ""; }
            [Step] public readonly partial record struct Known<T>([Proves(nameof(T))] T Value) { private void Execute() { } }
            [Step] public readonly partial record struct Pair<T>([Proves(nameof(T))] T A, T B) { private void Execute() { } }
            [Step] public readonly partial record struct PairNeed<T>([Requires(nameof(T))] T A, T B)
            {
                private string Execute() => "";
            }
            [Step] public readonly partial record struct PlainPair<T>(T A, T B) { private void Execute() { } }
            [Step] public readonly partial record struct PairAnswer<T>([Proves(nameof(T), When = true)] T A, T B)
            {
                private bool Execute() => true;
            }
            [Step] public readonly partial record struct MakePair<T>(T A, T B)
            {
                [return: Proves(nameof(T))] private T Execute() => A;
            }
            [Step] public readonly partial record struct Two<TA, TB>([Proves(nameof(TA))] TA A, TB B, TA C)
            {
                private void Execute() { }
            }
            [Step] public readonly partial record struct Many<T>([Proves(nameof(T))] T A, List<T> B)
            {
                private void Execute() { }
            }
            [Step] public sealed partial record GuardPair<T, P>(IStep<T> Next, [Requires(nameof(P))] P A, P B)
            {
                private IStep<T> Execute() => Next;
            }
            [Step] public sealed partial record PlainGuard<T, P>(IStep<T> Next, P A, P B)
            {
                private IStep<T> Execute() => Next;
            }
            [Step] public sealed partial record Choose<T>(IStep<T> Next, T A, T B) { private IStep<T> Execute() => Next; }
            [Step] public sealed partial record Keep<T>(IStep<T> Next) { private IStep<T> Execute() => Next; }
        }
        """;

    private const string Caller = """
        #nullable enable
        using System.Collections.Generic;
        using Foam;
        using Checks;
        using static Foam.Flow;
        using static Checks.SExtensions;
        using static App.SExtensions;
        using static App.Helpers;

        namespace App;

        public static class Helpers { public static T First<T>(T first, T second) => first; }
        public static partial class S
        {
            [Step] public readonly partial record struct GetAnimal(int Id) { private Animal Execute() => new Dog(); }
            [Step] public readonly partial record struct GetDog(int Id) { private Dog Execute() => new Dog(); }
            [Step] public readonly partial record struct GetFace(int Id) { private IAnimal Execute() => new Dog(); }
            [Step] public readonly partial record struct GetLong(int Id) { private long Execute() => Id; }
            [Step] public readonly partial record struct GetInt(int Id) { private int Execute() => Id; }
            [Step] public readonly partial record struct FindInt(int Id) { private int? Execute() => Id; }
            [Step] public readonly partial record struct FindDog(int Id) { private Dog? Execute() => null; }
            [Step] public readonly partial record struct GetTuple(int Id)
            {
                private (Dog, int) Execute() => (new Dog(), Id);
            }
            [Step] public readonly partial record struct GetDogs(int Id) { private List<Dog> Execute() => []; }
            [Step] public readonly partial record struct GetAnimals(int Id) { private List<Animal> Execute() => []; }
        }

        """;

    private static readonly Lazy<MetadataReference> s_checks = new(static () =>
        new CompilationTest(Checks, "Checks").Run().EmitReference()
    );

    // C# infers the type of the earlier value 'x' in the end. Before generation it infers the type of the other argument.
    // Only the author can say which one is meant.
    [Theory]
    [InlineData(
        "PlainPair(d, x)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Then(d => PlainPair(d, x).Then(Ok(\"\"))))",
        "FOAM206")]
    [InlineData("Pair(d, x)", "GetAnimal(1).Then(x => Ok(new Dog()).Then(d => Pair(d, x).Then(NeedDog(d))))")]
    [InlineData("Pair(d, x)", "GetAnimal(1).Then(x => Ok(new Dog()).Do(d => Pair(d, x)).Then(d => NeedDog(d)))")]
    [InlineData(
        "Pair(b: x, a: d)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Then(d => Pair(b: x, a: d).Then(NeedDog(d))))")]
    [InlineData(
        "PairNeed(d, x)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Do(d => CheckDog(d)).Then(d => PairNeed(d, x)))",
        "FOAM206, FOAM407")]
    [InlineData("MakePair(new Dog(), x)", "GetAnimal(1).Then(x => MakePair(new Dog(), x).Then(d => NeedDog(d)))")]
    [InlineData(
        "GuardPair(Ok(\"\"), d, x)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Do(d => CheckDog(d)).Then(d => GuardPair(Ok(\"\"), d, x)))",
        "FOAM206, FOAM407",
        "FOAM206, FOAM407")]
    [InlineData(
        "Ok(\"\").GuardPair(d, x)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Do(d => CheckDog(d)).Then(d => Ok(\"\").GuardPair(d, x)))",
        "FOAM206, FOAM407")]
    [InlineData(
        "NeedDog(d).GuardPair(d, x)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Do(d => CheckDog(d)).Then(d => NeedDog(d).GuardPair(d, x)))",
        "FOAM206, FOAM407")]
    [InlineData(
        "NeedDog(d).GuardPair(d, x)",
        "from x in GetAnimal(1) let d = new Dog() where CheckDog(d) from r in NeedDog(d).GuardPair(d, x) select r",
        "FOAM206, FOAM407",
        "FOAM407")]
    [InlineData(
        "PairNeed(d, x)",
        "GetAnimal(1).Then(x => Ok(new Dog()).Do(d => CheckDog(d)).Then(d => Keep(PairNeed(d, x))))",
        "FOAM206, FOAM407")]
    [InlineData("Pair(Pet, x)", "GetFace(1).Then(x => Pair(Pet, x).Then(NeedDog(Pet)))")]
    [InlineData("Pair(Id, x)", "GetLong(1).Then(x => Pair(Id, x).Then(NeedInt(Id)))")]
    [InlineData("Pair(Id, x)", "FindInt(1).Then(x => Pair(Id, x).Then(NeedInt(Id)))")]
    [InlineData("Two(Pet, 1, x)", "GetAnimal(1).Then(x => Two(Pet, 1, x).Then(NeedDog(Pet)))")]
    [InlineData(
        "PairAnswer(Pet, x)",
        "GetAnimal(1).Then(x => PairAnswer(Pet, x).Then(a => a ? (IStep<string>)NeedDog(Pet) : Ok(\"\")))")]
    [InlineData("Pair(Pet, First(Pet, x))", "GetAnimal(1).Then(x => Pair(Pet, First(Pet, x)).Then(NeedDog(Pet)))")]
    [InlineData("Many(Pet, x)", "GetAnimals(1).Then(x => Many(Pet, x).Then(NeedDog(Pet)))")]
    [InlineData("Pair(Pet, x)", "from x in GetAnimal(1) where Pair(Pet, x) from r in NeedDog(Pet) select r")]
    [InlineData(
        "Pair(Pet, x)",
        "GetAnimal(1).Then(x => Using(GetInt(1), _ => Ok(\"\"), _ => Pair(Pet, x)))",
        "FOAM206, FOAM407")]
    [InlineData("PlainGuard(Ok(\"\"), Pet, x)", "GetAnimal(1).Then(x => PlainGuard(Ok(\"\"), Pet, x))", "FOAM206")]
    [InlineData("Ok(\"\").PlainGuard(Pet, x)", "GetAnimal(1).Then(x => Ok(\"\").PlainGuard(Pet, x))", "FOAM206")]
    public void Generate_Should_AskForTheTypeArgument_When_AnEarlierValueChangesIt(
        string call,
        string plan,
        string local = "FOAM206, FOAM401, FOAM407",
        string referenced = "FOAM206")
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var result = Run(plan, isReferenced);

            // assert
            var expected = isReferenced ? referenced : local;
            Assert.Equal(expected, Ids(result));
            Assert.Empty(GeneratedErrors(result));
            if (expected == "FOAM407")
            {
                var issue = Assert.Single(result.GeneratorDiagnostics);
                Assert.StartsWith($"'{call}' leaves the condition 'P' of 'GuardPair' open.", issue.GetMessage());
            }
            else
            {
                var issue = Assert.Single(result.GeneratorDiagnostics, static issue => issue.Id == "FOAM206");
                Assert.StartsWith(
                    $"Foam cannot infer the type arguments for '{call}' in 'App.Run'.",
                    issue.GetMessage());
                // Nothing can switch off the error that keeps the condition of the guess out of a build.
                Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, issue.Descriptor.CustomTags);
            }
        }
    }

    // The earlier value converts to the type that C# infers without it. Foam does not count the condition of a step in the
    // same project here.
    [Theory]
    [InlineData("PlainPair<Dog>", "GetDog(1).Then(x => PlainPair(Pet, x).Then(Ok(\"\")))", "")]
    [InlineData("PlainPair<Animal>", "GetDog(1).Then(x => PlainPair(Any, x).Then(Ok(\"\")))", "")]
    [InlineData("PlainPair<long>", "GetInt(1).Then(x => PlainPair(5L, x).Then(Ok(\"\")))", "")]
    [InlineData(
        "PlainPair<Dog>",
        "GetDogs(1).Then(all => ForEach(all, x => PlainPair(Pet, x))).Then(_ => Ok(\"\"))",
        "")]
    [InlineData(
        "PlainPair<Dog>",
        "GetDog(1).Then(x => Ok((x, 1)).Then(p => PlainPair(Pet, p.Item1).Then(Ok(\"\"))))",
        "")]
    [InlineData("Pair<Dog>", "GetDog(1).Then(x => Pair(Pet, x).Then(NeedDog(Pet)))")]
    [InlineData("Pair<Dog>", "GetDog(1).Then(x => Pair(x, Pet).Then(NeedDog(x)))")]
    [InlineData("Pair<Dog>", "GetDog(1).Then(x => Pair(Pet, First(Pet, x)).Then(NeedDog(Pet)))")]
    [InlineData("Pair<Dog>", "from x in GetDog(1) let y = x from u in Pair(Pet, y) from r in NeedDog(Pet) select r")]
    [InlineData("Pair<Animal>", "GetAnimal(1).Then(x => Pair(Any, x).Then(NeedAnimal(Any)))")]
    [InlineData("Pair<Animal>", "GetDog(1).Then(x => Pair(Any, x).Then(NeedAnimal(Any)))")]
    [InlineData("Pair<int>", "GetInt(1).Then(x => Pair(Id, x).Then(NeedInt(Id)))")]
    [InlineData("Pair<long>", "GetInt(1).Then(x => Ok(5L).Then(y => Pair(y, x).Then(NeedLong(y))))")]
    [InlineData("Pair<long>", "GetInt(1).Then(x => Ok(5L).Then(y => Pair(y, x + 1).Then(NeedLong(y))))")]
    [InlineData("Pair<Dog>", "WhenAll(GetDog(1), GetInt(2)).Then((x, _) => Pair(Pet, x).Then(NeedDog(Pet)))")]
    [InlineData("Pair<Dog>", "Using(GetDog(1), x => Pair(Pet, x).Then(NeedDog(Pet)), _ => Ok())")]
    [InlineData("Two<Dog, int>", "GetDog(1).Then(x => Two(Pet, 1, x).Then(NeedDog(Pet)))")]
    [InlineData("Many<Dog>", "GetDogs(1).Then(x => Many(Pet, x).Then(NeedDog(Pet)))")]
    [InlineData("MakePair<Dog>", "GetDog(1).Then(x => MakePair(Pet, x)).Then(d => NeedDog(d))")]
    [InlineData(
        "PairAnswer<Dog>",
        "GetDog(1).Then(x => PairAnswer(Pet, x).Then(a => a ? (IStep<string>)NeedDog(Pet) : Ok(\"\")))")]
    [InlineData("PairNeed<Dog>", "GetDog(1).Then(x => CheckDog(Pet).Then(Keep(PairNeed(Pet, x))))", "FOAM407")]
    [InlineData(
        "GuardPair<string, Dog>",
        "GetDog(1).Then(x => CheckDog(Pet).Then(Ok(\"\").GuardPair(Pet, x)))",
        "FOAM407")]
    [InlineData("PlainGuard<string, Dog>", "GetDog(1).Then(x => Ok(\"\").PlainGuard(Pet, x))", "")]
    [InlineData("PlainGuard<string, Dog>", "GetDog(1).Then(x => PlainGuard(Ok(\"\"), Pet, x))", "")]
    [InlineData("PlainGuard<string, long>", "GetInt(1).Then(x => PlainGuard(Ok(\"\"), 5L, x))", "")]
    // The earlier value has no names for the elements. That is the same type for C#.
    [InlineData("PlainPair<(Dog Pet, int Id)>", "GetTuple(1).Then(t => PlainPair((Pet, Id), t).Then(Ok(\"\")))", "")]
    // The child alone gives the type argument.
    [InlineData("Choose<long>", "GetInt(1).Then(x => Choose(GetLong(2), 1, x)).Then(_ => Ok(\"\"))", "")]
    [InlineData("Choose<Animal>", "GetDog(1).Then(x => Choose(GetAnimal(2), Pet, x)).Then(_ => Ok(\"\"))", "")]
    [InlineData("Choose<Animal>", "GetDog(1).Then(x => GetAnimal(2).Choose(Pet, x)).Then(_ => Ok(\"\"))", "")]
    public void Generate_Should_KeepTheTypeArgument_When_AnEarlierValueConvertsToIt(
        string step,
        string plan,
        string local = "FOAM401, FOAM407")
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var result = Run(plan, isReferenced);

            // assert
            if (!isReferenced && local.Length != 0)
            {
                Assert.Equal(local, Ids(result));
                continue;
            }
            result.AssertValid();
            Assert.Contains(result.Result.GeneratedSources, file => file.SourceText.ToString().Contains(Qualify(step)));
        }
    }

    [Theory]
    [InlineData("Pair<Animal>(Any, x).Then(NeedAnimal(Any))", "")]
    [InlineData("Pair<Dog>(Pet, (Dog)x).Then(NeedDog(Pet))", "")]
    [InlineData("Pair<Animal>(Pet, x).Then(NeedDog(Pet))", "FOAM401")]
    [InlineData("PairNeed<Animal>(Pet, x)", "FOAM401")]
    [InlineData("CheckDog(Pet).Then(PairNeed<Dog>(Pet, (Dog)x))", "")]
    [InlineData("PlainPair<Animal>(Pet, x).Then(Ok(\"\"))", "")]
    [InlineData("MakePair<Animal>(Pet, x).Then(a => NeedAnimal(a))", "")]
    [InlineData("Two<Animal, int>(Any, 1, x).Then(NeedAnimal(Any))", "")]
    [InlineData("PlainGuard<string, Animal>(Ok(\"\"), Pet, x)", "")]
    [InlineData("Ok(\"\").PlainGuard<string, Animal>(Pet, x)", "")]
    public void Generate_Should_UseTheWrittenTypeArgument_When_AnEarlierValueIsPassed(string plan, string expected)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var result = Run($"GetAnimal(1).Then(x => {plan})", isReferenced);

            // assert
            Assert.Equal(expected, Ids(result));
            Assert.Empty(GeneratedErrors(result));
        }
    }

    [Fact]
    public void Generate_Should_KeepTheTypeParameter_When_TheOwnerIsGeneric()
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // arrange
            var test = CreateTest("GetInt(1).Then(_ => Ok(\"\"))", isReferenced);
            test.Add(
                """
                using Foam;
                using static Checks.SExtensions;
                using static App.SExtensions;

                namespace App;

                public static partial class S
                {
                    [Step] public readonly partial record struct Give<TItem>(TItem Item) { private TItem Execute() => Item; }
                    [Step] public sealed partial record Box<TItem>(IStep<TItem> Next, TItem Item)
                    {
                        private IStep<TItem> Execute() => Give(Item).Then(x => PlainPair(Item, x)).Then(_ => Next);
                    }
                }
                """,
                "Box.cs");

            // act
            var result = test.Run();

            // assert
            result.AssertValid();
        }
    }

    [Fact]
    public void Generate_Should_KeepTheAnnotation_When_TheEarlierValueMayBeNull()
    {
        // act
        var result = Run("FindDog(1).Then(x => PlainGuard(Ok(\"\"), Pet, x))", isReferenced: true);

        // assert
        result.AssertValid();
        Assert.Contains(
            result.Result.GeneratedSources,
            file => file.SourceText.ToString().Contains(Qualify("PlainGuard<string, Dog?>")));
    }

    // The value is a long, and the list fixes the type argument to int.
    [Fact]
    public void Generate_Should_NotGenerateTheCall_When_NoTypeArgumentFitsAReferencedStep()
    {
        // act
        var result = Run("GetLong(1).Then(x => Many(x, new List<int>()).Then(Ok(\"\")))", isReferenced: true);

        // assert
        Assert.Equal("FOAM206", Ids(result));
        Assert.Empty(GeneratedErrors(result));
    }

    [Fact]
    public void Generate_Should_CheckTheTypeArgumentAgain_When_TheTypeOfTheEarlierValueChanges()
    {
        // arrange
        const string leaf =
            """
            namespace App;
            public static partial class S
            {
                [Foam.Step] public readonly partial record struct Find { private Checks.Dog Execute() => new(); }
            }
            """;
        var test = CreateTest("Find().Then(x => Pair(Pet, x).Then(NeedDog(Pet)))", isReferenced: true);
        test.Add(leaf, "Find.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Find.cs", leaf.Replace("Checks.Dog", "Checks.Animal"));
        var changed = test.Run();
        test.Replace("Find.cs", leaf);
        var restored = test.Run();

        // assert
        Assert.Equal("FOAM206", Ids(changed));
        Assert.Empty(GeneratedErrors(changed));
        restored.AssertValid();
    }

    private static string Qualify(string step)
        => "global::Checks.S."
        + step.Replace("Dog", "global::Checks.Dog")
            .Replace("Animal", "global::Checks.Animal")
            .Replace("string", "global::System.String")
            .Replace("int", "global::System.Int32")
            .Replace("long", "global::System.Int64");

    private static string Ids(RunResult result)
        => string.Join(
            ", ",
            result.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));

    private static IEnumerable<Diagnostic> GeneratedErrors(RunResult result)
        => result
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(issue =>
                issue.Severity == DiagnosticSeverity.Error
                && !result.Input.ContainsSyntaxTree(issue.Location.SourceTree)
            );

    private static RunResult Run(string plan, bool isReferenced) => CreateTest(plan, isReferenced).Run();

    private static CompilationTest CreateTest(string plan, bool isReferenced)
    {
        var test = new CompilationTest(
            Caller
                + $$"""
                [Step] public sealed partial record Run(int Id, Dog Pet, Animal Any)
                {
                    private IStep<string> Execute() => {{plan}};
                }
                """,
            reference: isReferenced ? s_checks.Value : null);
        if (!isReferenced)
        {
            test.Add(Checks, "Checks.cs");
        }
        return test;
    }
}
