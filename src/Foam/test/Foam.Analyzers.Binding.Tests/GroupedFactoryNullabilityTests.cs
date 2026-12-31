using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GroupedFactoryNullabilityTests
{
    public static MatrixTheoryData<string, bool> Cases
        => new(
            [
                "Wrapper",
                "Class",
                "NullableClass",
                "NotNull",
                "Struct",
                "TwoParameters",
                "Chained",
                "Echo",
                "Nested",
                "Disabled"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Emit_Should_PreserveNullableWarnings_When_AGenericGroupedFactoryIsImported(
        string shape,
        bool metadataOnly)
    {
        // arrange
        const string wrapper = """
            [Step] public sealed partial record Make<T>(IStep<T> Next, string Label)
            {
                private IStep<T> Execute() => Next;
            }
            """;
        const string leaf = """
            [Step] public sealed partial record Make<T>(Payload<T> Input, string Label) CONSTRAINT
            {
                private T Execute() => Input.Value;
            }
            """;
        var declaration = shape switch
        {
            "Class" => leaf.Replace("CONSTRAINT", "where T : class", StringComparison.Ordinal),
            "NullableClass" => leaf.Replace("CONSTRAINT", "where T : class?", StringComparison.Ordinal),
            "NotNull" => leaf.Replace("CONSTRAINT", "where T : notnull", StringComparison.Ordinal),
            "Struct" => leaf.Replace("CONSTRAINT", "where T : struct", StringComparison.Ordinal),
            "Echo" => "[Step] public sealed partial record Make<T>(T Value) { private T Execute() => Value; }",
            "TwoParameters" => """
                [Step] public sealed partial record Make<T, TLabel>(IStep<T> Next, TLabel Label, string Key)
                {
                    private IStep<T> Execute() => Next;
                }
                """,
            _ => wrapper
        };
        var group = shape == "Nested" ? "Catalog.S" : "S";
        var nested = shape == "Nested" ? "public static partial class Catalog { " : "";
        var directive = shape == "Disabled" ? "#nullable disable annotations" : "#nullable enable";
        var producer = new CompilationTest(
            $$"""
            {{directive}}
            using Foam;
            namespace Library
            {
                public sealed record Payload<T>(T Value);
                {{nested}}public static partial class S { {{declaration}} }{{(nested.Length == 0 ? "" : "}")}}
            }
            namespace Legacy
            {
                using Library;
                {{declaration}}
            }
            """,
            "Library",
            withImplementationOutput: true).Run();
        producer.AssertValid();
        var reference = producer.EmitReference(metadataOnly: metadataOnly);
        var factoryClass = group.Replace('.', '_') + "Extensions";
        var calls = shape switch
        {
            "Class" or "NullableClass" or "NotNull" => "Make(new Payload<string?>(null), \"label\")",
            "Struct" => "Make<int>(new Payload<int>(1), \"label\")",
            "Echo" => "Make(default(string?))",
            "TwoParameters" => "Make(Flow.Ok<string?>(null), default(string?), \"key\")",
            _ => "Make(Flow.Ok<string?>(null), \"label\")"
        };
        var grouped = shape == "Chained" ? "Flow.Ok<string?>(null).Make(\"label\")" : calls;
        var use = shape == "Struct" ? "" : ".Length";
        string[] expected = shape switch
        {
            "Class" => ["CS8602", "CS8634"],
            "NotNull" => ["CS8602", "CS8714"],
            "Struct" => [],
            "Wrapper" => ["CS8602", "CS8619", "CS8625"],
            _ => ["CS8602"]
        };

        // act
        var bare = ReadWarnings(grouped);
        var qualified = ReadWarnings(group + "." + calls);
        var topLevel = ReadWarnings("Legacy.Steps." + calls);

        // assert
        Assert.Equal(expected, bare);
        Assert.Equal(expected, qualified);
        Assert.Equal(expected, topLevel);

        string[] ReadWarnings(string call)
        {
            var extraChecks =
                shape == "Wrapper"
                    ? $$"""
                        private static IStep<string> Narrow() => {{call}};
                        private static IStep<string?> BadLabel() => {{call.Replace(
                            "\"label\"",
                            "null",
                            StringComparison.Ordinal)}};
                        """
                    : "";
            var test = new CompilationTest(
                $$"""
                using Foam;
                using Library;
                using static Library.{{factoryClass}};
                public static class Consumer
                {
                    public static void Test() => _ = Read({{call}}){{use}};
                    private static T Read<T>(IStep<T> step) => throw new System.NotSupportedException();
                    {{extraChecks}}
                }
                """,
                reference: reference);
            return test
                .Compilation.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .Select(static diagnostic => diagnostic.Id)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
    }
}
