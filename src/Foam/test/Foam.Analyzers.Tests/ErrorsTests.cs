using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class ErrorsTests
{
    [Fact]
    public void GetDescriptor_Should_ReturnTheDeclaredDescriptor_ForEveryId()
    {
        // arrange
        var fields = typeof(Errors).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(static field => field.FieldType == typeof(DiagnosticDescriptor));

        // assert
        Assert.NotEmpty(fields);
        Assert.All(fields, field =>
        {
            var descriptor = Assert.IsType<DiagnosticDescriptor>(field.GetValue(null));
            Assert.Same(descriptor, Errors.GetDescriptor(descriptor.Id));
        });
    }
}
