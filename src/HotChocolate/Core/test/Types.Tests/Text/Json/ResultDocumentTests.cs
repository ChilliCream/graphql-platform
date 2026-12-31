using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Text.Json;

public sealed class ResultDocumentTests
{
    // Collecting a document whose constructor threw must not end the process.
    [Fact]
    public void Constructor_Should_LeaveCollectableObject_When_ArenaRentThrows()
    {
        // arrange
        var operation = CommonTestExtensions.CreateOperation();
        var arena = new ThrowingMemoryArena();

        // act
        var exception = Record.Exception(() => new ResultDocument(arena, operation, 0));
        GC.Collect();
        GC.WaitForPendingFinalizers();

        // assert
        Assert.IsType<OutOfMemoryException>(exception);
    }

    [Fact]
    public void SetObjectValue_Should_ExcludeProperty_When_SelectionIsInternal()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("item")
                    .Resolve(new Item())
                    .UseOptimizer(new InternalSelectionOptimizer()))
            .Create();
        var operation = OperationCompiler.Compile(
            "abc",
            Utf8GraphQLParser.Parse("{ item { a } }"),
            schema);
        using var document = new ResultDocument(CommonTestExtensions.CreateArena(), operation, 0);
        var item = document.Data.GetProperty("item");
        var selection = item.AssertSelection();
        var itemType = (ObjectType)selection.Type.NamedType();
        var selectionSet = operation.GetSelectionSet(selection, itemType);

        // act
        item.SetObjectValue(selectionSet);

        // assert
        var property = Assert.Single(item.EnumerateObject());
        Assert.Equal("a", property.Name);
    }

    private sealed class InternalSelectionOptimizer : ISelectionSetOptimizer
    {
        public void OptimizeSelectionSet(SelectionSetOptimizerContext context)
        {
            var field = context.TypeContext.Fields["b"];
            var fieldNode = Utf8GraphQLParser.Syntax.ParseField("b");

            context.AddSelection(
                new Selection(
                    context.NewSelectionId(),
                    "internalB",
                    SelectionPath.Root,
                    field,
                    [new FieldSelectionNode(fieldNode, default(ConditionFlags))],
                    [],
                    isProjectionRequirement: false,
                    isInternal: true,
                    resolverPipeline: context.CompileResolverPipeline(field, fieldNode)));
        }
    }

    public sealed class Item
    {
        public string A => "a";

        public string B => "b";
    }

    private sealed class ThrowingMemoryArena : IMemoryArena
    {
        public MemorySegment Rent(int size) => throw new OutOfMemoryException();

        public MemorySegment[] RentSegmentTable(int minLength) => throw new OutOfMemoryException();

        public void GrowSegmentTable(ref MemorySegment[] table) => throw new OutOfMemoryException();
    }
}
