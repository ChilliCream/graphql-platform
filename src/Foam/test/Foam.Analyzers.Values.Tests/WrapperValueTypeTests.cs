using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper takes a value and a child step of one type parameter. The value of the child decides the type, because
/// <c>IStep&lt;T&gt;</c> is invariant, and the other arguments convert to it. Each body runs with the id 5, and with the
/// id -5, with the wrapper in the same project and in a referenced one.
/// </summary>
public sealed class WrapperValueTypeTests
{
    private const string Library = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;
        namespace Lib;
        public interface INamed { string Name { get; } }
        public record Animal(string Name) : INamed;
        public sealed record Dog(string Name) : Animal(Name);
        public readonly record struct Money(int Amount) { public static implicit operator Money(int value) => new(value); }
        public static partial class S
        {
            [Step] public partial record Count(int Id) { private int Execute() => Id; }
            [Step] public partial record GetName(int Id) { private string Execute() => "g" + Id; }
            [Step] public partial record FindName(int Id) { private string? Execute() => Id > 0 ? "n" + Id : null; }
            [Step] public partial record FindNumber(int Id) { private int? Execute() => Id > 0 ? Id : null; }
            [Step] public partial record GetLong(int Id) { private long Execute() => Id; }
            [Step] public partial record FindLong(int Id) { private long? Execute() => Id > 0 ? Id : null; }
            [Step] public partial record GetMoney(int Id) { private Money Execute() => new(Id); }
            [Step] public partial record GetDog(int Id) { private Dog Execute() => new Dog("d" + Id); }
            [Step] public partial record GetAnimal(int Id) { private Animal Execute() => new Animal("a" + Id); }
            [Step] public partial record GetNamed(int Id) { private INamed Execute() => new Animal("i" + Id); }
            [Step] public partial record GetObject(int Id) { private object Execute() => "o" + Id; }
            [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Within<T>(IStep<T> Child) { private IStep<T> Execute() => Child.Map(v => v); }
            [Step] public partial record Lead<T>(T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n is null or 5L ? Value : n); }
            [Step] public partial record Trail<T>(IStep<T> Next, T Value) { private IStep<T> Execute() => Next.Map(n => n is null or 5L ? Value : n); }
            [Step] public partial record LeadTwo<T>(T First, T Second, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n is null or 5L ? First : Second); }
            [Step] public partial record Many<T>(IReadOnlyList<T> Values, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n is null or 5L ? Values[0] : n); }
            [Step] public partial record Tagged<T, TTag>(TTag Tag, T Value, IStep<T> Next) { private IStep<T> Execute() => Next.Map(n => n is null or 5L ? Value : n); }
            [Step] public partial record Sized(int Size, IStep<long> Next) { private IStep<long> Execute() => Next.Map(n => n + Size); }
        }
        public static class Data
        {
            // The overload shows the static type. A reference that may be null gives a warning.
            public static string Kind(string value) => "string " + value;
            public static string Kind(int value) => "int " + value;
            public static string Kind(int? value) => "int? " + value;
            public static string Kind(long value) => "long " + value;
            public static string Kind(long? value) => "long? " + value;
            public static string Kind(Money value) => "Money " + value.Amount;
            public static string Kind(Animal value) => "Animal " + value.Name;
            public static string Kind(Dog value) => "Dog " + value.Name;
            public static string Kind(INamed value) => "INamed " + value.Name;
            public static string Kind(object value) => "object " + value;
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
    [InlineData("Lead(1, GetLong(Id))")]
    [InlineData("Lead(1, FindNumber(Id))")]
    [InlineData("Lead(1, FindLong(Id))")]
    [InlineData("Lead(1, GetMoney(Id))")]
    [InlineData("Lead(1, GetObject(Id))")]
    [InlineData("Lead(new Dog(\"x\"), GetAnimal(Id))")]
    [InlineData("Lead(new Dog(\"x\"), GetNamed(Id))")]
    [InlineData("Trail(GetLong(Id), 1)")]
    [InlineData("Trail(GetAnimal(Id), new Dog(\"x\"))")]
    [InlineData("Lead(next: GetLong(Id), value: 1)")]
    [InlineData("LeadTwo(1, 2, GetLong(Id))")]
    [InlineData("LeadTwo(new Dog(\"x\"), new Animal(\"y\"), GetNamed(Id))")]
    [InlineData("Tagged(\"t\", 1, GetLong(Id))")]
    [InlineData("Lead(1, Count(Id).Map(c => (long)c))")]
    [InlineData("Lead(1, Give(2L))")]
    [InlineData("Lead(1, Lead(2, GetLong(Id)))")]
    [InlineData("Within(Lead(1, GetLong(Id)))")]
    [InlineData("Lead(1, Within(GetLong(Id)))")]
    [InlineData("Lead(1, Id > 0 ? GetLong(Id) : GetLong(3))")]
    [InlineData("Count(Id).Then(c => Lead(1, GetLong(c)))")]
    [InlineData("from c in Count(Id) from l in Lead(1, GetLong(c)) select l")]
    [InlineData("Lib.S.Lead(1, GetLong(Id))")]
    public async Task Generate_Should_UseTheTypeOfTheChild_When_TheValueHasASmallerType(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    // C# knows the type of these children, or the value already has the type of the child.
    [Theory]
    [InlineData("Lead(1, Count(Id))")]
    [InlineData("Lead(1L, GetLong(Id))")]
    [InlineData("Lead(1, Ok(2L))")]
    [InlineData("LeadTwo(1, 2L, GetLong(Id))")]
    [InlineData("Lead<long>(1, GetLong(Id))")]
    [InlineData("Count(Id).Then(c => Lead(c, GetLong(Id)))")]
    [InlineData("Many(new[] { \"x\" }, GetObject(Id))")]
    public async Task Generate_Should_KeepTheType_When_TheValueDecidesItToo(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("Lead(default, GetLong(Id))")]
    [InlineData("Lead(default, FindNumber(Id))")]
    [InlineData("LeadTwo(default, 1, GetLong(Id))")]
    [InlineData("Trail(GetLong(Id), default)")]
    [InlineData("Lead(value: (default), next: GetMoney(Id))")]
    [InlineData("Sized(default, GetLong(Id))")]
    public async Task Generate_Should_UseTheTypeOfTheChild_When_TheValueIsDefault(string source)
        => await AssertSameAsync($"({source}).Map(y => Data.Kind(y))");

    [Theory]
    [InlineData("Id > 0 ? Within(Ok(new[] { n })) : Within(Ok(new[] { 2 }))")]
    [InlineData("Id > 0 ? Within(Ok(new[] { 2 })) : Within(Ok(new[] { n }))")]
    [InlineData("Id switch { > 0 => Within(Ok(new[] { n })), _ => Within(Ok(new[] { 2 })) }")]
    public async Task Generate_Should_UseTheTypeOfTheArray_When_ABranchWrapsAnEarlierValue(string branches)
        => await AssertSameAsync($"Count(Id).Then(n => {branches}).Map(y => Data.Kind(y[0]))");

    [Theory]
    [InlineData("Lead(\"x\", FindName(Id)).Map(n => n ?? \"none\")")]
    [InlineData("Lead(\"x\", GetName(Id)).Map(n => n.Trim())")]
    public async Task Generate_Should_KeepTheNullability_When_TheValueAndTheChildAreReferences(string source)
        => await AssertSameAsync(source);

    // C# infers string? when any argument may be null, and warns about the child itself.
    [Theory]
    [InlineData("Lead(Id > 0 ? \"x\" : null, GetName(Id)).Map(n => n ?? \"none\")")]
    [InlineData("Trail(GetName(Id), Id > 0 ? \"x\" : null).Map(n => n ?? \"none\")")]
    [InlineData("FindName(Id).Then(s => LeadTwo(\"x\", s, GetName(1))).Map(n => n ?? \"none\")")]
    public void Generate_Should_KeepTheAuthoredWarning_When_TheValueMayBeNull(string source)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(source, isReferenced).Run();

            // assert
            var warning = Assert.Single(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.Equal("CS8620", warning.Id);
            Assert.True(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
        }
    }

    // The generated code repeats the warning for the use of the value only when the plan has the type string? too.
    [Theory]
    [InlineData("Lead(Id > 0 ? \"x\" : null, GetName(Id)).Map(n => n.Trim())")]
    [InlineData("Trail(GetName(Id), Id > 0 ? \"x\" : null).Map(n => n.Trim())")]
    [InlineData("Lead(Id > 0 ? \"x\" : null, Within(GetName(Id))).Map(n => n.Trim())")]
    [InlineData("Trail(GetName(Id).Map(n => n + \"!\"), Id > 0 ? \"x\" : null).Map(n => n.Trim())")]
    public void Generate_Should_AddTheNullabilityOfTheValue_When_TheChildIsNeverNull(string source)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(source, isReferenced).Run();

            // assert
            var warnings = run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Id == "CS8602")
                .ToLookup(
                    diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree),
                    static diagnostic => diagnostic.Location.GetMappedLineSpan().Span.Start);
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.Equal(Assert.Single(warnings[true]), Assert.Single(warnings[false].Distinct()));
        }
    }

    // C# gives 'null' no type of its own, so the plan cannot hold the argument.
    [Theory]
    [InlineData("Lead(null, FindName(Id)).Map(n => n ?? \"none\")")]
    [InlineData("Lead(null, FindNumber(Id)).Map(n => Data.Kind(n))")]
    public void Generate_Should_RejectTheComposition_When_TheValueIsNull(string source)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(source, isReferenced).Run();

            // assert
            var token = TestContext.Current.CancellationToken;
            var error = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal(
                ("FOAM201", source),
                (error.Id, error.Location.SourceTree!.GetText(token).ToString(error.Location.SourceSpan)));
        }
    }

    // C# finds no common type. The generated code repeats that error at the authored call and adds none.
    [Theory]
    [InlineData("Lead(\"x\", Count(Id))")]
    [InlineData("Lead(new Animal(\"x\"), GetDog(Id))")]
    [InlineData("Lead(1L, Count(Id))")]
    [InlineData("Trail(Count(Id), \"x\")")]
    public void Generate_Should_LeaveTheErrorToCSharp_When_TheValueDoesNotConvertToTheChild(string source)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create($"({source}).Map(y => \"z\")", isReferenced).Run();

            // assert
            var errors = run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .ToLookup(
                    diagnostic => run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree),
                    static diagnostic => (diagnostic.Id, diagnostic.Location.GetMappedLineSpan().Span.Start));
            var authored = Assert.Single(errors[true]);
            Assert.Equal("CS0411", authored.Id);
            Assert.All(errors[false], error => Assert.Equal(authored, error));
        }
    }

    private static async Task AssertSameAsync(string body)
    {
        foreach (var isReferenced in new[] { false, true })
        {
            // act
            var run = Create(body, isReferenced).Run();

            // assert
            run.AssertValid();
            var library = isReferenced ? s_library.Value : null;
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", 5);
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", -5);
        }
    }

    private static CompilationTest Create(string body, bool isReferenced)
    {
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Lib;
            using static Foam.Flow;
            using static Lib.SExtensions;
            namespace App;
            [Step] public partial record Caller(int Id) { private IStep<string> Execute() => {{body}}; }
            """,
            reference: isReferenced ? MetadataReference.CreateFromImage(s_library.Value) : null);
        if (!isReferenced)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
