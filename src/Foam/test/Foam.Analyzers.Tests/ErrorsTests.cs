using System.Reflection;
using Microsoft.CodeAnalysis;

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

    [Fact]
    public void Descriptors_Should_BeConfigurable_When_TheyAreWarnings()
    {
        // act
        var rules = s_fields.Select(static field => (DiagnosticDescriptor)field.GetValue(null)!).ToArray();

        // assert
        // No project setting may switch off a Foam error, because the program could then run without a check.
        Assert.Contains(rules, static rule => rule.DefaultSeverity == DiagnosticSeverity.Error);
        Assert.Contains(rules, static rule => rule.DefaultSeverity == DiagnosticSeverity.Warning);
        Assert.Empty(
            rules
                .Where(static rule =>
                    rule.CustomTags.Contains(WellKnownDiagnosticTags.NotConfigurable)
                    != (rule.DefaultSeverity == DiagnosticSeverity.Error)
                )
                .Select(static rule => rule.Id));
    }
}
