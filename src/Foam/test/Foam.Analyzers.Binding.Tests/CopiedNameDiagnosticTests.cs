using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class CopiedNameDiagnosticTests
{
    private const string CalledMembers = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using System.Linq;
        using System.Runtime.CompilerServices;
        using System.Threading.Tasks;
        [Union]
        public struct Case
        {
            public int Id;
            public Case(int id) { }
            public Case(string id) { }
            public object? Value => 7;
            public bool HasValue => true;
            public bool TryGetValue(out int id) { id = ++Id; return true; }
            public bool TryGetValue([NotNullWhen(true)] out string? id) { id = null; Id++; return false; }
        }
        [Union]
        public struct Listed : Listed.IUnionMembers
        {
            public int Id;
            object? IUnionMembers.Value => 7;
            bool IUnionMembers.HasValue => true;
            bool IUnionMembers.TryGetValue(out int id) { id = ++Id; return true; }
            public interface IUnionMembers
            {
                static Listed Create(int id) => default;
                static Listed Create(string id) => default;
                object? Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out int id);
            }
        }
        [Union]
        public readonly struct Known
        {
            public Known(int id) { }
            public Known(string id) { }
            public object? Value => 7;
            public bool HasValue => true;
            public bool TryGetValue(out int id) { id = 7; return true; }
        }
        public union Shape(int, string);
        [Union]
        public struct Open
        {
            public int Id;
            public Open(Exception id) { }
            public Open(IFormattable id) { }
            public Open(int[] id) { }
            public Open(string id) { }
            public Open(Random id) { }
            public object? Value => 7;
            public bool HasValue => true;
            public bool TryGetValue([NotNullWhen(true)] out Exception? id) { id = null; Id++; return false; }
            public bool TryGetValue([NotNullWhen(true)] out IFormattable? id) { id = ++Id; return true; }
            public bool TryGetValue([NotNullWhen(true)] out int[]? id) { id = null; Id++; return false; }
            public readonly bool TryGetValue([NotNullWhen(true)] out string? id) { id = null; return false; }
            private bool TryGetValue([NotNullWhen(true)] out Random? id) { id = null; Id++; return false; }
        }
        [Union]
        public struct Anything
        {
            public int Id;
            public Anything(object id) { }
            public Anything(int id) { }
            public object? Value => 7;
            public bool HasValue => true;
            public bool TryGetValue([NotNullWhen(true)] out object? id) { id = ++Id; return true; }
        }
        [Union]
        public struct Tupled
        {
            public int Id;
            public Tupled(ITuple id) { }
            public Tupled(int id) { }
            public object? Value => (7, 1);
            public bool HasValue => true;
            public bool TryGetValue([NotNullWhen(true)] out ITuple? id) { Id++; id = (7, 1); return true; }
        }
        // C# matches the positions of these unions with Deconstruct, until a pattern takes the value as an object.
        [Union]
        public struct Parted
        {
            public int Id;
            public Parted(object id) { }
            public Parted(int id) { }
            public object? Value => (7, 1);
            public bool HasValue => true;
            public bool TryGetValue([NotNullWhen(true)] out object? id) { Id++; id = (7, 1); return true; }
            public readonly void Deconstruct(out int id, out int other) { id = 7; other = 1; }
        }
        [Union]
        public struct Placed
        {
            public int Id;
            public Placed(ITuple id) { }
            public Placed(Point id) { }
            public object? Value => new Point(7, 1);
            public bool HasValue => true;
            public bool TryGetValue([NotNullWhen(true)] out ITuple? id) { Id++; id = null; return false; }
            public readonly bool TryGetValue(out Point id) { id = new(7, 1); return true; }
        }
        [Union]
        public struct Maybe
        {
            public int Id;
            public Maybe(int? id) { }
            public Maybe(string id) { }
            public Maybe(int[] id) { }
            public object? Value => 7;
            public bool HasValue => true;
            public bool TryGetValue([NotNullWhen(true)] out int? id) { id = ++Id; return true; }
        }
        // C# only calls a TryGetValue that returns bool.
        [Union]
        public struct Counting
        {
            public int Id;
            public Counting(int id) { }
            public Counting(string id) { }
            public object? Value => 7;
            public bool HasValue => true;
            public int TryGetValue(out string? id) { id = null; return ++Id; }
        }
        public struct Probe : IDisposable
        {
            public int Id;
            public void Dispose() { }
            public bool TryGetValue(out IDisposable? id) { id = null; Id++; return true; }
        }
        public struct Rows
        {
            public int Id;
            public IEnumerable<T> Cast<T>(int skip = 0) { Id++; return []; }
            public IEnumerable<T> Select<T>(Func<int, T> read) { Id++; return []; }
        }
        public struct Steady { public int Id; public readonly IEnumerable<T> Cast<T>() => []; }
        public struct Skipping { public int Id; public readonly IEnumerable<T> Cast<T>(int skip = 0) => []; }
        public struct Plain { public int Id; public readonly IEnumerable<int> Cast() => []; }
        public struct Pinned { public int Id; public readonly ref int GetPinnableReference() => ref CalledExtensions.Pin; }
        public struct Overloaded { public int Id; public readonly int GetPinnableReference(int id) => id; }
        public struct Ring
        {
            public int Id;
            public readonly int this[int index] => 0;
            public readonly int Slice(int start, int length) => 0;
        }
        public struct Tail { public int Id; public readonly int this[int index] => 0; }
        public struct Line { public int Id; public readonly int Count => 3; public readonly int this[int index] => 0; }
        // C# passes over these members, because the step cannot access them, and takes the extensions.
        public struct Veiled
        {
            public int Id;
            private readonly int Size => 1;
            private readonly IEnumerable<T> Cast<T>() => [];
            private readonly ref int GetPinnableReference() => ref CalledExtensions.Pin;
            private readonly void Deconstruct(out int id, out int other) => id = other = 0;
        }
        // C# passes over these members, because the type argument, the arguments or the length do not fit them.
        public struct Narrow { public int Id; public readonly IEnumerable<T> Cast<T>() where T : class => []; }
        public struct Bound { public int Id; public readonly IEnumerable<T> Cast<T>() where T : Exception => []; }
        public struct Made { public int Id; public readonly IEnumerable<T> Cast<T>() where T : new() => []; }
        public struct Valued { public int Id; public readonly IEnumerable<T> Cast<T>() where T : struct => []; }
        public struct Given { public int Id; public readonly void Deconstruct(int id, int other) { } }
        public struct Lent { public int Id; public readonly void Deconstruct(ref int id, ref int other) { } }
        public struct LongLength { public int Id; public readonly long Length => 3; public readonly int this[int index] => 0; }
        public struct StaticLength { public int Id; public static int Length => 3; public readonly int this[int index] => 0; }
        public struct FieldLength { public int Id; public int Length; public readonly int this[int index] => 0; }
        public struct SetLength { public int Id; public int Length { set { } } public readonly int this[int index] => 0; }
        public struct HiddenLength
        {
            public int Id;
            public int Length { private readonly get => 3; set { } }
            public readonly int this[int index] => 0;
        }
        public struct RefLength
        {
            public int Id;
            public readonly ref int Length => ref CalledExtensions.Pin;
            public readonly int this[int index] => 0;
        }
        // C# takes these members, although an extension has the name.
        public struct Fitting
        {
            public int Id;
            public readonly int Count => 3;
            public readonly int this[int index] => 0;
            public readonly IEnumerable<T> Cast<T>() where T : notnull => [];
            public readonly void Deconstruct(int id, int other) { }
            public readonly void Deconstruct(out int id, out int other) => id = other = 0;
        }
        public static class CalledExtensions
        {
            public static int Pin;
            public static IEnumerable<T> Cast<T>(this ref Mark mark) { mark.Id++; return []; }
            public static IEnumerable<T> Cast<T>(this ref Veiled veiled) { veiled.Id++; return []; }
            public static IEnumerable<T> Cast<T>(this ref Plain plain) { plain.Id++; return []; }
            public static ref int GetPinnableReference(this ref Mark mark) { mark.Id++; return ref Pin; }
            public static ref int GetPinnableReference(this ref Overloaded value) { value.Id++; return ref Pin; }
            public static ref int GetPinnableReference(this ref Veiled veiled) { veiled.Id++; return ref Pin; }
            public static void Deconstruct(this ref Veiled veiled, out int id, out int other) => id = other = ++veiled.Id;
            public static IEnumerable<T> Cast<T>(this ref Narrow value) { value.Id++; return []; }
            public static IEnumerable<T> Cast<T>(this ref Bound value) { value.Id++; return []; }
            public static IEnumerable<T> Cast<T>(this ref Made value) { value.Id++; return []; }
            public static IEnumerable<T> Cast<T>(this ref Valued value) { value.Id++; return []; }
            public static IEnumerable<T> Cast<T>(this ref Fitting value) { value.Id++; return []; }
            public static void Deconstruct(this ref Given value, out int id, out int other) => id = other = ++value.Id;
            public static void Deconstruct(this ref Lent value, out int id, out int other) => id = other = ++value.Id;
            public static void Deconstruct(this ref Fitting value, out int id, out int other) => id = other = ++value.Id;
            extension(ref LongLength value) { public int Count => ++value.Id; }
            extension(ref StaticLength value) { public int Count => ++value.Id; }
            extension(ref FieldLength value) { public int Count => ++value.Id; }
            extension(ref SetLength value) { public int Count => ++value.Id; }
            extension(ref HiddenLength value) { public int Count => ++value.Id; }
            extension(ref RefLength value) { public int Count => ++value.Id; }
            extension(ref Fitting value) { public int Length => ++value.Id; }
            extension(ref Ring ring) { public int Length => ++ring.Id; }
            extension(ref Tail tail) { public int Count => ++tail.Id; }
            extension(ref Veiled veiled) { public int Size => ++veiled.Id; }
        }
        """;

    // The member has the name of the variable, so a copy without the variable would read the member.
    [Theory]
    [InlineData(
        "Flow.WhenAll(Text is var Field ? Steps.Number(1) : Steps.Number(0), Steps.Number(Field.Length))"
            + ".Map((left, right) => left + right)",
        "Field")]
    [InlineData("Steps.Wrap(Parse(out var Field), Steps.Number(1), Field)", "Field")]
    [InlineData("Steps.Wrap(Parse(out var Field), Steps.Number(Field), 0)", "Field")]
    [InlineData("Steps.Wrap(1, Ok(Parse(out var Field)), Field)", "Field")]
    // An outer value of the same name is another variable, which a copy must not take instead.
    [InlineData("Ok(50).Then(N => Ok(0).Then(zero => Steps.Number(Parse(out var N)).Map(x => N)))", "N")]
    [InlineData("Ok(50).Then(N => Ok(0).Then(zero => Steps.Wrap(Parse(out var N), Steps.Number(1), N)))", "N")]
    [InlineData(
        "Ok(\"fifty\").Then(F => Ok(0).Then(zero => Flow.WhenAll(Text is var F ? Steps.Number(1) : Steps.Number(0), "
            + "Steps.Number(F.Length + 1)).Map((left, right) => left + right)))",
        "F")]
    public void Generate_Should_RejectTheRead_When_ACopyCannotReceiveTheVariable(string body, string name)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains($"'{name}' is declared outside that expression", rejection.GetMessage());
    }

    // A condition variable is in scope in the rest of the composition. A copy there has its own parameter for
    // it, so a write would be lost.
    [Theory]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(N++)).Map(y => y + N)")]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Ok(N++)).Map(y => y + N)")]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(Parse(out N)))")]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(N = 4)).Map(y => y + N)")]
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0))"
            + ".Then(x => N++ == 7 ? Steps.Number(7) : Steps.Number(0)).Map(y => y + N)")]
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0))"
            + ".Then(x => (N++) switch { 7 => Steps.Number(7), _ => Steps.Number(0) }).Map(y => y + N)")]
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0))"
            + ".Then(x => Flow.ForEach(Items.Take(N++), item => Ok(item))).Map(sum => sum.Sum() + N)")]
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0))"
            + ".Then(x => Flow.ParallelForEach(Items, item => Ok(item), N++)).Map(sum => sum.Sum() + N)")]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Do(x => Steps.Act(N++)).Map(y => y + N)")]
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Pass(Steps.Number(N++))).Map(y => y + N)")]
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0))"
            + ".Then(x => Steps.Deny().OrElse(e => Steps.Number(++N * 0 + 1))).Map(y => y + N)")]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Map(x => N++).Map(y => y + N)")]
    [InlineData(
        "(Count is var Num ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(Num++)).Map(y => y + Num)")]
    [InlineData(
        "(new Counter() is var N ? Steps.Number(1) : Steps.Number(0))"
            + ".Then(x => Steps.Number(N.Next())).Map(y => y + N.Next())")]
    [InlineData("(new Counter() is var N ? Steps.Number(1) : Steps.Number(0)).Map(x => N.Count = 5).Map(y => N.Count)")]
    [InlineData(
        "(Parse(out var N) is 1 ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(N++)).Map(y => y * 0 + N)")]
    public void Generate_Should_RejectTheWrite_When_TheRestOfTheCompositionWritesAConditionVariable(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Matches("writes '(N|Num)'", rejection.GetMessage());
    }

    [Theory]
    [InlineData("(Count is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(N)).Map(y => y + N)")]
    [InlineData(
        "(new Counter { Count = 7 } is var N ? Steps.Number(1) : Steps.Number(0)).Then(x => Steps.Number(N.Count))")]
    public void Generate_Should_CarryTheVariable_When_TheRestOfTheCompositionOnlyReadsIt(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // Code that runs reads the variable, even where no path seems to reach the code.
    [Theory]
    [InlineData(
        "Text is { } Field ? Ok(0).Map(zero => { return Read(); int Read() => Field.Length + zero; }) : Ok(-1)")]
    [InlineData(
        "Text is { } Field ? Ok(0).Map(zero => { while (true) { return Read(); } int Read() => Field.Length; }) : Ok(-1)")]
    [InlineData("Text is { } Field ? Ok(0).Map(zero => { goto Done; Done: return Field.Length + zero; }) : Ok(-1)")]
    [InlineData(
        "Text is { } Field ? Ok(0).Map(zero => { int r = 0; goto Start; Done: r = Field.Length; return r; Start: goto Done; })"
            + " : Ok(-1)")]
    public void Generate_Should_CarryTheVariable_When_CodeThatRunsReadsItWhereNoPathSeemsToReachIt(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // The program never runs these reads, so there is no value for a copy to get wrong. The copy can read the
    // member of that name, as the program would if it ran them.
    [Theory]
    [InlineData("Steps.Wrap(Parse(out var Num), Steps.Number(1), true ? 0 : Num)")]
    [InlineData("Steps.Wrap(Parse(out var Num), Steps.Number(1), false ? Num : 0)")]
    [InlineData("Steps.Wrap(Parse(out var Num), Steps.Number(1), false && Num > 0 ? 1 : 0)")]
    [InlineData("Steps.Wrap(Parse(out var Num), Steps.Number(1), ((Func<int>)(() => { return 0; return Num; }))())")]
    [InlineData(
        "Steps.Wrap(Parse(out var Num), Steps.Number(1), ((Func<int>)(() => { int Read() => Num; return 0; }))())")]
    [InlineData(
        "Steps.Wrap(Parse(out var Num), Steps.Number(1), "
            + "((Func<int>)(() => { int Read(int x) => x > 0 ? Read(x - 1) : Num; return 0; }))())")]
    public void Generate_Should_AcceptTheRead_When_TheProgramNeverRunsIt(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static d => d.Severity == DiagnosticSeverity.Error));
    }

    // The lambda or the lazy query of the condition can run after the copies took the value of the variable.
    [Theory]
    [InlineData("(Count is var N && Keep(() => N++) ? Steps.Number(1) : Steps.Number(0)).Map(x => Fire(x) + N)")]
    [InlineData("Count is var N && Keep(() => N++) ? Steps.Number(1).Map(x => Fire(x)).Map(y => y + N) : Ok(0)")]
    [InlineData(
        "Count switch { var N when Keep(() => N++) => Steps.Number(1).Map(x => Fire(x)).Map(y => y + N), _ => Ok(0) }")]
    [InlineData(
        "Count switch { 1 => Ok(1), var N when Keep(() => N++) => Steps.Number(1).Map(x => Fire(x)).Map(y => y + N), "
            + "_ => Ok(0) }")]
    [InlineData("!(Count is var N && Keep(() => N++)) ? Ok(0) : Steps.Number(1).Map(x => Fire(x)).Map(y => y + N)")]
    [InlineData(
        "(Count is var N && Keep(() => { void Add() { N++; } Add(); }) ? Steps.Number(1) : Steps.Number(0))"
            + ".Map(x => Fire(x) + N)")]
    [InlineData(
        "(Count is var N && (from item in Items select N++) is { } later ? Steps.Number(1) : Steps.Number(0))"
            + ".Map(x => later.Count() + N)")]
    public void Generate_Should_RejectTheWrite_When_ALambdaOfTheConditionWritesAVariableThatIsReadLater(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains("writes 'N'", rejection.GetMessage());
    }

    // The condition is copied as a whole, so its own writes happen before a branch or an arm takes the value.
    [Theory]
    [InlineData("Count is var N && N++ == 7 ? Steps.Number(N) : Ok(0)")]
    [InlineData("Count switch { var N when N++ == 7 => Steps.Number(N), _ => Ok(0) }")]
    [InlineData("Count is var N && Call(() => N++) == 7 && N == 8 ? Steps.Number(7) : Ok(0)")]
    [InlineData("Count switch { var N when Call(() => N++) == 7 => Steps.Number(7), _ => Ok(0) }")]
    [InlineData("(Count is var N && Call(() => N) == 7 ? Steps.Number(1) : Steps.Number(0)).Map(x => x + N)")]
    // These writes go to another variable with the name of the condition variable.
    [InlineData(
        "(Count is var N ? Steps.Number(1) : Steps.Number(0)).Map(x => x + N)" + ".Map(x => Items.Sum(N => N++) + x)")]
    [InlineData("Count is var N ? Steps.Number(N).Map(x => Items.Sum(N => N++) + x) : Ok(0)")]
    // The outer value is a struct whose Next changes it. The condition variable is another variable.
    [InlineData(
        "Ok(new Counter()).Then(N => Ok(0).Then(zero => "
            + "(new Source() is var N ? Steps.Number(1) : Steps.Number(0)).Map(x => N.Next() + x)))")]
    public void Generate_Should_AcceptTheWrite_When_NoCopyLosesIt(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // The member or outer value has the name of the variable, but it is not the value that was checked.
    [Theory]
    [InlineData(
        "Steps.CanWrite(Target).Then(_ => (Other is var Target ? Ok(1) : Ok(0)).Then(x => Steps.Rename(Target)))")]
    [InlineData(
        "Steps.CanWrite(Target).Then(_ => (Other is var Target ? Ok(1) : Ok(0)).Do(x => Steps.Rename(Target)))")]
    [InlineData(
        "Steps.CanWrite(Target).Then(_ => (Other is var Target ? Ok(1) : Ok(0))"
            + ".Then(x => Flow.ForEach(Items, item => Steps.Rename(Target)))).Map(all => all.Sum())")]
    [InlineData(
        "Steps.CanWrite(Target).Then(_ => (Find(out var Target) ? Ok(1) : Ok(0)).Then(x => Steps.Rename(Target)))")]
    [InlineData("Steps.CanWrite(Target).Then(_ => Steps.RenameIf(Find(out var Target), Target))")]
    [InlineData(
        "Steps.Load(1).Then(P => Steps.CanWrite(P).Then(_ => (Other is var P ? Ok(1) : Ok(0))"
            + ".Then(x => Steps.Rename(P))))")]
    [InlineData(
        "from _ in Steps.CanWrite(Target) from r in (Other is var Target ? Ok(1) : Ok(0))"
            + ".Then(x => Steps.Rename(Target)) select r")]
    public void Generate_Should_RequireTheCheck_When_OnlyAnotherValueOfThatNameIsChecked(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", rejection.Id);
    }

    [Theory]
    [InlineData(
        "(Other is var Target ? Ok(1) : Ok(0)).Then(x => Steps.CanWrite(Target).Then(_ => Steps.Rename(Target)))")]
    [InlineData(
        "Steps.CanWrite(Target).Then(_ => (this.Target is var Target ? Ok(1) : Ok(0)).Then(x => Steps.Rename(Target)))")]
    [InlineData("(Other is var W ? Ok(1) : Ok(0)).Then(x => Steps.CanWrite(W).Then(_ => Steps.Rename(Other)))")]
    [InlineData(
        "Steps.CanWrite(Other).Then(_ => (Other is var A && A is var B ? Ok(1) : Ok(0)).Then(x => Steps.Rename(B)))")]
    // Both paths check the one value that the condition made.
    [InlineData("(new Project(1) is var W ? Steps.CanWrite(W) : Steps.CanWrite(W)).Then(_ => Steps.Rename(W))")]
    [InlineData("(new Project(1) is var W ? Ok(1) : Ok(0)).Then(x => Steps.CanWrite(W).Then(_ => Steps.Rename(W)))")]
    // The error channel changes after the conditional, which still checked the variable on both paths.
    [InlineData(
        "(Target is var W ? Steps.Approve(W) : Steps.Approve(W)).MapError(e => \"no\").Then(_ => Steps.Rename(W))")]
    // The write goes to another variable, so the input keeps its check.
    [InlineData(
        "Steps.CanWrite(Target).Then(_ => Steps.Rename(Target))"
            + ".Map(x => { Func<Project, int> reset = Target => { Target = Other; return x; }; return reset(Other); })")]
    public void Generate_Should_AcceptTheCall_When_ItsOwnValueIsChecked(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // C# runs these on the variable itself: a write through ! or parentheses, a call of a struct method that is not
    // readonly, an extension with a ref receiver, and the methods that a range, await, fixed or a pattern calls.
    [Theory]
    [InlineData("Parse(out N!)", "Count")]
    [InlineData("Swap(ref N!)", "Count")]
    [InlineData("D!.Reset() ? 1 : 0", "Seed")]
    [InlineData("D.GetEnumerator().MoveNext() ? 1 : 0", "Seed")]
    [InlineData("(D!).Id = 5", "Seed")]
    [InlineData("D.Clear() ? 1 : 0", "Seed")]
    [InlineData("D[1..]", "Seed")]
    [InlineData("D is [_, .. var rest] ? rest : 0", "Seed")]
    [InlineData("D is (9, _) ? 1 : 0", "Seed")]
    [InlineData("D switch { (9, _) => 1, _ => 0 }", "Seed")]
    [InlineData("(D, x) is ((9, _), 1) ? 1 : 0", "Seed")]
    [InlineData("D is { Bumped: 2 } ? 1 : 0", "Seed")]
    [InlineData("D.Inner.Reset() ? 1 : 0", "new Holder()")]
    [InlineData("D.Direct.Reset() ? 1 : 0", "new Holder()")]
    [InlineData("{ switch (D) { case (9, _): return 1; default: return 0; } }", "Seed")]
    [InlineData("{ async Task<int> Wait() { return await D; } return Wait().Result; }", "Seed")]
    [InlineData("{ unsafe { fixed (int* id = D) { return *id; } } }", "Seed")]
    [InlineData("{ unsafe { fixed (int* id = D.Inner) { return *id; } } }", "new Holder()")]
    [InlineData("new[] { N = 5 }.Length", "Count")]
    [InlineData("{ int[] ids = { N += 5 }; return ids[0]; }", "Count")]
    [InlineData("{ Span<int> ids = stackalloc[] { N = 5 }; return ids[0]; }", "Count")]
    [InlineData("D is var (id, _) ? id : 0", "Seed")]
    [InlineData("D switch { var (id, _) => id }", "Seed")]
    [InlineData("{ switch (D) { case var (id, _): return id; } }", "Seed")]
    [InlineData("(D, x) is (var (id, _), 1) ? id : 0", "Seed")]
    [InlineData("(D, x) is var ((id, _), _) ? id : 0", "Seed")]
    [InlineData("(D, x) is { Item1: (9, _) } ? 1 : 0", "Seed")]
    [InlineData("(x, part: D) is { part: var (id, _) } ? id : 0", "Seed")]
    [InlineData("D is (9, _) ? 1 : 0", "new Mark()")]
    [InlineData("D is var (id, _) ? id : 0", "new Mark()")]
    [InlineData("D[0].Reset() ? 1 : 0", "new Holder()")]
    [InlineData("D[0].Id = 5", "new Holder()")]
    [InlineData("Swap(ref D[0].Id)", "new Holder()")]
    [InlineData("D[\"counter\"].Next()", "new Holder()")]
    [InlineData("D.Self.Self.Inner.Reset() ? 1 : 0", "new Holder()")]
    [InlineData("{ Span<int> ids = D; return ids[0] = 5; }", "new Pair()")]
    [InlineData("((Span<int>)D)[0] = 5", "new Pair()")]
    [InlineData("Fill(D)", "new Pair()")]
    [InlineData("{ foreach (ref var id in D) { id = 5; } return 0; }", "new Pair()")]
    // Foam does not know these forms, so they count as writes. Both reach the variable itself.
    [InlineData("{ var id = __makeref(D); return 0; }", "Seed")]
    [InlineData("unsafe(D).Reset() ? 1 : 0", "Seed")]
    public void Generate_Should_RejectTheWrite_When_AMemberRunsOnTheCarriedVariable(string use, string value)
    {
        // arrange
        var name = value == "Count" ? "N" : "D";
        var test = Compose(
            $"({value} is var {name} ? Steps.Number(1) : Steps.Number(0)).Map(x => {use}).Map(y => Read({name}))");

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains($"writes '{name}'", rejection.GetMessage());
    }

    // C# runs these on a copy, or they only read. A getter and GetEnumerator read in ordinary code.
    [Theory]
    [InlineData("D.IsFirst ? 1 : 0")]
    [InlineData("D[0]")]
    [InlineData("D[^1]")]
    [InlineData("D is { IsFirst: true } ? 1 : 0")]
    [InlineData("D is [_, ..] ? 1 : 0")]
    [InlineData("D.Look() ? 1 : 0")]
    [InlineData("D.Peek() ? 1 : 0")]
    [InlineData("((Draft)D).Reset() ? 1 : 0")]
    [InlineData("{ var (id, _) = D; return id; }")]
    [InlineData("{ int id, other; (id, other) = D; return id; }")]
    [InlineData("{ foreach (var id in D) { x += id; } return x; }")]
    [InlineData("{ int[] ids = [.. D]; return ids.Length; }")]
    [InlineData("{ Func<bool> reset = D.Reset; return reset() ? 1 : 0; }")]
    public void Generate_Should_AcceptTheUse_When_ItLeavesTheCarriedVariableAsItIs(string use)
    {
        // arrange
        var test = Compose($"(Seed is var D ? Steps.Number(1) : Steps.Number(0)).Map(x => {use}).Map(y => y + D.Id)");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // These forms only read the variable. A form that is not known as a read counts as a write.
    [Theory]
    // The value of an argument, of an element of a tuple and of an operand.
    [InlineData("Math.Max(D, 1)", "7")]
    [InlineData("Copy(in D)", "7")]
    [InlineData("(D, 1).Item1", "7")]
    [InlineData("(D, 1) == (7, D) ? 1 : 0", "7")]
    [InlineData("+D - -D + ~D", "7")]
    [InlineData("!D ? 1 : 0", "true")]
    [InlineData("Items[^D]", "1")]
    [InlineData("D + 1", "7")]
    [InlineData("Items[D..].Length + Items[..D].Length", "1")]
    [InlineData("(int)(long)D", "7")]
    // The value of a branch, of a variable, of a member and of an element.
    [InlineData("x > 1 ? D : 1", "7")]
    [InlineData("x switch { 1 => D, _ => 0 }", "7")]
    [InlineData("{ int copy; copy = D; return copy; }", "7")]
    [InlineData("{ int copy = D; return copy; }", "7")]
    [InlineData("new[] { D }.Length", "7")]
    [InlineData("((int[])[D]).Length", "7")]
    [InlineData("new { D }.D", "7")]
    [InlineData("$\"{D}\".Length", "7")]
    // The value that leaves the code.
    [InlineData("{ return D; }", "7")]
    [InlineData("{ IEnumerable<int> All() { yield return D; } return All().Count(); }", "7")]
    [InlineData("{ int Get() => D; return Get(); }", "7")]
    [InlineData("((Func<int>)(() => D))()", "7")]
    [InlineData("{ try { throw D; } catch { return 1; } }", "new Exception()")]
    [InlineData("x > 0 ? 1 : throw D", "new Exception()")]
    // A condition or a size.
    [InlineData("D ? 1 : 0", "true")]
    [InlineData("{ if (D) { return 1; } return 0; }", "true")]
    [InlineData("{ while (D) { return 1; } return 0; }", "true")]
    [InlineData("{ do { x++; } while (D); return x; }", "false")]
    [InlineData("{ for (; D;) { return 1; } return 0; }", "true")]
    [InlineData("x switch { 1 when D => 1, _ => 0 }", "true")]
    [InlineData("{ try { return 1; } catch when (D) { return 0; } }", "true")]
    [InlineData("new int[D].Length", "7")]
    // The source of a statement, a spread, a copy or a member.
    [InlineData("{ foreach (var id in D) { x += id; } return x; }", "new[] { 1 }")]
    [InlineData("{ foreach ((int id, int other) in D) { x += id; } return x; }", "new[] { (1, 2) }")]
    [InlineData("((int[])[.. D]).Length", "new[] { 1 }")]
    [InlineData("{ using (D) { return 1; } }", "new Ticket()")]
    [InlineData("{ async Task<int> Go() { await using (D) { return 1; } } return Go().Result; }", "new Ticket()")]
    [InlineData("{ lock (D) { return 1; } }", "new object()")]
    [InlineData("(D with { Id = 2 }).Id", "Seed")]
    [InlineData("D?.Length ?? 0", "\"four\"")]
    // The clauses of a query.
    [InlineData("(from id in D from other in D select other).Count()", "new[] { 1 }")]
    [InlineData("(from id in Items let copy = D select copy).Count()", "7")]
    [InlineData("(from id in D join other in D on id equals other select id).Count()", "new[] { 1 }")]
    [InlineData("(from id in Items join other in Items on D equals D select id).Count()", "7")]
    [InlineData("(from id in Items where D select id).Count()", "true")]
    [InlineData("(from id in Items orderby D select id).Count()", "7")]
    [InlineData("(from id in Items select D).Count()", "7")]
    [InlineData("(from id in Items group D by D).Count()", "7")]
    // The input of a pattern, a called delegate and a label with the name of the variable.
    [InlineData("D is int ? 1 : 0", "(object)7")]
    [InlineData("D is 7 ? 1 : 0", "7")]
    [InlineData("D switch { 7 => 1, _ => 0 }", "7")]
    [InlineData("{ switch (D) { case 7: return 1; default: return 0; } }", "7")]
    [InlineData("D()", "(Func<int>)(() => 3)")]
    [InlineData("{ goto D; D: return 1; }", "7")]
    [InlineData("{ D: while (true) { break D; } return 1; }", "7")]
    [InlineData("{ D: while (x++ < 3) { continue D; } return x; }", "7")]
    public void Generate_Should_AcceptTheUse_When_TheFormOnlyReadsTheVariable(string use, string value)
    {
        foreach (var source in new[] { $"Ok({value})", $"Steps.Echo({value})" })
        {
            // arrange
            var test = Compose($"{source}.Then(D => Ok(1).Map(x => {use}).Map(y => y + Read(D)))");
            test.Add(
                "using System; using System.Threading.Tasks; public struct Ticket : IDisposable, IAsyncDisposable { public int Id; public void Dispose() => Id++; "
                    + "public ValueTask DisposeAsync() { Id++; return default; } }",
                "Ticket.cs");

            // act
            var run = test.Run();

            // assert
            Assert.True(run.GeneratorDiagnostics.IsEmpty, $"{source}: {string.Join(", ", run.GeneratorDiagnostics)}");
            run.AssertValid();
        }
    }

    // The constant is a member of the type that has the name of the variable.
    [Theory]
    [InlineData("Side switch { Side.Left => 1, _ => 0 }", "Side", "Side.Left")]
    [InlineData("Side is > Side.Left ? 1 : 0", "Side", "Side.Left")]
    [InlineData("{ switch (Side) { case Side.Left: return 1; default: return 0; } }", "Side", "Side.Left")]
    [InlineData("{ [Marked(Side.Left)] int Get() => 1; return Get(); }", "Side", "Side.Left")]
    [InlineData("$\"{x,Edge.Width}\".Length", "Edge", "new Edge()")]
    [InlineData("{ Edge.Part part = default; return part.Id; }", "Edge", "new Edge()")]
    public void Generate_Should_AcceptTheUse_When_TheNameMeansTheTypeOfTheVariable(
        string use,
        string name,
        string value)
    {
        // arrange
        var test = Compose($"Ok({value}).Then({name} => Ok(1).Map(x => {use}).Map(y => y + Read({name})))");
        test.Add(
            "public enum Side { Left } public struct Edge { public const int Width = 4; public struct Part { public int Id; } } "
                + "public sealed class MarkedAttribute : System.Attribute { public MarkedAttribute(Side side) { } }",
            "Side.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // C# reads these through a copy, although a method of that name can write.
    [Theory]
    [InlineData("D.Fixed.Reset() ? 1 : 0", "new Holder()")]
    [InlineData("D[0].Peek() ? 1 : 0", "new Holder()")]
    [InlineData("D.Shared[0].Reset() ? 1 : 0", "new Holder { Shared = new() { Items = new Draft[1] } }")]
    [InlineData("(1, (D, 2)) is (_, ((9, _), _)) ? 1 : 0", "Seed")]
    [InlineData("(D, x) is { Item2: 1 } ? 1 : 0", "Seed")]
    [InlineData("(D, x) is var (left, _) ? left.Id : 0", "Seed")]
    [InlineData("D is IDraft (9, _) ? 1 : 0", "Seed")]
    [InlineData("D is IDraft { Bumped: 1 } ? 1 : 0", "Seed")]
    [InlineData("false && D.Reset() ? 1 : 0", "Seed")]
    [InlineData("D is var (id, _) ? id : 0", "new Point()")]
    [InlineData("D is (9, _) ? 1 : 0", "new Point()")]
    [InlineData("D is (9, _) ? 1 : 0", "(Draft?)Seed")]
    [InlineData("D is ((9, _), _) ? 1 : 0", "(Seed, 1)")]
    // An inline array wins over an indexer extension with a ref receiver that is in scope.
    [InlineData("D[0] + D[^1] + D[x]", "new Pair()")]
    [InlineData("Sum(D)", "new Pair()")]
    [InlineData("First(D)", "new Pair()")]
    [InlineData("new List<Pair> { D }.Count", "new Pair()")]
    [InlineData("$\"{D}\".Length", "new Pair()")]
    [InlineData("{ foreach (ref readonly var id in D) { x += id; } return x; }", "new Pair()")]
    public void Generate_Should_AcceptTheUse_When_NoMemberRunsOnTheVariableItself(string use, string value)
    {
        foreach (var source in new[] { $"Ok({value})", $"Steps.Echo({value})" })
        {
            // arrange
            var test = Compose($"{source}.Then(D => Ok(1).Map(x => {use}).Map(y => y + Read(D)))");
            test.Add(
                "static class Named { extension(ref Draft draft) { public int this[string name] => ++draft.Id; } }",
                "Named.cs");

            // act
            var run = test.Run();

            // assert
            Assert.True(run.GeneratorDiagnostics.IsEmpty, $"{source}: {string.Join(", ", run.GeneratorDiagnostics)}");
            run.AssertValid();
        }
    }

    // C# calls these members on the variable itself, although the code does not name them.
    [Theory]
    [InlineData("D is int ? 1 : 0", "new Case()")]
    [InlineData("D is System.Int32 ? 1 : 0", "new Case()")]
    [InlineData("D is int id ? id : 0", "new Case()")]
    [InlineData("D is 7 ? 1 : 0", "new Case()")]
    [InlineData("D is > 5 ? 1 : 0", "new Case()")]
    [InlineData("D is string { Length: 2 } ? 1 : 0", "new Case()")]
    [InlineData("D is int { } ? 1 : 0", "new Case()")]
    [InlineData("D is not (int or string) ? 1 : 0", "new Case()")]
    [InlineData("D switch { 7 => 1, _ => 0 }", "new Case()")]
    [InlineData("{ switch (D) { case 7: return 1; default: return 0; } }", "new Case()")]
    [InlineData("{ switch (D) { case int id: return id; default: return 0; } }", "new Case()")]
    [InlineData("{ const int seven = 7; switch (D) { case seven: return 1; default: return 0; } }", "new Case()")]
    [InlineData("{ switch (D) { case Exception: return 1; default: return 0; } }", "new Open()")]
    [InlineData("(D, x) is (int, 1) ? 1 : 0", "new Case()")]
    // The union implements TryGetValue only for the interface that lists its members.
    [InlineData("D is int ? 1 : 0", "new Listed()")]
    [InlineData("(from int id in D select id).Count()", "new Rows()")]
    [InlineData("(from int id in D.Item1 select id).Count()", "(new Rows(), 1)")]
    [InlineData("(from id in Items join int other in D on id equals other select id).Count()", "new Rows()")]
    [InlineData("(from int id in D select id).Count()", "new Mark()")]
    [InlineData("(from int id in D select id).Count()", "new Veiled()")]
    // C# passes over the Cast of the struct, because it takes no type argument.
    [InlineData("(from int id in D select id).Count()", "new Plain()")]
    [InlineData("{ unsafe { fixed (int* id = D) { return *id; } } }", "new Mark()")]
    [InlineData("{ unsafe { fixed (int* id = D) { return *id; } } }", "new Overloaded()")]
    [InlineData("{ unsafe { fixed (int* id = D) { return *id; } } }", "new Veiled()")]
    [InlineData("D is (9, _) ? 1 : 0", "new Veiled()")]
    [InlineData("D.Size", "new Veiled()")]
    [InlineData("D is { Size: 1 } ? 1 : 0", "new Veiled()")]
    [InlineData("D[^1]", "new Ring()")]
    [InlineData("D[1..]", "new Ring()")]
    [InlineData("D[^2..2]", "new Ring()")]
    [InlineData("{ Index last = ^1; return D[..last]; }", "new Ring()")]
    [InlineData("D[^1]", "new Tail()")]
    // Behind the pattern for an object, C# asks the union for a tuple to match the positions.
    [InlineData("D is object and (7, _) ? 1 : 0", "new Anything()")]
    [InlineData("D is object and (7, _) ? 1 : 0", "new Tupled()")]
    [InlineData("D is object and var (id, _) ? 1 : 0", "new Anything()")]
    [InlineData("D is object and var (id, _) ? 1 : 0", "new Tupled()")]
    [InlineData("D is object and not (7, _) ? 1 : 0", "new Tupled()")]
    [InlineData("D is null or (object and (7, _)) ? 1 : 0", "new Tupled()")]
    [InlineData("D switch { object and (7, _) => 1, _ => 0 }", "new Tupled()")]
    [InlineData("{ switch (D) { case object and (7, _): return 1; default: return 0; } }", "new Anything()")]
    [InlineData("{ switch (D) { case object and var (id, _): return 1; default: return 0; } }", "new Tupled()")]
    [InlineData("(D, x) is (object and (7, _), 1) ? 1 : 0", "new Tupled()")]
    [InlineData("D is object and (7, _) ? 1 : 0", "new Parted()")]
    [InlineData("D is object and var (id, _) ? 1 : 0", "new Parted()")]
    // C# matches the Value of a union with the cases of the union, so TryGetValue runs on the union itself.
    [InlineData("D is { Value: int } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: int id } ? id : 0", "new Case()")]
    [InlineData("D is { Value: 7 } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: > 5 } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: not int } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: (string or null) } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: null or string } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: object and int } ? 1 : 0", "new Case()")]
    [InlineData("D is { HasValue: true, Value: int } ? 1 : 0", "new Case()")]
    [InlineData("D switch { { Value: int } => 1, _ => 0 }", "new Case()")]
    [InlineData("{ switch (D) { case { Value: int }: return 1; default: return 0; } }", "new Case()")]
    [InlineData("(D, x) is ({ Value: int }, 1) ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: Exception { HResult: 1 } } ? 1 : 0", "new Open()")]
    [InlineData("D is { Value: (7, _) } ? 1 : 0", "new Tupled()")]
    [InlineData("D is { Value: var (id, _) } ? 1 : 0", "new Tupled()")]
    [InlineData("D is { Value: ITuple } ? 1 : 0", "new Tupled()")]
    [InlineData("D is { Value: (7, _) } ? 1 : 0", "new Anything()")]
    // C# passes over the member of the struct, because it does not fit the call.
    [InlineData("(from int id in D select id).Count()", "new Narrow()")]
    [InlineData("(from i in Items join int id in D on i equals id select i).Count()", "new Narrow()")]
    [InlineData("(from int id in D select id).Count()", "new Bound()")]
    [InlineData("(from string id in D select id).Count()", "new Made()")]
    [InlineData("(from string id in D select id).Count()", "new Valued()")]
    [InlineData("D is (1, _) ? 1 : 0", "new Given()")]
    [InlineData("D is var (id, _) ? id : 0", "new Given()")]
    [InlineData("D switch { (1, _) => 1, _ => 0 }", "new Lent()")]
    [InlineData("D is var (id, _) ? id : 0", "new Lent()")]
    [InlineData("D[^1]", "new LongLength()")]
    [InlineData("D[^1]", "new StaticLength()")]
    [InlineData("D[^1]", "new FieldLength()")]
    [InlineData("D[^1]", "new SetLength()")]
    [InlineData("D[^1]", "new HiddenLength()")]
    [InlineData("D[^1]", "new RefLength()")]
    // The case can hold the type of the pattern: a base type, an interface, an array or any object.
    [InlineData("D is InvalidOperationException ? 1 : 0", "new Open()")]
    [InlineData("D is 7 ? 1 : 0", "new Open()")]
    [InlineData("D is not int[] ? 1 : 0", "new Open()")]
    [InlineData("D is IDisposable ? 1 : 0", "new Anything()")]
    [InlineData("D is int ? 1 : 0", "new Maybe()")]
    [InlineData("{ bool Is<T>() where T : Exception => D is T; return Is<Exception>() ? 1 : 0; }", "new Open()")]
    public void Generate_Should_RejectTheWrite_When_CSharpCallsAWritingMemberOnTheVariable(string use, string value)
    {
        string[] forms =
        [
            "({0} is var D ? Steps.Number(1) : Steps.Number(0)).Map(x => {1}).Map(y => y + Read(D))",
            "Steps.Echo({0}).Then(D => Ok(1).Map(x => {1}).Map(y => y + Read(D)))"
        ];
        foreach (var form in forms)
        {
            // arrange
            var test = Compose(string.Format(CultureInfo.InvariantCulture, form, value, use));
            AddCalledMembers(test);

            // act
            var run = test.Run();

            // assert
            var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
            Assert.True(rejection.Id == "FOAM201", $"{form}: {rejection}");
            Assert.Contains("writes 'D'", rejection.GetMessage());
        }
    }

    // The index has no type before the factories exist, so it can be a position from the end.
    [Theory]
    [InlineData("Ok(new Tail())")]
    [InlineData("Steps.Echo(new Tail())")]
    public void Generate_Should_RejectTheWrite_When_TheIndexOfAFactoryNeedsTheLength(string source)
    {
        // arrange
        var test = Compose(
            $"Steps.Echo(^1).Then(last => {source}.Then(D => Ok(1).Map(x => D[last]).Map(y => y + Read(D))))");
        AddCalledMembers(test);

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains("writes 'D'", rejection.GetMessage());
    }

    // A dynamic value can hold every type, so C# asks this case for each of them.
    [Fact]
    public void Generate_Should_RejectTheWrite_When_TheCaseOfAUnionIsDynamic()
    {
        // arrange
        var test = Compose("Steps.Echo(new Any()).Then(D => Ok(1).Map(x => D is int ? 1 : 0).Map(y => y + Read(D)))");
        test.Add(
            """
            [System.Runtime.CompilerServices.Union]
            public struct Any
            {
                public int Id;
                public Any(dynamic id) { }
                public Any(int id) { }
                public object Value => 7;
                public bool HasValue => true;
                public bool TryGetValue(out dynamic id) { id = ++Id; return true; }
            }
            """,
            "Any.cs");

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains("writes 'D'", rejection.GetMessage());
    }

    // C# reads the length from either property. Only one of the names belongs to an extension in this compilation.
    [Theory]
    [InlineData("Length")]
    [InlineData("Count")]
    public void Generate_Should_RejectTheWrite_When_OneExtensionGivesTheLength(string name)
    {
        foreach (var source in new[] { "Ok(new Row())", "Steps.Echo(new Row())" })
        {
            // arrange
            var test = Compose($"{source}.Then(D => Ok(1).Map(x => D[^1]).Map(y => y + Read(D)))");
            test.Add(
                $$"""
                public struct Row { public int Id; public readonly int this[int index] => 0; }
                public static class RowExtensions
                {
                    extension(ref Row row) { public int {{name}} => ++row.Id; }
                }
                """,
                "Row.cs");

            // act
            var run = test.Run();

            // assert
            var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
            Assert.True(rejection.Id == "FOAM201", $"{source}: {rejection}");
            Assert.Contains("writes 'D'", rejection.GetMessage());
        }
    }

    // The struct and the extension declare the same name, and no other extension gives a length. C# takes the member of
    // the struct when it is an int property, and passes over any other.
    [Theory]
    [InlineData("public readonly ref int Length => ref RowExtensions.Size;", true)]
    [InlineData("public readonly ref readonly int Length => ref RowExtensions.Size;", true)]
    [InlineData("public readonly long Length => 3;", true)]
    [InlineData("public static int Length => 3;", true)]
    [InlineData("public int Length;", true)]
    [InlineData("public readonly int Length => 3;", false)]
    public void Generate_Should_RejectTheWrite_When_CSharpPassesOverTheOwnLength(string member, bool writes)
    {
        (string Body, string Id)[] forms =
        [
            ("Ok(new Row()).Then(D => Ok(1).Map(x => {0}).Map(y => y + Read(D)))", "FOAM201"),
            ("Steps.Echo(new Row()).Then(D => Ok(1).Map(x => {0}).Map(y => y + Read(D)))", "FOAM201"),
            (
                "Ok(new Row()).Then(D => Steps.Vet(D).Then(_ => (D is var T && {0} == 0 ? Ok(1) : Ok(0))"
                    + ".Then(x => Steps.Release(T))))",
                "FOAM401")
        ];
        foreach (var name in new[] { "Length", "Count" })
        {
            foreach (var index in new[] { "^1", "1.." })
            {
                foreach (var (form, id) in forms)
                {
                    // arrange
                    var variable = id == "FOAM401" ? "T" : "D";
                    var body = string.Format(CultureInfo.InvariantCulture, form, $"{variable}[{index}]");
                    var test = Compose(body);
                    test.Add(
                        $$"""
                        using Foam;
                        public struct Row
                        {
                            public int Id;
                            {{member.Replace("Length", name, StringComparison.Ordinal)}}
                            public readonly int this[int index] => 0;
                            public readonly int Slice(int start, int length) => 0;
                        }
                        public static class RowExtensions
                        {
                            public static int Size = 3;
                            extension(ref Row row) { public int {{name}} => 3 + 0 * ++row.Id; }
                        }
                        [Step] public sealed partial record Vet([Ensures<Writable>] Row Value) { private static bool IsWritable([Proves<Writable>] Row value) => true; private IStep<Unit> Execute() => IsWritable(Value) ? Flow.Ok() : Flow.Error("unchecked"); }
                        [Step] public partial record Release([Requires<Writable>] Row Value) { private int Execute() => 1; }
                        """,
                        "Row.cs");

                    // act
                    var run = test.Run();

                    // assert
                    var ids = run
                        .GeneratorDiagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)
                        .Select(static d => d.Id);
                    Assert.True(ids.SequenceEqual(writes ? [id] : []), $"{name}, {body}: {string.Join(", ", ids)}");
                    if (!writes)
                    {
                        run.AssertValid();
                    }
                }
            }
        }
    }

    // C# does not call a member here, or it calls one that is readonly or that runs on a copy.
    [Theory]
    [InlineData("D is int ? 1 : 0", "new Known()")]
    [InlineData("{ switch (D) { case 7: return 1; default: return 0; } }", "new Known()")]
    [InlineData("D is int id ? id : 0", "new Shape(4)")]
    [InlineData("D is null ? 1 : 0", "new Case()")]
    [InlineData("{ switch (D) { case null: return 1; default: return 0; } }", "new Case()")]
    [InlineData("D is { } ? 1 : 0", "new Case()")]
    [InlineData("D is int ? 1 : 0", "(Case?)new Case()")]
    [InlineData("D.Item1 is int ? 1 : 0", "(new Case(), 1)")]
    [InlineData("D is (int, 1) ? 1 : 0", "(new Case(), 1)")]
    [InlineData("(from id in D select id).Count()", "new Rows()")]
    [InlineData("(from int id in D select id).Count()", "new Steady()")]
    [InlineData("(from int id in D select id).Count()", "new Skipping()")]
    [InlineData("(from int id in D join int other in D on id equals other select id).Count()", "new object[] { 1 }")]
    [InlineData("{ unsafe { fixed (int* id = D) { return *id; } } }", "new Pinned()")]
    [InlineData("{ unsafe { fixed (int* id = D) { return *id; } } }", "new[] { 1 }")]
    [InlineData("D is [_, .. _] ? 1 : 0", "Seed")]
    [InlineData("D is [_, .. (var _)] ? 1 : 0", "Seed")]
    [InlineData("D[0] + D[..2] + D[0..x]", "new Ring()")]
    [InlineData("D[^1]", "new Line()")]
    [InlineData("D[^1] + D[0]", "new Pair()")]
    // The member of the struct fits the call, so it wins over the extension.
    [InlineData("(from int id in D select id).Count()", "new Fitting()")]
    [InlineData("D is (1, _) ? 1 : 0", "new Fitting()")]
    [InlineData("D is var (id, _) ? id : 0", "new Fitting()")]
    [InlineData("D[^1]", "new Fitting()")]
    // The union has no writing case for the type of the pattern.
    [InlineData("D is object ? 1 : 0", "new Case()")]
    [InlineData("D is object id ? id.GetHashCode() : 0", "new Anything()")]
    [InlineData("D is not IFormattable ? 1 : 0", "new Case()")]
    [InlineData("D is string ? 1 : 0", "new Open()")]
    [InlineData("D is Random ? 1 : 0", "new Open()")]
    [InlineData("D is string ? 1 : 0", "new Maybe()")]
    [InlineData("D is int[] ? 1 : 0", "new Maybe()")]
    [InlineData("D is string ? 1 : 0", "new Counting()")]
    // The positions belong to the union or to its case, so C# does not ask for a tuple.
    [InlineData("D is (7, _) ? 1 : 0", "new Parted()")]
    [InlineData("D is var (id, _) ? id : 0", "new Parted()")]
    [InlineData("D switch { (7, _) => 1, _ => 0 }", "new Parted()")]
    [InlineData("(D, x) is ((7, _), 1) ? 1 : 0", "new Parted()")]
    [InlineData("(D, x) is var ((id, _), _) ? id : 0", "new Parted()")]
    [InlineData("D is Point and (7, _) ? 1 : 0", "new Placed()")]
    [InlineData("D is Point and var (id, _) ? id : 0", "new Placed()")]
    [InlineData("D is Point (7, _) ? 1 : 0", "new Placed()")]
    [InlineData("D is { Value: null } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: not null } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: { } id } ? id.GetHashCode() : 0", "new Case()")]
    [InlineData("D is { Value: var id } ? id!.GetHashCode() : 0", "new Case()")]
    [InlineData("D is { Value: object } ? 1 : 0", "new Case()")]
    [InlineData("D is { Id: 7 } ? 1 : 0", "new Case()")]
    [InlineData("D is { Value: int } ? 1 : 0", "new Known()")]
    [InlineData("D is { Value: int } ? 1 : 0", "new Shape(4)")]
    [InlineData("D is { Value: string } ? 1 : 0", "new Open()")]
    [InlineData("D.Item1 is { Value: int } ? 1 : 0", "(new Case(), 1)")]
    // The struct has a TryGetValue, but it is not a union.
    [InlineData("D is IDisposable id ? 1 : 0", "new Probe()")]
    public void Generate_Should_AcceptTheUse_When_CSharpCallsNoWritingMemberOnTheVariable(string use, string value)
    {
        foreach (var source in new[] { $"Ok({value})", $"Steps.Echo({value})" })
        {
            // arrange
            var test = Compose($"{source}.Then(D => Ok(1).Map(x => {use}).Map(y => y + Read(D)))");
            AddCalledMembers(test);

            // act
            var run = test.Run();

            // assert
            Assert.True(run.GeneratorDiagnostics.IsEmpty, $"{source}: {string.Join(", ", run.GeneratorDiagnostics)}");
            run.AssertValid();
        }
    }

    // The inline array comes from a generated factory, so C# does not know yet that it converts to a Span<T>. In the
    // last rows the receiver comes from one too, so the called method is not known either.
    [Theory]
    [InlineData("Fill(D)")]
    [InlineData("Fill(values: D)")]
    [InlineData("Store(value: 5, values: D)")]
    [InlineData("{ Span<int> ids = D; return ids[0] = 5; }")]
    [InlineData("new Filler().Fill(D)")]
    [InlineData("new Filler()[D]")]
    [InlineData("new Filler() + D")]
    [InlineData("new Fillers { D }.Count")]
    [InlineData("new Fillers { { D } }.Count")]
    [InlineData("Print($\"{D}\")")]
    [InlineData("Size([with(D), 1])")]
    [InlineData("filler.Fill(D)")]
    [InlineData("filler + D")]
    [InlineData("Print(filler, $\"{D}\")")]
    public void Generate_Should_RejectTheWrite_When_AnInlineArrayOfAFactoryCanBecomeASpan(string use)
    {
        // arrange
        var test = Compose(
            "Steps.Echo(new Filler()).Then(filler => Steps.Echo(new Pair()).Then(D => "
                + $"Ok(1).Map(x => {use}).Map(y => y + D[0])))");

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains("writes 'D'", rejection.GetMessage());
    }

    // The condition checks a value and then changes the variable that carries it.
    [Theory]
    [InlineData("T.Reset()")]
    [InlineData("(T!).Reset()")]
    [InlineData("T.Clear()")]
    [InlineData("T is (9, _)")]
    [InlineData("T is { Bumped: 2 }")]
    [InlineData("T[1..] > 0")]
    [InlineData("(T.Id = 9) == 9")]
    [InlineData("Replace(out T!)")]
    [InlineData("T is var (id, _)")]
    [InlineData("(T, 1) is var ((id, _), _)")]
    [InlineData("new[] { T.Id = 9 }.Length == 1")]
    public void Generate_Should_RequireTheCheck_When_TheConditionChangesTheCheckedStruct(string change)
    {
        foreach (var body in ComposeAroundCheck(change))
        {
            // arrange
            var test = Compose(body);

            // act
            var run = test.Run();

            // assert
            var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
            Assert.True(rejection.Id == "FOAM401", $"{body}: {rejection}");
        }
    }

    [Theory]
    [InlineData("T.IsFirst")]
    [InlineData("T.Peek()")]
    [InlineData("T.Look()")]
    [InlineData("T[0] > 0")]
    [InlineData("T is { IsFirst: true }")]
    [InlineData("T is (_, _) { Id: 1 }")]
    public void Generate_Should_KeepTheCheck_When_TheConditionOnlyReadsTheCheckedStruct(string read)
    {
        foreach (var body in ComposeAroundCheck(read))
        {
            // arrange
            var test = Compose(body);

            // act
            var run = test.Run();

            // assert
            Assert.True(run.GeneratorDiagnostics.IsEmpty, $"{body}: {string.Join(", ", run.GeneratorDiagnostics)}");
            run.AssertValid();
        }
    }

    [Fact]
    public void Generate_Should_RequireTheCheck_When_TheConditionWritesAReferenceToTheCheckedStruct()
    {
        // arrange
        var test = Compose(
            "Steps.Admit(Seed).Then(_ => (Seed is var T && (Unsafe.AsRef(in T).Id = 1) == 1 ? Ok(1) : Ok(0))"
                + ".Then(x => Steps.Publish(T)))");

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", rejection.Id);
    }

    // The value comes from a generated factory, so the plan decides with the paths that its type lists.
    [Theory]
    [InlineData("T[0].Reset()", "new Holder()", "Holder")]
    [InlineData("T.Self.Self.Reset()", "new Holder()", "Holder")]
    [InlineData("T.Self.Self.Self.Inner.Reset()", "new Holder()", "Holder")]
    // The list also ends where a ref leads back to the same type, so a readonly method behind that end counts.
    [InlineData("T.Self.Self.Peek()", "new Holder()", "Holder")]
    [InlineData("Fill(T) == 5", "new Pair()", "Pair")]
    [InlineData("Fill(D[0] == 0 ? T : default(Span<int>)) == 5", "new Pair()", "Pair")]
    [InlineData("((Purse)T).Sum == 0", "new Pair()", "Pair")]
    [InlineData("(D[0] == 0 ? T : new Purse()).Sum == 0", "new Pair()", "Pair")]
    [InlineData("((Coin)T).Sum == 0", "new Pair()", "Pair")]
    [InlineData("new Filler() + T == 5", "new Pair()", "Pair")]
    [InlineData("Spend(T) == 0", "new Pair()", "Pair")]
    [InlineData("new[] { T, new Purse() }.Length == 2", "new Pair()", "Pair")]
    [InlineData("(D[0] == 0 ? T : D[0] == 1 ? new Purse() : T).Sum == 0", "new Pair()", "Pair")]
    [InlineData("(D[0] switch { 0 => T, _ => new Purse() }).Sum == 0", "new Pair()", "Pair")]
    [InlineData("new List<Purse> { T }.Count == 1", "new Pair()", "Pair")]
    [InlineData("T is var (id, _)", "new Mark()", "Mark")]
    [InlineData("T is int", "new Case()", "Case")]
    [InlineData("T switch { 7 => true, _ => false }", "new Case()", "Case")]
    [InlineData("T is > 5 and < 9", "new Listed()", "Listed")]
    [InlineData("T is { Value: int }", "new Case()", "Case")]
    [InlineData("T is { Value: (7, _) }", "new Tupled()", "Tupled")]
    [InlineData("(from int id in T select id).Count() == 1", "new Rows()", "Rows")]
    [InlineData("(from int id in T select id).Count() == 1", "new Mark()", "Mark")]
    [InlineData("T.Size == 1", "new Veiled()", "Veiled")]
    [InlineData("T[^1] == 0", "new Ring()", "Ring")]
    [InlineData(
        "T.In.In.In.In.In.In.Peek()",
        "new Box<Box<Box<Box<Box<Box<Draft>>>>>>()",
        "Box<Box<Box<Box<Box<Box<Draft>>>>>>")]
    [InlineData(
        "Fill(T.In.In.In.In.In.In) == 5",
        "new Box<Box<Box<Box<Box<Box<Pair>>>>>>()",
        "Box<Box<Box<Box<Box<Box<Pair>>>>>>")]
    [InlineData("T is InvalidOperationException", "new Open()", "Open")]
    [InlineData("T is IDisposable", "new Anything()", "Anything")]
    public void Generate_Should_RequireTheCheck_When_TheConditionChangesAValueOfAFactory(
        string change,
        string value,
        string type)
    {
        // arrange
        var test = ComposeAroundVet(change, value, type);

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", rejection.Id);
    }

    // The query can also run after the copies took the value.
    [Fact]
    public void Generate_Should_RequireTheCheck_When_AQueryOfTheConditionConvertsItsResult()
    {
        // arrange
        var test = ComposeAroundVet("(from id in new Till() select T).Sum == 0", "new Pair()", "Pair");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM201", "FOAM401"], run.GeneratorDiagnostics.Select(static d => d.Id).Order());
    }

    [Theory]
    [InlineData("T.Self.Peek()", "new Holder()", "Holder")]
    [InlineData("T.Self.Self.Inner.Id == 0", "new Holder()", "Holder")]
    [InlineData("T.Item1.Item1.Item1.Peek()", "(((Seed, 1), 2), 3)", "(((Draft, int), int), int)")]
    [InlineData("Sum(T) == 0", "new Pair()", "Pair")]
    [InlineData("((Pair)T)[0] == 0", "new Pair()", "Pair")]
    [InlineData("new[] { T, new Pair() }.Length == 2", "new Pair()", "Pair")]
    [InlineData("Sum(D[0] == 0 ? T : default) == 0", "new Pair()", "Pair")]
    [InlineData("Sum(D[0] == 0 ? T : T) == 0", "new Pair()", "Pair")]
    [InlineData("Sum(D[0] == 0 ? T : default(Pair)) == 0", "new Pair()", "Pair")]
    [InlineData("new List<Pair> { T }.Count == 1", "new Pair()", "Pair")]
    [InlineData("T.Fixed.Reset()", "new Holder()", "Holder")]
    [InlineData("T is int", "new Known()", "Known")]
    [InlineData("T is not null", "new Case()", "Case")]
    [InlineData("T is { Value: not null }", "new Case()", "Case")]
    [InlineData("T is { Value: int }", "new Known()", "Known")]
    [InlineData("(from id in T select id).Count() == 1", "new Rows()", "Rows")]
    [InlineData("T is [_, .. _]", "Seed", "Draft")]
    [InlineData("T is var (_, _)", "new Mark()", "Mark")]
    [InlineData("T[0] == 0", "new Ring()", "Ring")]
    // The list ends after five members. Behind it only an exempt method keeps the check.
    [InlineData("T.In.In.In.In.In.Peek()", "new Box<Box<Box<Box<Box<Draft>>>>>()", "Box<Box<Box<Box<Box<Draft>>>>>")]
    [InlineData(
        "T.In.In.In.In.In.In.ToString() != \"\"",
        "new Box<Box<Box<Box<Box<Box<Draft>>>>>>()",
        "Box<Box<Box<Box<Box<Box<Draft>>>>>>")]
    [InlineData(
        "T.In.In.In.In.In.In.GetHashCode() != 0",
        "new Box<Box<Box<Box<Box<Box<Draft>>>>>>()",
        "Box<Box<Box<Box<Box<Box<Draft>>>>>>")]
    [InlineData(
        "T.In.In.In.In.In.In.Equals(0)",
        "new Box<Box<Box<Box<Box<Box<Draft>>>>>>()",
        "Box<Box<Box<Box<Box<Box<Draft>>>>>>")]
    [InlineData(
        "T.In.In.In.In.In.In.Id.CompareTo(0) == 0",
        "new Box<Box<Box<Box<Box<Box<Draft>>>>>>()",
        "Box<Box<Box<Box<Box<Box<Draft>>>>>>")]
    [InlineData(
        "(System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef<int, int>(new(), T.Id) = 1) == 1",
        "new Mark()",
        "Mark")]
    [InlineData("T is IFormattable", "new Case()", "Case")]
    [InlineData("T is not string", "new Open()", "Open")]
    public void Generate_Should_KeepTheCheck_When_TheConditionOnlyReadsAValueOfAFactory(
        string read,
        string value,
        string type)
    {
        // arrange
        var test = ComposeAroundVet(read, value, type);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // No extension named Deconstruct is in scope, so only the case for an object can change the union.
    [Theory]
    [InlineData("pair is object and (7, _)", true)]
    [InlineData("pair is object and var (id, _)", true)]
    [InlineData("pair is object and not (7, _)", true)]
    [InlineData("pair switch { object and (7, _) => true, _ => false }", true)]
    [InlineData("pair is (7, _)", false)]
    [InlineData("pair is var (id, _)", false)]
    public void Generate_Should_RequireTheCheck_When_TheConditionAsksAUnionForATuple(string condition, bool changes)
    {
        string[] forms =
        [
            "Steps.Admit(Pair).Then(_ => (Pair is var pair && {0} ? Ok(1) : Ok(0)).Then(x => Steps.Publish(pair)))",
            "Steps.Admit(Pair).Then(_ => Pair is var pair && {0} ? Steps.Publish(pair).Map(r => r) : Ok(0).Map(r => r))",
            "Steps.Echo(Pair).Then(own => Steps.Admit(own).Then(_ => (own is var pair && {0} ? Ok(1) : Ok(0)).Then(x => Steps.Publish(pair))))"
        ];
        foreach (var form in forms)
        {
            // arrange
            var body = string.Format(CultureInfo.InvariantCulture, form, condition);
            var test = new CompilationTest(
                $$"""
                using Foam;
                using static Foam.Flow;
                public sealed class Writable;
                [System.Runtime.CompilerServices.Union]
                public struct Pair
                {
                    public int Id;
                    public Pair(object id) { }
                    public Pair(int id) { }
                    public object Value => (7, 1);
                    public bool HasValue => true;
                    public bool TryGetValue(out object id) { Id++; id = (7, 1); return true; }
                    public readonly void Deconstruct(out int id, out int other) { id = 7; other = 1; }
                }
                [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
                [Step] public sealed partial record Admit([Ensures<Writable>] Pair Pair) { private static bool IsWritable([Proves<Writable>] Pair pair) => true; private IStep<Unit> Execute() => IsWritable(Pair) ? Ok() : Error("unchecked"); }
                [Step] public partial record Publish([Requires<Writable>] Pair Pair) { private int Execute() => Pair.Id; }
                [Step] public partial record Report(Pair Pair) { private IStep<int> Execute() => {{body}}; }
                """);

            // act
            var run = test.Run();

            // assert
            Assert.Equal(changes ? ["FOAM401"] : [], run.GeneratorDiagnostics.Select(static d => d.Id));
        }
    }

    // An input is a property, so C# runs the method on a copy.
    [Fact]
    public void Generate_Should_KeepTheCheck_When_TheMethodRunsOnAnInput()
    {
        // arrange
        var test = Compose(
            "Steps.Admit(Seed).Then(_ => Seed.Reset() ? Steps.Publish(Seed).Map(r => r) : Ok(0).Map(r => r))");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    // The ref property leads to an ever larger construction of its own type, so a walk over the types that a value
    // can reach has no natural end.
    [Fact]
    public async Task Generate_Should_Finish_When_ARefPropertyReturnsAnEverLargerConstructionOfItsType()
    {
        // arrange
        var test = Compose("Steps.Echo(new Nest<int>()).Then(D => Ok(0).Map(x => D.Id + x).Map(y => y + D.Id))");
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var run = await Task.Run(test.Run, cancellationToken).WaitAsync(TimeSpan.FromMinutes(2), cancellationToken);

        // assert
        run.AssertValid();
    }

    // The argument has no type before the factories exist, so C# cannot choose between the overloads yet. One of
    // them can write.
    [Fact]
    public void Generate_Should_RequireTheCheck_When_TheCallThatCanWriteDoesNotResolveYet()
    {
        // arrange
        var test = Compose(
            "Steps.Number(1).Then(n => Steps.Admit(Seed).Then(_ => (Seed is var T && T.Shift(n) ? Ok(1) : Ok(0))"
                + ".Then(x => Steps.Publish(T))))");

        // act
        var run = test.Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", rejection.Id);
    }

    // The struct and the extension are in another file, so their edit must reach the composition.
    [Theory]
    [InlineData("public bool Turn() => true;", "public readonly bool Turn() => true;")]
    [InlineData(
        "} public static class Turns { public static bool Turn(this ref Sheet sheet) => true;",
        "} public static class Turns { public static bool Turn(this Sheet sheet) => true;")]
    public void Generate_Should_RefreshTheCheck_When_AnotherFileChangesWhetherTheMethodCanWrite(
        string writing,
        string reading)
    {
        // arrange
        const string path = "Sheet.cs";
        static string Declare(string member) => $"public struct Sheet {{ public int Id; {member} }}";
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            public sealed class Writable;
            [Step] public sealed partial record Admit([Ensures<Writable>] Sheet Sheet) { private static bool IsWritable([Proves<Writable>] Sheet sheet) => true; private IStep<Unit> Execute() => IsWritable(Sheet) ? Ok() : Error("unchecked"); }
            [Step] public partial record Publish([Requires<Writable>] Sheet Sheet) { private int Execute() => Sheet.Id; }
            [Step] public partial record Report(Sheet Sheet)
            {
                private IStep<int> Execute()
                    => Steps.Admit(Sheet)
                        .Then(_ => (Sheet is var draft && draft.Turn() ? Ok(1) : Ok(0)).Then(x => Steps.Publish(draft)));
            }
            """);
        test.Add(Declare(writing), path);
        var before = test.Run();

        // act
        test.Replace(path, Declare(reading));
        var isReadonly = test.Run();
        test.Replace(path, Declare(writing));
        var writesAgain = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(before.GeneratorDiagnostics).Id);
        isReadonly.AssertValid();
        Assert.Equal("FOAM401", Assert.Single(writesAgain.GeneratorDiagnostics).Id);
    }

    // No pattern gives the type of these variables before the factories exist, only the condition that declares them.
    // The type of the member that has their name must not stand in for it.
    [Theory]
    [InlineData(
        "Steps.Number(Count).Map(i => i + 1).Then(v => Count switch { 7 when Same(v, out var Field) => "
            + "Steps.Number(0).Map(x => Field + x).Map(y => y + 1), _ => Ok(0) })")]
    [InlineData(
        "Steps.Number(Count).Map(i => i + 1).Then(v => Count switch { 7 => Same(v, out var Field) ? "
            + "Steps.Number(0).Map(x => Field + x).Map(y => y + 1) : Ok(0), _ => Ok(0) })")]
    public Task Generate_Should_UseTheTypeOfTheVariable_When_AMemberHasItsName(string body)
    {
        // act
        var run = Compose(body).Run();

        // assert
        run.AssertValid();
        return AuthoredResult.AssertSameAsync<int>(run.Output, "Report", "text", 7, null, null, null, null);
    }

    // The member has the name of the variable. A copy that takes its type for the variable's loses the null.
    [Theory]
    [InlineData(
        "Text is { } Field ? Steps.Number(0).Map(x => x > 5 ? null : Field).Map(s => s == null ? 0 : 1) : Ok(0)")]
    [InlineData(
        "Text is { } Field ? Steps.Number(1).Map(x => (x > 5 ? null : Field, x)).Map(t => t.Item1 == null ? 0 : t.x)"
            + " : Ok(0)")]
    [InlineData(
        "(Text is var Field ? Steps.Number(0) : Steps.Number(1)).Map(x => x > 5 ? null : Field)"
            + ".Map(s => s == null ? 0 : 1)")]
    [InlineData("Maybe() is var Label ? Steps.Number(0).Map(x => Label).Map(s => s == null ? 1 : 0) : Ok(0)")]
    [InlineData(
        "Steps.Number(0).Map(i => Maybe()).Then(p => p is var Label ? Steps.Number(0).Map(x => Label)"
            + ".Map(s => s == null ? 1 : 0) : Ok(0))")]
    [InlineData(
        "Ok(\"outer\").Then(Q => Ok(0).Then(zero => Text is { } Q ? Steps.Number(0).Map(x => x > 5 ? null : Q)"
            + ".Map(s => s == null ? 0 : 1) : Ok(0)))")]
    // The value comes from a generated factory, so only the plan knows what the condition proves about it.
    [InlineData(
        "Steps.Say(Text).Then(v => TryEcho(v, out var Label) ? Steps.Number(0).Map(x => Label)"
            + ".Map(s => s == null ? 0 : s.Length) : Ok(0))")]
    [InlineData(
        "Steps.Say(Text).Then(v => TryEcho(v, out var Label) ? Steps.Number(0).Map(x => (Label, x))"
            + ".Map(t => t.Label == null ? 0 : t.x) : Ok(0))")]
    [InlineData(
        "Steps.Hear(Maybe()).Then(v => v is { } Label ? Steps.Number(0).Map(x => new[] { Label })"
            + ".Map(t => t[0].Length) : Ok(0))")]
    [InlineData(
        "Steps.Hear(Maybe()).Then(v => v is var Label && Label != null ? Steps.Number(0).Map(x => new[] { Label })"
            + ".Map(t => t[0].Length) : Ok(0))")]
    public void Generate_Should_KeepTheNullState_When_ACopyReadsAPatternVariable(string body)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static d => d.Id.StartsWith("CS86", StringComparison.Ordinal));
    }

    // The arm of the third body reads a member of that name. In the last body another variable has the name, so the
    // plan would call the one of the pattern `later_`.
    [Theory]
    [InlineData("(Text, Count) switch { (var text, var unread) => Steps.Number(text.Length) }", "unread")]
    [InlineData(
        "(Text, Count) switch { (var text, 3) => Steps.Number(text.Length), (_, var unread) => Steps.Number(5) }",
        "unread")]
    [InlineData("(Text, Count) switch { (var text, var Length) => Steps.Number(text.Length) }", "Length")]
    [InlineData(
        "((Text, Count) switch { (var text, var later) => Steps.Number(text.Length) }).Map(later => later + 1)",
        "later_")]
    public void Generate_Should_LeaveOutThePatternVariable_When_NothingReadsIt(string body, string name)
    {
        // arrange
        var test = Compose(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var plan = run.GetSource("Foam.PlanNodes.Report.0");
        Assert.Contains("Variable_text ", plan);
        Assert.DoesNotContain("Variable_" + name, plan);
    }

    // The value is an input, a value of Ok or a value of a generated factory, and the step that needs the check is in
    // a branch, in an arm or after the conditional.
    private static IEnumerable<string> ComposeAroundCheck(string condition)
    {
        string[] forms =
        [
            "Steps.Admit(D).Then(_ => (D is var T && {0} ? Ok(1) : Ok(0)).Then(x => Steps.Publish(T)))",
            "Steps.Admit(D).Then(_ => D is var T && {0} ? Steps.Publish(T).Map(r => r) : Ok(0).Map(r => r))",
            "Steps.Admit(D).Then(_ => D switch {{ var T when {0} => Steps.Publish(T).Map(r => r), _ => Ok(0).Map(r => r) }})"
        ];
        foreach (var form in forms)
        {
            var body = string.Format(CultureInfo.InvariantCulture, form, condition);
            yield return body.Replace("(D)", "(Seed)", StringComparison.Ordinal)
                .Replace("D is", "Seed is", StringComparison.Ordinal)
                .Replace("D switch", "Seed switch", StringComparison.Ordinal);
            yield return $"Ok(Seed).Then(D => {body})";
            yield return $"Steps.Draw(1).Then(D => {body})";
        }
    }

    private static void AddCalledMembers(CompilationTest test)
    {
        test.Add(CalledMembers, "CalledMembers.cs");
        test.SetOptions(test.Compilation.Options.WithAllowUnsafe(true));
    }

    private static CompilationTest ComposeAroundVet(string condition, string value, string type)
    {
        var test = Compose(
            $"Steps.Echo({value}).Then(D => Steps.Vet(D).Then(_ => (D is var T && {condition} ? Ok(1) : Ok(0))"
                + ".Then(x => Steps.Release(T))))");
        AddCalledMembers(test);
        test.Add(
            $$"""
            using Foam;
            [Step] public sealed partial record Vet([Ensures<Writable>] {{type}} Value) { private static bool IsWritable([Proves<Writable>] {{type}} value) => true; private IStep<Unit> Execute() => IsWritable(Value) ? Flow.Ok() : Flow.Error("unchecked"); }
            [Step] public partial record Release([Requires<Writable>] {{type}} Value) { private int Execute() => 1; }
            """,
            "Vet.cs");
        return test;
    }

    private static CompilationTest Compose(string body)
        => new(
            $$"""
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using System.Linq;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            public sealed record Denied;
            public struct Counter { public int Count; public int Next() => ++Count; }
            [Step] public partial record Number(int Value) { private int Execute() => Value; }
            [Step] public partial record Act(int Value) { private Result<Unit> Execute() => Ok(); }
            [Step] public partial record Say(string Text) { private string Execute() => Text; }
            [Step] public partial record Hear(string? Text) { private Result<string?> Execute() => Ok(Text); }
            [Step] public partial record Pass(IStep<int> Child) { private IStep<int> Execute() => Child; }
            [Step] public partial record Deny { private Result<int> Execute() => Error(new Denied()); }
            [Step] public partial record Wrap(int Left, IStep<int> Child, int Right)
            {
                private IStep<int> Execute() => Child;
            }
            public sealed class Source { public int Next() => 4; }
            public sealed class Writable;
            public sealed record Project(int Id);
            [Step] public sealed partial record CanWrite([Ensures<Writable>] Project Project)
            {
                private static bool IsWritable([Proves<Writable>] Project project) => true;

                private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error("unchecked");
            }
            [Step] public sealed partial record Approve([Ensures<Writable>] Project Project)
            {
                private static bool IsWritable([Proves<Writable>] Project project) => project.Id > 0;

                private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new Denied());
            }
            [Step] public partial record Rename([Requires<Writable>] Project Project) { private int Execute() => Project.Id; }
            [Step] public partial record RenameIf(bool Found, [Requires<Writable>] Project Project)
            {
                private int Execute() => Project.Id;
            }
            [Step] public partial record Load(int Id) { private Project Execute() => new(Id); }
            public interface IDraft { int Bumped { get; } void Deconstruct(out int id, out int other); }
            public struct Draft : IDraft
            {
                public int Id;
                public int Length => 3;
                readonly int IDraft.Bumped => 1;
                public bool IsFirst => Id == 1;
                public int this[int index] => Id;
                public int Slice(int start, int length) => ++Id;
                public bool Reset() { Id++; return true; }
                public readonly bool Peek() => true;
                public bool Shift(int by) { Id += by; return true; }
                public readonly bool Shift(string by) => true;
                public void Deconstruct(out int id, out int other) { id = ++Id; other = 0; }
                public TaskAwaiter<int> GetAwaiter() { Id++; return Task.FromResult(1).GetAwaiter(); }
                public IEnumerator<int> GetEnumerator() { yield return Id; }
                [UnscopedRef] public ref int GetPinnableReference() { Id++; return ref Id; }
            }
            public struct Holder
            {
                public Draft Inner;
                public Counter Counter;
                public Shared Shared;
                public readonly Draft Fixed;
                [UnscopedRef] public ref Draft Direct => ref Inner;
                [UnscopedRef] public ref Draft this[int index] => ref Inner;
                [UnscopedRef] public ref Counter this[string name] => ref Counter;
                [UnscopedRef] public ref Holder Self => ref this;
                public bool Reset() => Inner.Reset();
                public readonly bool Peek() => true;
            }
            public struct Shared { public Draft[] Items; public readonly ref Draft this[int index] => ref Items[index]; }
            public struct Mark { public int Id; }
            public struct Box<T> { public T In; }
            public readonly record struct Point(int X, int Y);
            [InlineArray(2)] public struct Pair { public int First; }
            public struct Purse
            {
                public int Sum;
                public static implicit operator Purse(Span<int> values) { values[0] = 5; return new(); }
            }
            public class Wallet
            {
                public int Sum;
                public static explicit operator Wallet(Span<int> values) { values[0] = 5; return new Coin(); }
            }
            public sealed class Coin : Wallet;
            public sealed class Till
            {
                public int Sum;
                public Till Select(Func<int, Purse> read) { Sum = read(1).Sum; return this; }
            }
            public struct Filler
            {
                public readonly int this[Span<int> values] => values[0] = 5;
                public readonly int Fill(Span<int> values) => values[0] = 5;
                public static int operator +(Filler filler, Span<int> values) => values[0] = 5;
            }
            public sealed class Fillers : List<int>
            {
                public Fillers() { }
                public Fillers(Span<int> values) => Add(values[0] = 5);
                public void Add(Span<int> values) => Add(values[0] = 5);
            }
            [InterpolatedStringHandler]
            public ref struct Printer
            {
                public Printer(int literals, int holes) { }
                public void AppendFormatted(Span<int> values) => values[0] = 5;
            }
            public struct Nest<T> { public Nest<Nest<T>>[] Items; public ref Nest<Nest<T>> Down => ref Items[0]; public int Id; }
            public static class DraftExtensions
            {
                public static bool Clear(this ref Draft draft) => draft.Reset();
                public static bool Look(this Draft draft) => true;
                public static void Deconstruct(this ref Mark mark, out int id, out int other) { id = ++mark.Id; other = 0; }
                extension(ref Draft draft) { public int Bumped => ++draft.Id; }
            }
            [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Draw(int Id) { private Draft Execute() => new() { Id = Id }; }
            [Step] public sealed partial record Admit([Ensures<Writable>] Draft Draft) { private static bool IsWritable([Proves<Writable>] Draft draft) => true; private IStep<Unit> Execute() => IsWritable(Draft) ? Ok() : Error("unchecked"); }
            [Step] public partial record Publish([Requires<Writable>] Draft Draft) { private int Execute() => Draft.Id; }
            [Step] public partial record Report(
                string Text,
                int Count,
                int[] Items,
                Project Target,
                Project Other,
                Draft Seed)
            {
                private static Action kept = () => { };
                private string Field => "member";
                private string? Label => "member";
                private int Num => 99;

                private static bool Keep(Action action) { kept = action; return true; }
                private static int Fire(int value) { kept(); return value; }
                private static int Call(Func<int> read) => read();
                private static string? Maybe() => null;
                private static bool TryEcho(string text, out string? echo) { echo = text; return true; }
                private static bool Same<T>(T value, out T same) { same = value; return true; }
                private static bool Replace(out Draft draft) { draft = new() { Id = 9 }; return true; }
                private static int Copy(in int value) => value;
                private static int Swap(ref int value) => value = 5;
                private static int Fill(Span<int> values) => values[0] = 5;
                private static int Store(Span<int> values, int value) => values[0] = value;
                private static int Size(Fillers fillers) => fillers.Count;
                private static int Print(Printer text) => 1;
                private static int Print(Filler filler, Printer text) => 1;
                private static int First(ReadOnlySpan<int> values) => values[0];
                private static int Sum(Pair pair) => pair[0] + pair[1];
                private static int Spend(Purse purse) => purse.Sum;
                private static int Read<T>(T value) => value is null ? 0 : 1;
                private static bool Find(out Project project) { project = new(9); return true; }

                private static int Parse(out int value)
                {
                    value = 5;
                    return 1;
                }

                private IStep<int> Execute() => {{body}};
            }
            """);
}
