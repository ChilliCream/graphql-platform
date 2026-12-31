using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# calls Deconstruct for a positional pattern only when it needs one of the parts. Every Deconstruct here counts its
/// calls in the variable, so each row shows in plain C# whether the pattern writes.
/// </summary>
public sealed class DiscardedPositionTests
{
    private const string Types = """
        using System;
        using System.Runtime.CompilerServices;
        using Foam;
        using static Foam.Flow;
        public struct Spot
        {
            public int Id;
            public void Deconstruct(out int left, out int right) { Id++; left = 7; right = 1; }
        }
        public struct Mark { public int Id; }
        public static class MarkExtensions
        {
            public static void Deconstruct(this ref Mark mark, out int left, out int right) { mark.Id++; left = 7; right = 1; }
        }
        public sealed class Item { public void Deconstruct(out int left, out int right) { left = 7; right = 1; } }
        public struct Holder<T>
        {
            public int Id;
            public void Deconstruct(out T left, out int right) { Id++; left = default!; right = 1; }
        }
        [Union]
        public struct Choice
        {
            public int Id;
            public Choice(object id) { }
            public Choice(int id) { }
            public object Value => (7, 1);
            public bool HasValue => true;
            public bool TryGetValue(out object id) { Id++; id = (7, 1); return true; }
            public void Deconstruct(out int left, out int right) { Id++; left = 7; right = 1; }
        }
        """;

    [Theory]
    [InlineData("D is (_, _) ? 1 : 0", "Spot")]
    [InlineData("D is var (_, _) ? 1 : 0", "Spot")]
    [InlineData("D is (var _, (_)) ? 1 : 0", "Spot")]
    [InlineData("D is (left: _, right: _) ? 1 : 0", "Spot")]
    [InlineData("D is Spot (_, _) ? 1 : 0", "Spot")]
    [InlineData("D is (_, _) { Id: 5 } ? 1 : 0", "Spot")]
    [InlineData("D is (_, _) spot ? spot.Id + 1 : 0", "Spot")]
    [InlineData("D is (_, _) and { Id: 0 } ? 1 : 0", "Spot")]
    [InlineData("D switch { (_, _) when x > 5 => 1, _ => 2 }", "Spot")]
    [InlineData("{ switch (D) { case var (_, _): return 1; } }", "Spot")]
    [InlineData("(D, x) is ((_, _), 0) ? 1 : 0", "Spot")]
    [InlineData("(D, x) is var ((_, _), other) ? other + 1 : 0", "Spot")]
    [InlineData("D is (_, _) ? 1 : 0", "Mark")]
    [InlineData("D is var (_, _) ? 1 : 0", "Mark")]
    [InlineData("D is (_, _) ? 1 : 0", "Holder<Item>")]
    [InlineData("D is var (_, _) ? 1 : 0", "Choice")]
    public async Task Generate_Should_AcceptThePattern_When_EveryPartIsADiscard(string use, string type)
    {
        AssertPlainWrites(use, type, writes: false);
        await AssertSameAsync($"Ok(new {type}())", use, type);
        await AssertSameAsync($"S.Echo(new {type}())", use, type);
    }

    [Theory]
    [InlineData("D is ((_, _), _) ? 1 : 0", "Holder<(int, int)>")]
    [InlineData("D is var ((_, _), _) ? 1 : 0", "Holder<Spot>")]
    [InlineData("D is (var (_, _), _) ? 1 : 0", "Holder<Spot>")]
    [InlineData("D is (((_, _), _), _) ? 1 : 0", "Holder<Holder<Spot>>")]
    public async Task Generate_Should_AcceptThePattern_When_ANestedPartCannotBeNull(string use, string type)
    {
        AssertPlainWrites(use, type, writes: false);
        await AssertSameAsync($"Ok(new {type}())", use, type);

        // The type of the part is not known before the factories exist.
        AssertRejected($"S.Echo(new {type}())", use, type);
    }

