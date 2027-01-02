namespace Foam.Analyzers.Tests;

/// <summary>
/// The shapes that a dynamic value changes, without a dynamic value. The support for dynamic must not change their
/// generated text.
/// </summary>
public sealed class StaticValueTests
{
    [Theory]
    [InlineData("pattern", "(Get(4), 1) is var (x, y) && Get(y) is object z ? Take(Kind(x) + Kind(z)) : Take(1)")]
    [InlineData(
        "condition",
        "Val(new Row(4, \"four\")).Then<object?, int>((object? x) => Text != null && x is Row { Number: var n } && n > 3 ? Take(Kind(x)) : Take(Text!.Length))")]
    [InlineData("switch", "Get(4) switch { int i when Text != null => Take(i), var x => Take(Kind(x)) }")]
    public async Task Generate_Should_KeepTheGeneratedText_When_NoValueIsDynamic(string shape, string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static SExtensions;
            public sealed record Row(int Number, string? Name);
            public static partial class S
            {
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
                [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            }
            [Step] public partial record Report(string? Text)
            {
                private IStep<int> Execute() => {{body}};
                private static object? Get(int value) => value;
                private static int Kind(object? value) => 1000;
                private static int Kind(int value) => 2000 + value;
            }
            """);

        // act
        var run = test.Run();

        // assert
        await run.GetSnapshot(shape).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
