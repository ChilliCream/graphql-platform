using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class DiagnosticMetadataTests
{
    [Fact]
    public void Descriptors_Should_HaveDocumentation_When_DeclaredInErrors()
    {
        // arrange
        var fields = typeof(Errors).GetFields().Where(field => field.FieldType == typeof(DiagnosticDescriptor));

        // act
        var descriptors = fields.Select(field => (DiagnosticDescriptor)field.GetValue(null)!).ToArray();

        // assert
        Assert.NotEmpty(descriptors);
        Assert.All(descriptors, descriptor =>
        {
            Assert.Same(descriptor, Errors.GetDescriptor(descriptor.Id));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Description.ToString()));
            Assert.Equal($"https://chillicream.com/docs/foam/diagnostics/{descriptor.Id.ToLowerInvariant()}", descriptor.HelpLinkUri);
        });
    }

    [Fact]
    public void Create_Should_AddCatalogProperties_When_ReportingFromAnAnalyzer()
    {
        // arrange
        var descriptor = Errors.HiddenStepExecution;

        // act
        var diagnostic = FoamDiagnostic.Create(descriptor, Location.None, "Run");

        // assert
        Assert.Equal("docs/diagnostics/FOAM207.md", diagnostic.Properties["foam.docs"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
        Assert.Equal(6, diagnostic.Properties.Count);
    }

    [Fact]
    public void Equals_Should_CompareContents_When_TreesAndPropertyOrderDiffer()
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var first = CSharpSyntaxTree.ParseText("record A;", path: "A.cs", cancellationToken: token).GetRoot(token).GetLocation();
        var second = CSharpSyntaxTree.ParseText("record A;", path: "A.cs", cancellationToken: token).GetRoot(token).GetLocation();
        var moved = CSharpSyntaxTree.ParseText("record A;", path: "B.cs", cancellationToken: token).GetRoot(token).GetLocation();
        var original = Create(first, new([new("foam.step", "A"), new("foam.input", "Id")]));

        // act
        var same = Create(second, new([new("foam.input", "Id"), new("foam.step", "A")]));
        var changedLocation = Create(moved, original.Properties);
        var changedProperty = Create(second, new([new("foam.step", "A"), new("foam.input", "Name")]));

        // assert
        Assert.Equal(original, same);
        Assert.Equal(original.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(original, changedLocation);
        Assert.NotEqual(original, changedProperty);
    }

    private static DiagnosticInfo Create(Location related, DiagnosticProperties properties)
        => FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("Cannot compose the expression.").At(related).Build() with
        {
            Properties = properties
        };
}
