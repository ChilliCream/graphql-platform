using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public class ErrorsTests
{
    private static readonly FieldInfo[] s_fields =
    [
        .. typeof(Errors).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(static field => field.FieldType == typeof(DiagnosticDescriptor))
    ];

    [Fact]
    public void GetDescriptor_Should_ReturnTheDeclaredDescriptor_ForEveryId()
    {
        // assert
        Assert.NotEmpty(s_fields);
        Assert.All(s_fields, field =>
        {
            var descriptor = Assert.IsType<DiagnosticDescriptor>(field.GetValue(null));
            Assert.Same(descriptor, Errors.GetDescriptor(descriptor.Id));
        });
    }

    [Theory]
    [InlineData(WellKnownDiagnosticTags.NotConfigurable)]
    [InlineData(WellKnownDiagnosticTags.Compiler)]
    public void Descriptors_Should_HaveTheTag_When_TheyAreErrors(string tag)
    {
        // act
        var rules = ReadRules();

        // assert
        // Nothing may switch off a Foam error, because the program could then run without a check.
        Assert.Contains(rules, static rule => rule.DefaultSeverity == DiagnosticSeverity.Error);
        Assert.Contains(rules, static rule => rule.DefaultSeverity == DiagnosticSeverity.Warning);
        Assert.Empty(
            rules
                .Where(rule => rule.CustomTags.Contains(tag) != (rule.DefaultSeverity == DiagnosticSeverity.Error))
                .Select(static rule => rule.Id));
    }

    // Roslyn does not document which diagnostics ignore the attribute. This test fails if a later version changes that.
    [Fact]
    public void SuppressMessage_Should_HideOnlyTheWarnings_When_ItNamesEveryDescriptor()
    {
        // arrange
        var rules = ReadRules();
        var compilation = new CompilationTest(
            string.Join(
                "\n",
                rules.Select(static rule =>
                    $"[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"Foam\", \"{rule.Id}\")]"
                ))).Compilation;
        var site = compilation.SyntaxTrees.Single().GetRoot(TestContext.Current.CancellationToken).GetLocation();

        // act
        var diagnostics = CompilationWithAnalyzers.GetEffectiveDiagnostics(
            rules.Select(rule => Diagnostic.Create(rule, site)),
            compilation);

        // assert
        Assert.Equal(
            rules.Select(static rule => (rule.Id, rule.DefaultSeverity == DiagnosticSeverity.Warning)),
            diagnostics.Select(static issue => (issue.Id, issue.IsSuppressed)));
    }

    private static DiagnosticDescriptor[] ReadRules()
        => s_fields.Select(static field => (DiagnosticDescriptor)field.GetValue(null)!).ToArray();
}
