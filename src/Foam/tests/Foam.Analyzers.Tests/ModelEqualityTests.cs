using System.Reflection;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class ModelEqualityTests
{
    [Fact]
    public void Models_Should_StoreOnlyReadonlyData_When_Inspected()
    {
        // arrange
        var modelTypes = typeof(LocationInfo).Assembly.GetTypes()
            .Where(static type => type.Namespace == typeof(LocationInfo).Namespace && !type.IsEnum
                && !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false));
        Type[] compilerObjects = [typeof(Compilation), typeof(ISymbol), typeof(Location), typeof(SyntaxNode), typeof(SyntaxTree)];

        // act
        var fields = modelTypes.SelectMany(static type => type.GetFields(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));

        // assert
        Assert.All(fields, field =>
        {
            Assert.True(field.IsInitOnly, $"{field.DeclaringType}.{field.Name} is mutable.");
            Assert.DoesNotContain(compilerObjects, compilerType => compilerType.IsAssignableFrom(field.FieldType));
        });
    }
    [Fact]
    public void Operations_Should_CompareByValue_When_ChildrenAreConstructedSeparately()
    {
        // arrange
        static PlanOperationInfo Create(string factory)
            => new SequenceOperationInfo(default, new([
                new CallOperationInfo(default, "Steps.Load()", default, 0) { FactoryName = factory },
                new VariableOperationInfo(default, new("input"))
            ]))
            {
                Syntax = new() { Form = PlanForm.Query }
            };

        var original = Create("Load");

        // act
        var same = Create("Load");
        var edited = Create("Read");

        // assert
        Assert.Equal(original, same);
        Assert.Equal(original.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(original, edited);
        Assert.NotEqual(original, same with { Syntax = new() { Form = PlanForm.Pattern } });
    }

    [Fact]
    public void Mapped_Should_CompareEqual_When_OnlyPhysicalCoordinatesChange()
    {
        // arrange
        const string source = """
            #line 42 "Folder/Authored.cs"
            class Step;
            """;
        var cancellationToken = TestContext.Current.CancellationToken;
        var originalTree = CSharpSyntaxTree.ParseText(source, path: "Original.cs", cancellationToken: cancellationToken);
        var editedTree = CSharpSyntaxTree.ParseText("// A new line\n" + source, path: "Edited.cs", cancellationToken: cancellationToken);
        var originalIdentifier = Identifier(originalTree);
        var editedIdentifier = Identifier(editedTree);

        // act
        var original = LocationInfo.AtPlanSite(originalIdentifier);
        var edited = LocationInfo.AtPlanSite(editedIdentifier);

        // assert
        Assert.NotEqual(original, edited);
        Assert.Equal(editedIdentifier.SourceSpan, edited.ToLocation().SourceSpan);
        Assert.Equal(editedIdentifier.GetLineSpan(), edited.ToLocation().GetLineSpan());
        Assert.Null(LocationInfo.At(editedIdentifier).Mapped);
        Assert.Equal(original.Mapped, edited.Mapped);
        var mapped = Assert.IsType<LocationInfo>(edited.Mapped);
        Assert.Equal("Authored.cs", mapped.Path);
        Assert.Equal(42, mapped.Line);
        Assert.Equal(7, mapped.Column);

        static Location Identifier(SyntaxTree tree)
            => tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single().Identifier.GetLocation();
    }
}
