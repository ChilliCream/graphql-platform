using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public sealed class SelectionSetIndexBuilderTests
{
    [Fact]
    public void OnMerge_Should_AdvanceNextId_When_FieldSelectionSetsAreUnregistered()
    {
        // arrange
        var builder = CreateBuilder();
        var fields = GetRootFields(
            """
            {
                a {
                    id
                }
                b {
                    id
                }
                c {
                    id
                }
            }
            """);

        // act
        builder.OnMerge(fields.Take(2));
        builder.Register(fields[2].SelectionSet!);

        var mergedId = builder.GetId(fields[0].SelectionSet!);
        var registeredId = builder.GetId(fields[2].SelectionSet!);

        // assert
        Assert.Equal(mergedId, builder.GetId(fields[1].SelectionSet!));
        Assert.NotEqual(mergedId, registeredId);
        Assert.True(builder.TryGetSelectionSet(mergedId, out var mergedSelectionSet));
        Assert.True(builder.TryGetSelectionSet(registeredId, out var registeredSelectionSet));
        Assert.Same(fields[0].SelectionSet, mergedSelectionSet);
        Assert.Same(fields[2].SelectionSet, registeredSelectionSet);
    }

    [Fact]
    public void OnMerge_Should_AdvanceNextId_When_SelectionSetsAreUnregistered()
    {
        // arrange
        var builder = CreateBuilder();
        var fields = GetRootFields(
            """
            {
                a {
                    id
                }
                b {
                    id
                }
                c {
                    id
                }
            }
            """);

        // act
        builder.OnMerge(fields.Take(2).Select(t => t.SelectionSet!));
        builder.Register(fields[2].SelectionSet!);

        var mergedId = builder.GetId(fields[0].SelectionSet!);
        var registeredId = builder.GetId(fields[2].SelectionSet!);

        // assert
        Assert.Equal(mergedId, builder.GetId(fields[1].SelectionSet!));
        Assert.NotEqual(mergedId, registeredId);
        Assert.True(builder.TryGetSelectionSet(mergedId, out var mergedSelectionSet));
        Assert.True(builder.TryGetSelectionSet(registeredId, out var registeredSelectionSet));
        Assert.Same(fields[0].SelectionSet, mergedSelectionSet);
        Assert.Same(fields[2].SelectionSet, registeredSelectionSet);
    }

    [Fact]
    public void TryGetConcreteBranchId_Should_ReturnBranchIdBeforeAndAfterScopeIsTaken_When_Registered()
    {
        // arrange
        var builder = CreateBuilder();
        var parent = GetRootFields("{ node { id } }")[0].SelectionSet!;
        var branch = GetRootFields("{ account { name } }")[0].SelectionSet!;

        builder.Register(parent);
        var parentId = builder.GetId(parent);

        builder.RegisterConcreteBranch(parentId, "Account", branch);
        var expectedBranchId = builder.GetId(branch);

        // act
        var foundBeforeTake = builder.TryGetConcreteBranchId(parentId, "Account", out var beforeId);
        var scopeTaken = builder.TryTakeConcreteBranchScope(expectedBranchId, out _);
        var foundAfterTake = builder.TryGetConcreteBranchId(parentId, "Account", out var afterId);

        // assert
        Assert.True(foundBeforeTake);
        Assert.Equal(expectedBranchId, beforeId);
        Assert.True(scopeTaken);
        Assert.True(foundAfterTake);
        Assert.Equal(expectedBranchId, afterId);
    }

    [Fact]
    public void TryGetConcreteBranchId_Should_ReturnBranchIdOnBuiltIndex_When_ScopeIsTaken()
    {
        // arrange
        var builder = CreateBuilder();
        var parent = GetRootFields("{ node { id } }")[0].SelectionSet!;
        var branch = GetRootFields("{ account { name } }")[0].SelectionSet!;

        builder.Register(parent);
        var parentId = builder.GetId(parent);

        builder.RegisterConcreteBranch(parentId, "Account", branch);
        var expectedBranchId = builder.GetId(branch);

        // act
        var scopeTaken = builder.TryTakeConcreteBranchScope(expectedBranchId, out var scope);
        var index = builder.Build();
        var foundOnIndex = index.TryGetConcreteBranchId(parentId, "Account", out var builtId);
        var foundMissing = index.TryGetConcreteBranchId(parentId, "Order", out _);

        // assert
        Assert.True(scopeTaken);
        Assert.Equal(new ConcreteBranchScope(parentId, "Account"), scope);
        Assert.True(foundOnIndex);
        Assert.Equal(expectedBranchId, builtId);
        Assert.False(foundMissing);
    }

    [Fact]
    public void TryGetConcreteBranchId_Should_ResolveClonedParent_When_RegisteredViaRegisterCloned()
    {
        // arrange
        var builder = CreateBuilder();
        var parent = GetRootFields("{ node { id } }")[0].SelectionSet!;
        var clonedParent = GetRootFields("{ node { id } }")[0].SelectionSet!;
        var branch = GetRootFields("{ account { name } }")[0].SelectionSet!;

        builder.Register(parent);
        var originalParentId = builder.GetId(parent);
        builder.RegisterCloned(parent, clonedParent);
        var clonedParentId = builder.GetId(clonedParent);

        builder.RegisterConcreteBranch(originalParentId, "Account", branch);
        var expectedBranchId = builder.GetId(branch);

        // act
        var foundOnBuilder = builder.TryGetConcreteBranchId(
            clonedParentId,
            "Account",
            out var builderBranchId);
        var index = builder.Build();
        var foundOnIndex = index.TryGetConcreteBranchId(
            clonedParentId,
            "Account",
            out var indexBranchId);

        // assert
        Assert.True(foundOnBuilder);
        Assert.Equal(expectedBranchId, builderBranchId);
        Assert.True(foundOnIndex);
        Assert.Equal(expectedBranchId, indexBranchId);
    }

    private static SelectionSetIndexBuilder CreateBuilder()
    {
        var operation = GetOperation(
            """
            {
                seed {
                    id
                }
            }
            """);

        return SelectionSetIndexer.Create(operation).ToBuilder();
    }

    private static IReadOnlyList<FieldNode> GetRootFields(string document)
        => GetOperation(document)
            .SelectionSet
            .Selections
            .OfType<FieldNode>()
            .ToArray();

    private static OperationDefinitionNode GetOperation(string document)
        => Utf8GraphQLParser
            .Parse(document)
            .Definitions
            .OfType<OperationDefinitionNode>()
            .Single();
}
