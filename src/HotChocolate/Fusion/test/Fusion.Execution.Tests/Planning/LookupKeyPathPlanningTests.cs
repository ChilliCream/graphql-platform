using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class LookupKeyPathPlanningTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_ReadLookupKeyFromFieldOfResponseName_When_AliasSelectsSameFieldFirst()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              b: topProducts(first: 1) {
                products {
                  id
                }
                chosen
              }
              topProducts(first: 2) {
                products {
                  id
                }
                selected {
                  id
                }
              }
            }
            """);

        // assert
        AssertLookupOfLinkWaitsForProductsOfTopProducts(plan);
    }

    [Fact]
    public void Plan_Should_ReadLookupKeyFromFieldOfResponseName_When_AliasHasSameCondition()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($s: Boolean!) {
              b: topProducts(first: 1) @include(if: $s) {
                products {
                  id
                }
                chosen
              }
              topProducts(first: 2) @include(if: $s) {
                products {
                  id
                }
                selected {
                  id
                }
              }
            }
            """);

        // assert
        AssertLookupOfLinkWaitsForProductsOfTopProducts(plan);
    }

    [Fact]
    public void Plan_Should_WaitForProductsOfEachField_When_FieldsOfResponseNameHaveOtherConditions()
    {
        // arrange
        var schema = CreateSchema();

        // act
        var plan = PlanOperation(
            schema,
            """
            query($s: Boolean!, $t: Boolean!) {
              ... @skip(if: $s) {
                topProducts {
                  products @include(if: $t) {
                    id
                  }
                  chosen
                  selected @include(if: $t) {
                    id
                  }
                }
              }
              topProducts @skip(if: $t) {
                selected {
                  id
                }
                chosen
              }
            }
            """,
            new OperationPlannerOptions { MaxExpandedNodes = 50 });

        // assert
        // Each topProducts field keeps its own condition, so each has its own lookup of the link
        // schema. The products of the field with @skip(if: $t) are fetched under $t, those of the
        // field in the fragment with @skip(if: $s) under $s, and each lookup waits for its own.
        var operations = GetOperations(plan);
        var lookupsOfLink = operations
            .Where(o => o.SchemaName == "link"
                && o.RequirementPaths.Contains("$.topProducts.products"))
            .ToArray();
        var lookupOfFieldSkippedByT = Assert.Single(
            lookupsOfLink,
            o => o.ConditionVariables.Contains("t"));
        var lookupOfFieldSkippedByS = Assert.Single(
            lookupsOfLink,
            o => !o.ConditionVariables.Contains("t"));
        Assert.True(WaitsForProductsFetchedUnder(operations, lookupOfFieldSkippedByT, "t"));
        Assert.True(WaitsForProductsFetchedUnder(operations, lookupOfFieldSkippedByS, "s"));
    }

    private static bool WaitsForProductsFetchedUnder(
        List<PlannedOperation> operations,
        PlannedOperation lookup,
        string variableName)
    {
        var dependencies = lookup.Node.Dependencies.ToArray();

        return operations.Any(
            o => o.SchemaName == "products"
                && o.SourceText.Contains("products {", StringComparison.Ordinal)
                && o.ConditionVariables.SequenceEqual([variableName])
                && dependencies.Any(d => d.Id == o.StepId));
    }

    // The lookup of the link schema that reads its key from $.topProducts.products must wait for
    // the operation that fetches the products of topProducts(first: 2).
    private static void AssertLookupOfLinkWaitsForProductsOfTopProducts(OperationPlan plan)
    {
        var operations = GetOperations(plan);
        var productsOfTopProducts = Assert.Single(
            operations,
            o => o.SchemaName == "products"
                && o.SourceText.Contains("topProducts(first: 2)", StringComparison.Ordinal));
        var lookupOfLink = Assert.Single(
            operations,
            o => o.SchemaName == "link" && o.RequirementPaths.Contains("$.topProducts.products"));
        Assert.Contains(
            lookupOfLink.Node.Dependencies.ToArray(),
            d => d.Id == productsOfTopProducts.Node.Id);
    }

    private static List<PlannedOperation> GetOperations(OperationPlan plan)
    {
        var operations = new List<PlannedOperation>();

        foreach (var node in plan.AllNodes)
        {
            if (node is OperationExecutionNode operationNode)
            {
                operations.Add(
                    new PlannedOperation(
                        operationNode,
                        operationNode.Id,
                        operationNode.SchemaName,
                        ToText(operationNode.Operation),
                        GetPaths(operationNode.Requirements),
                        GetVariableNames(operationNode.Conditions)));
            }
            else if (node is OperationBatchExecutionNode batchNode)
            {
                foreach (var operation in batchNode.Operations)
                {
                    operations.Add(
                        new PlannedOperation(
                            operation,
                            batchNode.Id,
                            operation.SchemaName,
                            ToText(operation.SourceText),
                            GetPaths(operation.Requirements),
                            GetVariableNames(operation.Conditions)));
                }
            }
        }

        return operations;
    }

    private static string ToText(OperationSourceText sourceText)
        => Encoding.UTF8.GetString(sourceText.Value.Span);

    private static string[] GetPaths(ReadOnlySpan<OperationRequirement> requirements)
    {
        var paths = new string[requirements.Length];

        for (var i = 0; i < requirements.Length; i++)
        {
            paths[i] = requirements[i].Path.ToString();
        }

        return paths;
    }

    private static string[] GetVariableNames(ReadOnlySpan<ExecutionNodeCondition> conditions)
    {
        var names = new string[conditions.Length];

        for (var i = 0; i < conditions.Length; i++)
        {
            names[i] = conditions[i].VariableName;
        }

        return names;
    }

    private static FusionSchemaDefinition CreateSchema()
        => ComposeSchema(
            options =>
            {
                foreach (var name in new[] { "products", "link", "list", "tag", "alt" })
                {
                    options.SourceSchemas[name] = new SourceSchemaOptions
                    {
                        Preprocessor = { InferKeysFromLookups = false }
                    };
                }
            },
            """
            # name: products
            type Query {
              topProducts(first: Int): ProductList @shareable
            }

            type ProductList {
              products: [Product!]! @shareable
              badge(extra: String! @require(field: "extra")): String
            }

            type Product @key(fields: "id") {
              id: ID!
            }
            """,
            """
            # name: link
            type Query {
              productById(id: ID! @is(field: "id")): Product @lookup @internal
            }

            type Product @key(fields: "id") {
              id: ID!
              pid: ID! @shareable
            }
            """,
            """
            # name: list
            type Query {
              productListByProducts(
                key: ProductListInput! @is(field: "{ products: products[{ id pid }] }")
              ): ProductList @lookup @internal
            }

            type ProductList {
              products: [Product!]! @shareable
              selected: Product @shareable
            }

            type Product @key(fields: "id pid") {
              id: ID!
              pid: ID! @shareable
            }

            input ProductListInput {
              products: [ProductListInput_Products!]!
            }

            input ProductListInput_Products {
              id: ID!
              pid: ID!
            }
            """,
            """
            # name: tag
            type Query {
              productListByKey(
                key: TagKeyInput! @is(field: "{ products: products[{ id }], badge: badge }")
              ): ProductList @lookup @internal
            }

            type ProductList {
              chosen: String
            }

            input TagKeyInput {
              products: [TagKeyInput_Products!]!
              badge: String
            }

            input TagKeyInput_Products {
              id: ID!
            }
            """,
            """
            # name: alt
            type Query {
              topProducts(first: Int): ProductList @shareable
            }

            type ProductList {
              extra: String!
            }
            """);

    // StepId is the ID of the node that runs the operation, the batch node for batched operations.
    private sealed record PlannedOperation(
        IOperationPlanNode Node,
        int StepId,
        string? SchemaName,
        string SourceText,
        string[] RequirementPaths,
        string[] ConditionVariables);
}