    [Theory]
    [InlineData("D is (7, _) ? 1 : 0", "Spot")]
    [InlineData("D is (var left, _) ? left : 0", "Spot")]
    [InlineData("D is var (_, right) ? right : 0", "Spot")]
    [InlineData("D is (7, _) { Id: 5 } ? 1 : 0", "Spot")]
    [InlineData("D is (_, _) and (7, _) ? 1 : 0", "Spot")]
    [InlineData("D switch { (7, _) => 1, (_, _) => 2 }", "Spot")]
    [InlineData("(D, x) is ((7, _), 0) ? 1 : 0", "Spot")]
    [InlineData("D is (_, 1) ? 1 : 0", "Mark")]
    // C# compares a part with null, although the pattern then discards it.
    [InlineData("D is (Item _, _) ? 1 : 0", "Holder<Item>")]
    [InlineData("D is ((_, _), _) ? 1 : 0", "Holder<Item>")]
    [InlineData("D is var ((_, _), _) ? 1 : 0", "Holder<Item>")]
    [InlineData("D is ((_, _), _) ? 1 : 0", "Holder<object>")]
    [InlineData("D is ((_, _), _) ? 1 : 0", "Holder<(int, int)?>")]
    [InlineData("D is ((_, (_, _)), _) ? 1 : 0", "Holder<(int, Item)>")]
    [InlineData("D is (Choice (_, _), _) ? 1 : 0", "Holder<Choice>")]
    // The nested pattern uses the part.
    [InlineData("D is ((_, _) { Id: 0 }, _) ? 1 : 0", "Holder<Spot>")]
    [InlineData("D is ((_, _) spot, _) ? spot.Id : 0", "Holder<Spot>")]
    // Behind the pattern for an object, C# asks the union for a tuple.
    [InlineData("D is object and (_, _) ? 1 : 0", "Choice")]
    [InlineData("D is object and var (_, _) ? 1 : 0", "Choice")]
    public void Generate_Should_RejectThePattern_When_CSharpNeedsAPart(string use, string type)
    {
        AssertPlainWrites(use, type, writes: true);
        AssertRejected($"Ok(new {type}())", use, type);
        AssertRejected($"S.Echo(new {type}())", use, type);
    }

    [Theory]
    [InlineData("D is (int _, _) ? 1 : 0")]
    [InlineData("D is (int, _) ? 1 : 0")]
    public void Generate_Should_RejectThePattern_When_APartNamesItsType(string use)
    {
        AssertPlainWrites(use, "Spot", writes: false);
        AssertRejected("Ok(new Spot())", use, "Spot");
        AssertRejected("S.Echo(new Spot())", use, "Spot");
    }

    private static async Task AssertSameAsync(string source, string use, string type)
    {
        foreach (var level in new[] { OptimizationLevel.Debug, OptimizationLevel.Release })
        {
            // arrange
            var test = Compose(source, use, type);
            test.SetOptions(test.Compilation.Options.WithOptimizationLevel(level));

            // act
            var run = test.Run();

            // assert
            Assert.True(run.GeneratorDiagnostics.IsEmpty, $"{source}: {string.Join(", ", run.GeneratorDiagnostics)}");
            run.AssertValid();
            await AuthoredResult.AssertSameAsync<int>(run.Output, "Report");
        }
    }

    private static void AssertRejected(string source, string use, string type)
    {
        // act
        var run = Compose(source, use, type).Run();

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics, static d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains("writes 'D'", rejection.GetMessage());
    }

    private static void AssertPlainWrites(string use, string type, bool writes)
    {
        foreach (var level in new[] { OptimizationLevel.Debug, OptimizationLevel.Release })
        {
            var test = new CompilationTest(
                $$"""
                {{Types}}
                public static class Plain
                {
                    public static int Run()
                    {
                        var D = new {{type}}();
                        Func<int, int> match = x => {{use}};
                        match(0);
                        return D.Id;
                    }
                }
                """);
            using var image = new MemoryStream();
            var emitted = test.Compilation
                .WithOptions(test.Compilation.Options.WithOptimizationLevel(level))
                .Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join(", ", emitted.Diagnostics));
            image.Position = 0;
            var loadContext = new AssemblyLoadContext(nameof(DiscardedPositionTests), isCollectible: true);
            try
            {
                var plain = loadContext.LoadFromStream(image).GetType("Plain", throwOnError: true)!;
                Assert.Equal(writes ? 1 : 0, plain.GetMethod("Run")!.Invoke(null, null));
            }
            finally
            {
                loadContext.Unload();
            }
        }
    }

    private static CompilationTest Compose(string source, string use, string type)
        => new(
            $$"""
            {{Types}}
            public static partial class S
            {
                [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
            }
            [Step] public partial record Report
            {
                private IStep<int> Execute()
                    => {{source}}.Then(D => Ok(0).Map(x => {{use}}).Map(y => y * 100 + D.Id));
            }
            """);
}
