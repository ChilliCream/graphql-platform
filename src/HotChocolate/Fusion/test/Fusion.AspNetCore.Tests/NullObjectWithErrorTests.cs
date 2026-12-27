using System.Net;
using System.Reflection;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Language;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;
using OperationRequest = HotChocolate.Transport.OperationRequest;

namespace HotChocolate.Fusion;

public sealed class NullObjectWithErrorTests : FusionTestBase
{
    [Theory]
    [InlineData("first", "weight holder { sku holderCost }")]
    [InlineData("last", "holder { sku holderCost } weight")]
    public async Task Item_Should_BeNullWithError_When_ProvidedNonNullFieldFails(string position, string fields)
    {
        // arrange
        using var orders = CreateSourceSchema(
            "orders",
            b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>());
        using var shipping = CreateSourceSchema(
            "shipping",
            b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IHolder>());
        using var inventory = CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping), ("inventory", inventory)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest($"{{ orders {{ nr item {{ sku name {fields} }} }} }}");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: position);
    }

    [Theory]
    [InlineData(ErrorHandlingMode.Propagate)]
    [InlineData(ErrorHandlingMode.Null)]
    public async Task Item_Should_FollowErrorHandlingMode_When_ProvidedNonNullFieldFails(ErrorHandlingMode mode)
    {
        // arrange
        using var orders = CreateSourceSchema(
            "orders",
            b => b.AddQueryType<Orders.Query>().AddType<Orders.Crate>().AddType<Orders.Bag>());
        using var shipping = CreateSourceSchema(
            "shipping",
            b => b.AddQueryType<Shipping.Query>().AddType<Shipping.IHolder>());
        using var inventory = CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping), ("inventory", inventory)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "{ orders { nr item { sku name weight holder { sku holderCost } } } }",
            onError: mode);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: mode.ToString());
    }

    [Fact]
    public async Task Item_Should_BeNullWithError_When_NonNullFieldOfDeferredItemFails()
    {
        // arrange
        using var things = CreateSourceSchema("things", b => b.AddQueryType<Things.Query>());
        using var weights = CreateSourceSchema("weights", b => b.AddQueryType<ThingWeights.Query>());
        using var labels = CreateSourceSchema("labels", b => b.AddQueryType<ThingLabels.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("things", things), ("weights", weights), ("labels", labels)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ things { id ... @defer { item { sku label weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Item_Should_BeNullWithError_When_NonNullFieldFailsInOneOfTwoReplies(string first, string second)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { sku weight label } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: first);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task List_Should_BeNullWithError_When_NonNullFieldOfElementFailsInOneOfTwoReplies(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr items { weight label } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: first);
    }

    [Fact]
    public async Task ListElement_Should_BeNullWithBothErrors_When_LaterReplyHasErrorBelowNullElement()
    {
        // arrange
        using var gateway = await CreateGatewayAsync("weights", "labels");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr nullableItems { weight label stock } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Item_Should_KeepOtherFields_When_FailedReplyHasOnlyRequirement()
    {
        // arrange
        using var gateway = await CreateGatewayAsync("labels", "weights");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label cost } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Item_Should_KeepOtherFields_When_FailedReplyHasOnlyRequirementAndNullableField()
    {
        // arrange
        using var gateway = await CreateGatewayAsync("labels", "weights");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label note cost } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("weights", "labels", "box", "box")]
    [InlineData("labels", "weights", "box", "box")]
    [InlineData("weights", "labels", "parcel: box", "parcel")]
    [InlineData("labels", "weights", "parcel: box", "parcel")]
    public async Task Item_Should_KeepOtherFields_When_FailedRequirementIsBelowSelectedObject(
        string first,
        string second,
        string field,
        string responseName)
    {
        // arrange
        using var gateway = await CreateBoxGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest($"{{ orders {{ nr item {{ label {field} {{ name }} boxCost }} }} }}");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            $$"""
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "{{responseName}}": {
                        "name": "Box s1"
                      },
                      "boxCost": "s1:1"
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "label": "Label s2",
                      "{{responseName}}": {
                        "name": "Box s2"
                      },
                      "boxCost": null
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "{{responseName}}": {
                        "name": "Box s3"
                      },
                      "boxCost": "s3:3"
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                },
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "boxCost"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Item_Should_KeepOtherFields_When_FailedRequirementIsBelowSelectedEntity(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateBoxGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label crate { name } crateCost } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "crate": {
                        "name": "Crate s1"
                      },
                      "crateCost": "s1:1"
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "label": "Label s2",
                      "crate": {
                        "name": "Crate s2"
                      },
                      "crateCost": null
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "crate": {
                        "name": "Crate s3"
                      },
                      "crateCost": "s3:3"
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                },
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "crateCost"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Item_Should_BeNullWithError_When_NonNullFieldBelowSharedObjectFails(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateBoxGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label box { name weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "box": {
                        "name": "Box s1",
                        "weight": 1
                      }
                    }
                  },
                  {
                    "nr": 2,
                    "item": null
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "box": {
                        "name": "Box s3",
                        "weight": 3
                      }
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Item_Should_BeNullWithError_When_FailedReplyHasLookupKeyOfNonNullEntity(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateBoxGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label vault { title } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "vault": {
                        "title": "Vault v1"
                      }
                    }
                  },
                  {
                    "nr": 2,
                    "item": null
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "vault": {
                        "title": "Vault v3"
                      }
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Holder_Should_BeNullWithError_When_LookupOfNonNullFieldFails(string first, string second)
    {
        // arrange
        using var gateway = await CreateLookupGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku holder { name weight } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "holder": {
                      "name": "Box s1",
                      "weight": 1
                    }
                  },
                  {
                    "sku": "s2",
                    "holder": null
                  },
                  {
                    "sku": "s3",
                    "holder": {
                      "name": "Box s3",
                      "weight": 3
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "lookup of s2 failed",
                  "path": [
                    "items",
                    1,
                    "holder"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Item_Should_BeNullWithError_When_LookupOfNonNullFieldBelowNonNullObjectFails(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateLookupGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { sku box { name weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "sku": "s1",
                      "box": {
                        "name": "Box s1",
                        "weight": 1
                      }
                    }
                  },
                  {
                    "nr": 2,
                    "item": null
                  },
                  {
                    "nr": 3,
                    "item": {
                      "sku": "s3",
                      "box": {
                        "name": "Box s3",
                        "weight": 3
                      }
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "lookup of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "box"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Holder_Should_KeepOtherFields_When_LookupOfRequirementFails(string first, string second)
    {
        // arrange
        using var gateway = await CreateLookupGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku holder { name } cost } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: first);
    }

    [Fact]
    public async Task Item_Should_KeepOtherFields_When_ErrorHandlingModeIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync("weights", "labels");
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "{ orders { nr item { weight label } } }",
            onError: ErrorHandlingMode.Null);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Holder_Should_KeepOtherFields_When_FailedReplyOfInterfaceHasOnlyRequirement()
    {
        // arrange
        using var depots = CreateSourceSchema(
            "depots",
            b => b.AddQueryType<Depots.Query>().AddType<Depots.Crate>().AddType<Depots.Bag>());
        using var parts = CreateSourceSchema(
            "parts",
            b => b.AddQueryType<Parts.Query>().AddType<Parts.IHolder>());
        using var tags = CreateSourceSchema(
            "tags",
            b => b.AddQueryType<Tags.Query>().AddType<Tags.Crate>().AddType<Tags.Bag>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("depots", depots), ("parts", parts), ("tags", tags)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ depots { nr holder { sku part { cost } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Holder_Should_BeNullWithError_When_NonNullFieldOfUnionFails()
    {
        // arrange
        using var depots = CreateSourceSchema(
            "depots",
            b => b.AddQueryType<UnionDepots.Query>().AddType<UnionDepots.Crate>().AddType<UnionDepots.Bag>());
        using var parts = CreateSourceSchema(
            "parts",
            b => b.AddQueryType<UnionParts.Query>().AddType<UnionParts.Crate>().AddType<UnionParts.Bag>());
        using var inventory = CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("depots", depots), ("parts", parts), ("inventory", inventory)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              depots {
                nr
                holder {
                  ... on Crate { part { cost } weight }
                  ... on Bag { part { cost } }
                }
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_BeNullWithError_When_NonNullFieldOfElementFailsInOneOfTwoReplies(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateCrateGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label crates { name weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "weight": 4
                        },
                        {
                          "name": "Crate s1",
                          "weight": 1
                        }
                      ]
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "label": "Label s2",
                      "crates": null
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "weight": 4
                        },
                        {
                          "name": "Crate s3",
                          "weight": 3
                        }
                      ]
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "crates"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_BeNullWithError_When_NonNullFieldOfElementOfLookupFailsInOneOfTwoReplies(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreatePalletGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku pallets { name weight } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "pallets": [
                      {
                        "name": "Pallet s4",
                        "weight": 4
                      },
                      {
                        "name": "Pallet s1",
                        "weight": 1
                      }
                    ]
                  },
                  {
                    "sku": "s2",
                    "pallets": null
                  },
                  {
                    "sku": "s3",
                    "pallets": [
                      {
                        "name": "Pallet s4",
                        "weight": 4
                      },
                      {
                        "name": "Pallet s3",
                        "weight": 3
                      }
                    ]
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "items",
                    1,
                    "pallets"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_KeepElements_When_NullableFieldOfElementFailsInOneOfTwoReplies(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateCrateGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label crates { name note } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "note": "Note s4"
                        },
                        {
                          "name": "Crate s1",
                          "note": "Note s1"
                        }
                      ]
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "label": "Label s2",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "note": "Note s4"
                        },
                        {
                          "name": "Crate s2",
                          "note": null
                        }
                      ]
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "note": "Note s4"
                        },
                        {
                          "name": "Crate s3",
                          "note": "Note s3"
                        }
                      ]
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "note of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "crates",
                    1,
                    "note"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_BeNullWithError_When_OnlyFailedReplyHasList(string first, string second)
    {
        // arrange
        using var gateway = await CreateCrateGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label spares { weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "spares": [
                        {
                          "weight": 1
                        }
                      ]
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "label": "Label s2",
                      "spares": null
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "spares": [
                        {
                          "weight": 3
                        }
                      ]
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "spares"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_ReportErrorOnce_When_FailedReplyAlsoHasRequirement(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateCrateGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label crates { name weight } plainCost } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "weight": 4
                        },
                        {
                          "name": "Crate s1",
                          "weight": 1
                        }
                      ],
                      "plainCost": "s1:1"
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "label": "Label s2",
                      "crates": null,
                      "plainCost": "s2:2"
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "crates": [
                        {
                          "name": "Crate s4",
                          "weight": 4
                        },
                        {
                          "name": "Crate s3",
                          "weight": 3
                        }
                      ],
                      "plainCost": "s3:3"
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "crates"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Holder_Should_BeNull_When_EveryRequestToOneOfTwoSourceSchemasFails(string first, string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku holder { name weight } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "holder": null
                  },
                  {
                    "sku": "s2",
                    "holder": null
                  },
                  {
                    "sku": "s3",
                    "holder": null
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    0,
                    "holder"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    1,
                    "holder"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    2,
                    "holder"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_BeNull_When_EveryRequestToOneOfTwoSourceSchemasFails(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku holders { name weight } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "holders": null
                  },
                  {
                    "sku": "s2",
                    "holders": null
                  },
                  {
                    "sku": "s3",
                    "holders": null
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    0,
                    "holders"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    1,
                    "holders"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    2,
                    "holders"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task NullableList_Should_BeNull_When_EveryRequestToOneOfTwoSourceSchemasFailsForNullableElements(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku nullableHolders { name weight } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "nullableHolders": [
                      null,
                      null
                    ]
                  },
                  {
                    "sku": "s2",
                    "nullableHolders": [
                      null,
                      null
                    ]
                  },
                  {
                    "sku": "s3",
                    "nullableHolders": [
                      null,
                      null
                    ]
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    0,
                    "nullableHolders"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    1,
                    "nullableHolders"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    2,
                    "nullableHolders"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Item_Should_BeNull_When_EveryRequestToOneOfTwoSourceSchemasFailsForNonNullList(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { sku boxes { name weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": null
                  },
                  {
                    "nr": 2,
                    "item": null
                  },
                  {
                    "nr": 3,
                    "item": null
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "orders",
                    0,
                    "item",
                    "boxes"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "boxes"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "orders",
                    2,
                    "item",
                    "boxes"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Holder_Should_BeNull_When_IncludedNonNullFieldBelongsToFailingSourceSchema(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            "query($include: Boolean!) { items { sku holder { name weight @include(if: $include) } } }",
            variables: new Dictionary<string, object?> { ["include"] = true });

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "holder": null
                  },
                  {
                    "sku": "s2",
                    "holder": null
                  },
                  {
                    "sku": "s3",
                    "holder": null
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    0,
                    "holder"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    1,
                    "holder"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    2,
                    "holder"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Holder_Should_KeepOtherFields_When_NullableFieldOfFailingSourceSchemaIsSelected(
        string first,
        string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku holder { name note } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "holder": {
                      "name": "Box s1",
                      "note": null
                    }
                  },
                  {
                    "sku": "s2",
                    "holder": {
                      "name": "Box s2",
                      "note": null
                    }
                  },
                  {
                    "sku": "s3",
                    "holder": {
                      "name": "Box s3",
                      "note": null
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    0,
                    "holder"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    1,
                    "holder"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    2,
                    "holder"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("weights", "labels")]
    [InlineData("labels", "weights")]
    public async Task Field_Should_BeNullWithError_When_NoOtherSourceSchemaDeliversObject(string first, string second)
    {
        // arrange
        using var gateway = await CreateOutageGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ items { sku holder { name } wonly { weight } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "s1",
                    "holder": {
                      "name": "Box s1"
                    },
                    "wonly": null
                  },
                  {
                    "sku": "s2",
                    "holder": {
                      "name": "Box s2"
                    },
                    "wonly": null
                  },
                  {
                    "sku": "s3",
                    "holder": {
                      "name": "Box s3"
                    },
                    "wonly": null
                  }
                ]
              },
              "errors": [
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    0,
                    "wonly"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    1,
                    "wonly"
                  ]
                },
                {
                  "message": "Unexpected Execution Error",
                  "path": [
                    "items",
                    2,
                    "wonly"
                  ]
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData("sizes", "weights")]
    [InlineData("weights", "sizes")]
    public async Task List_Should_ReportItsError_When_ItemAroundItIsNulledWithError(string first, string second)
    {
        // arrange
        using var gateway = await CreateDepthGatewayAsync(first, second);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { nr item { label size crates { name weight } } } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "label": "Label s1",
                      "size": 1,
                      "crates": [
                        {
                          "name": "Crate s4",
                          "weight": 4
                        },
                        {
                          "name": "Crate s1",
                          "weight": 1
                        }
                      ]
                    }
                  },
                  {
                    "nr": 2,
                    "item": null
                  },
                  {
                    "nr": 3,
                    "item": {
                      "label": "Label s3",
                      "size": 3,
                      "crates": [
                        {
                          "name": "Crate s4",
                          "weight": 4
                        },
                        {
                          "name": "Crate s3",
                          "weight": 3
                        }
                      ]
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "size of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                },
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "crates"
                  ]
                }
              ]
            }
            """);
    }

    /// <summary>
    /// Creates a gateway that merges the reply of the source schema <paramref name="first"/>
    /// before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreateGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<Weights.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var labels = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<Labels.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var costs = CreateSourceSchema("costs", b => b.AddQueryType<Costs.Query>());

        return await CreateCompositeSchemaAsync(
            [("weights", weights), ("labels", labels), ("costs", costs)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false);
    }

    /// <summary>
    /// Creates a gateway for items with a box, a crate and a vault that merges the reply of the
    /// source schema <paramref name="first"/> before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreateBoxGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<BoxWeights.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var labels = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<BoxLabels.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var costs = CreateSourceSchema("costs", b => b.AddQueryType<BoxCosts.Query>());

        return await CreateCompositeSchemaAsync(
            [("weights", weights), ("labels", labels), ("costs", costs)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    /// <summary>
    /// Creates a gateway that looks up an item in two source schemas and merges the reply of the
    /// source schema <paramref name="first"/> before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreateLookupGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var catalog = CreateSourceSchema("catalog", b => b.AddQueryType<LookupCatalog.Query>());
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<LookupWeights.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var labels = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<LookupLabels.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var costs = CreateSourceSchema("costs", b => b.AddQueryType<LookupCosts.Query>());

        return await CreateCompositeSchemaAsync(
            [("catalog", catalog), ("weights", weights), ("labels", labels), ("costs", costs)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    /// <summary>
    /// Creates a gateway for items with crates that merges the reply of the source schema
    /// <paramref name="first"/> before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreateCrateGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<CrateWeights.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var labels = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<CrateLabels.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var costs = CreateSourceSchema("costs", b => b.AddQueryType<CrateCosts.Query>());

        return await CreateCompositeSchemaAsync(
            [("weights", weights), ("labels", labels), ("costs", costs)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    /// <summary>
    /// Creates a gateway that looks up an item with pallets in two source schemas and merges the reply of the
    /// source schema <paramref name="first"/> before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreatePalletGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var catalog = CreateSourceSchema("catalog", b => b.AddQueryType<LookupCatalog.Query>());
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<PalletWeights.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var labels = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<PalletLabels.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));

        return await CreateCompositeSchemaAsync(
            [("catalog", catalog), ("weights", weights), ("labels", labels)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    /// <summary>
    /// Creates a gateway that looks up an item in two source schemas, where every request to the
    /// source schema weights answers with status 500 once the source schema <paramref name="first"/>
    /// has completed before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreateOutageGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var catalog = CreateSourceSchema("catalog", b => b.AddQueryType<LookupCatalog.Query>());
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<OutageWeights.Query>(),
            mockHttpResponse: async _ =>
            {
                await replyOrder.WaitForTurnAsync("weights", TestContext.Current.CancellationToken);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            });
        var labels = CreateSourceSchema(
            "labels",
            b => b.AddQueryType<OutageLabels.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));

        return await CreateCompositeSchemaAsync(
            [("catalog", catalog), ("weights", weights), ("labels", labels)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    /// <summary>
    /// Creates a gateway in which the source schema sizes fails the item and the source schema weights fails
    /// the crates of the item, while the source schema labels delivers both. The reply of the source schema
    /// <paramref name="first"/> is merged before the source schema <paramref name="second"/> answers.
    /// </summary>
    private async Task<Gateway> CreateDepthGatewayAsync(string first, string second)
    {
        var replyOrder = new ReplyOrder(first, second);
        var sizes = CreateSourceSchema(
            "sizes",
            b => b.AddQueryType<DepthSizes.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var weights = CreateSourceSchema(
            "weights",
            b => b.AddQueryType<DepthWeights.Query>(),
            configureServices: services => services.AddSingleton(replyOrder));
        var labels = CreateSourceSchema("labels", b => b.AddQueryType<DepthLabels.Query>());

        return await CreateCompositeSchemaAsync(
            [("sizes", sizes), ("weights", weights), ("labels", labels)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => replyOrder),
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    private static int GetWeightOf(string sku)
        => sku is "s2" ? throw new GraphQLException("weight of s2 failed") : sku[1] - '0';

    /// <summary>
    /// Holds back the reply of the second source schema until the node of the first has completed.
    /// </summary>
    public sealed class ReplyOrder(string first, string second) : FusionExecutionDiagnosticEventListener
    {
        private readonly TaskCompletionSource _firstCompleted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitForTurnAsync(string schemaName, CancellationToken cancellationToken)
            => schemaName == second
                ? _firstCompleted.Task.WaitAsync(cancellationToken)
                : Task.CompletedTask;

        public override IDisposable ExecuteOperationNode(
            OperationPlanContext context,
            OperationExecutionNode node,
            string schemaName)
            => schemaName == first
                ? new Completion(_firstCompleted)
                : base.ExecuteOperationNode(context, node, schemaName);

        public override IDisposable ExecuteOperationBatchNode(
            OperationPlanContext context,
            OperationBatchExecutionNode node,
            string schemaName)
            => schemaName == first
                ? new Completion(_firstCompleted)
                : base.ExecuteOperationBatchNode(context, node, schemaName);

        private sealed class Completion(TaskCompletionSource source) : IDisposable
        {
            public void Dispose() => source.TrySetResult();
        }
    }

    // weights and labels both list the orders with their items, costs requires the weight.
    // The weight of s2 fails.
    public static class Weights
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("weights", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");

            public List<Item>? Items => [new($"s{Nr}"), new($"s{Nr + 3}")];

            public List<Item?>? NullableItems => [new($"s{Nr}"), new($"s{Nr + 3}")];
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public int Weight => GetWeightOf(Sku);

            public string? Note => $"Note {Sku}";
        }
    }

    public static class Labels
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("labels", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");

            public List<Item>? Items => [new($"s{Nr}"), new($"s{Nr + 3}")];

            public List<Item?>? NullableItems => [new($"s{Nr}"), new($"s{Nr + 3}")];
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Label => $"Label {Sku}";

            public int? Stock => Sku is "s2" ? throw new GraphQLException("stock of s2 failed") : 5;
        }
    }

    public static class Costs
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? GetCost([Require("weight")] int weight) => $"{Sku}:{weight}";
        }
    }

    // weights and labels both list the orders with their items and select below the same box and
    // crate. The weights of s2 fail, and so does its vault, whose key only weights has.
    public static class BoxWeights
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("weights", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public Box Box => new(Sku);

            [Shareable]
            public Crate Crate => new(Sku);

            public Vault Vault => new($"v{GetWeightOf(Sku)}");
        }

        public sealed record Box([property: GraphQLIgnore] string Of)
        {
            public int Weight => GetWeightOf(Of);
        }

        [EntityKey("id")]
        public sealed record Crate([property: Shareable] string Id)
        {
            public int Weight => GetWeightOf(Id);
        }

        [EntityKey("id")]
        public sealed record Vault([property: Shareable] string Id);
    }

    public static class BoxLabels
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("labels", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Label => $"Label {Sku}";

            [Shareable]
            public Box Box => new(Sku);

            [Shareable]
            public Crate Crate => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Of)
        {
            public string Name => $"Box {Of}";
        }

        [EntityKey("id")]
        public sealed record Crate([property: Shareable] string Id)
        {
            public string Name => $"Crate {Id}";
        }
    }

    public static class BoxCosts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Vault? GetVaultById(string id) => new(id);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? GetBoxCost([Require("box.weight")] int weight) => $"{Sku}:{weight}";

            public string? GetCrateCost([Require("crate.weight")] int weight) => $"{Sku}:{weight}";
        }

        [EntityKey("id")]
        public sealed record Vault([property: Shareable] string Id)
        {
            public string Title => $"Vault {Id}";
        }
    }

    // catalog lists the items, weights and labels both look up an item and select below the same
    // holder and box. The lookup of s2 in weights fails.
    public static class LookupCatalog
    {
        public sealed class Query
        {
            public List<Item> Items => [new("s1"), new("s2"), new("s3")];

            public List<Order> Orders => [new(1), new(2), new(3)];
        }

        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku);
    }

    public static class LookupWeights
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemBySku(
                string sku,
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("weights", cancellationToken);
                return sku is "s2" ? throw new GraphQLException("lookup of s2 failed") : new Item(sku);
            }
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public Box? Holder => new(Sku);

            [Shareable]
            public Box Box => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Of)
        {
            public int Weight => Of[1] - '0';
        }
    }

    public static class LookupLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemBySku(
                string sku,
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("labels", cancellationToken);
                return new Item(sku);
            }
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public Box? Holder => new(Sku);

            [Shareable]
            public Box Box => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Of)
        {
            public string Name => $"Box {Of}";
        }
    }

    public static class LookupCosts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? GetCost([Require("holder.weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    // weights and labels both list the orders with their items and select below the same crates.
    // The weight of the crate s2 and the spare weight of s2 fail.
    public static class CrateWeights
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("weights", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public List<Crate>? Crates => [new("s4"), new(Sku)];

            public List<Spare>? Spares => [new(Sku)];

            public int Size => Sku[1] - '0';
        }

        [EntityKey("id")]
        public sealed record Crate([property: Shareable] string Id)
        {
            public int Weight => GetWeightOf(Id);

            public string? Note => Id is "s2" ? throw new GraphQLException("note of s2 failed") : $"Note {Id}";
        }

        public sealed record Spare([property: GraphQLIgnore] string Of)
        {
            public int Weight => GetWeightOf(Of);
        }
    }

    public static class CrateLabels
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("labels", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Label => $"Label {Sku}";

            [Shareable]
            public List<Crate>? Crates => [new("s4"), new(Sku)];
        }

        [EntityKey("id")]
        public sealed record Crate([property: Shareable] string Id)
        {
            public string Name => $"Crate {Id}";
        }
    }

    public static class CrateCosts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? GetPlainCost([Require("size")] int size) => $"{Sku}:{size}";
        }
    }

    // catalog lists the items, weights and labels both look up an item and select below the same
    // pallets. The weight of the pallet s2 fails.
    public static class PalletWeights
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemBySku(
                string sku,
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("weights", cancellationToken);
                return new Item(sku);
            }
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public List<Pallet>? Pallets => [new("s4"), new(Sku)];
        }

        public sealed record Pallet([property: GraphQLIgnore] string Of)
        {
            public int Weight => GetWeightOf(Of);
        }
    }

    public static class PalletLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemBySku(
                string sku,
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("labels", cancellationToken);
                return new Item(sku);
            }
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public List<Pallet>? Pallets => [new("s4"), new(Sku)];
        }

        public sealed record Pallet([property: GraphQLIgnore] string Of)
        {
            public string Name => $"Pallet {Of}";
        }
    }

    // catalog lists the items, weights and labels both look up an item and select below the same
    // holder, holders and boxes. Every request to weights fails with status 500.
    public static class OutageWeights
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public Box? Holder => new(Sku);

            [Shareable]
            public List<Box>? Holders => [new("s4"), new(Sku)];

            [Shareable]
            public List<Box?>? NullableHolders => [new("s4"), new(Sku)];

            [Shareable]
            public List<Box> Boxes => [new("s4"), new(Sku)];

            public Only? Wonly => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Of)
        {
            public int Weight => Of[1] - '0';

            public string? Note => $"Note {Of}";
        }

        public sealed record Only([property: GraphQLIgnore] string Of)
        {
            public int Weight => Of[1] - '0';
        }
    }

    public static class OutageLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemBySku(
                string sku,
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("labels", cancellationToken);
                return new Item(sku);
            }
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public Box? Holder => new(Sku);

            [Shareable]
            public List<Box>? Holders => [new("s4"), new(Sku)];

            [Shareable]
            public List<Box?>? NullableHolders => [new("s4"), new(Sku)];

            [Shareable]
            public List<Box> Boxes => [new("s4"), new(Sku)];
        }

        public sealed record Box([property: GraphQLIgnore] string Of)
        {
            public string Name => $"Box {Of}";
        }
    }

    // sizes, weights and labels all list the orders with their items, and labels looks an item up. The size of s2
    // fails in sizes, and the weight of the crate s2 fails in weights.
    public static class DepthSizes
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("sizes", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public int Size => Sku is "s2" ? throw new GraphQLException("size of s2 failed") : Sku[1] - '0';
        }
    }

    public static class DepthWeights
    {
        public sealed class Query
        {
            [Shareable]
            public async Task<List<Order>> GetOrders(
                [Service] ReplyOrder replyOrder,
                CancellationToken cancellationToken)
            {
                await replyOrder.WaitForTurnAsync("weights", cancellationToken);
                return [new(1), new(2), new(3)];
            }
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public List<Crate>? Crates => [new("s4"), new(Sku)];
        }

        public sealed record Crate([property: GraphQLIgnore] string Of)
        {
            public int Weight => Of is "s2" ? throw new GraphQLException("weight of s2 failed") : Of[1] - '0';
        }
    }

    public static class DepthLabels
    {
        public sealed class Query
        {
            [Shareable]
            public List<Order> GetOrders() => [new(1), new(2), new(3)];

            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Label => $"Label {Sku}";

            [Shareable]
            public List<Crate>? Crates => [new("s4"), new(Sku)];
        }

        public sealed record Crate([property: GraphQLIgnore] string Of)
        {
            public string Name => $"Crate {Of}";
        }
    }

    // orders provides the weight of an item and of its holder, and is asked for the holders again.
    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> Orders => [new(1), new(2), new(3)];
        }

        public sealed record Order(int Nr)
        {
            [Provides("weight")]
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            [ExternalField]
            public int Weight => GetWeightOf(Sku);

            [Provides("... on Crate { weight } ... on Bag { weight }")]
            public IHolder? Holder => Sku is "s3" ? new Bag("b3") : new Crate($"c{Sku[1]}");
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            [ExternalField]
            public int Weight => GetWeightOf(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            [ExternalField]
            public int Weight => GetWeightOf(Sku);
        }
    }

    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string? Name => $"Name {Sku}";
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string? GetHolderCost(int? weight);
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            public string? GetHolderCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public string? GetHolderCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    public static class Inventory
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int Weight => 1;
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku)
        {
            public int Weight => 1;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public int Weight => 1;
        }
    }

    // depots provides the weight of a crate, tags looks up a holder by its interface, and the cost
    // of a part requires the weight of the crate or the depot that holds it.
    public static class Depots
    {
        public sealed class Query
        {
            public List<Depot> Depots => [new(1), new(2)];
        }

        [EntityKey("nr")]
        public sealed record Depot(int Nr)
        {
            public int Weight => 10 * Nr;

            [Provides("... on Crate { weight }")]
            public IHolder? Holder => new Crate($"s{Nr}");
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            [ExternalField]
            public int Weight => GetWeightOf(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder;
    }

    public static class Parts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Depot? GetDepotByNr(int nr) => new(nr);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Part? GetPartById(string id) => new(id);
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            Part? Part { get; }
        }

        [EntityKey("nr")]
        [Context("box")]
        public sealed record Depot(int Nr)
        {
            public string? Name => $"Depot {Nr}";
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku) : IHolder
        {
            public Part? Part => new($"p{Sku[1]}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public Part? Part => new($"p{Sku[1]}");
        }

        [EntityKey("id")]
        public sealed record Part(string Id)
        {
            public string? GetCost([Require("$box.weight")] int weight) => $"{Id}:{weight}";
        }
    }

    public static class Tags
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public IHolder? GetHolderBySku(string sku) => sku[0] is 'b' ? new Bag(sku) : new Crate(sku);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);
        }

        [InterfaceType("Holder")]
        [EntityKey("sku")]
        public interface IHolder
        {
            string Sku { get; }

            string? Tag { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            public string? Tag => $"Tag {Sku}";

            public int Weight => 1;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder
        {
            public string? Tag => $"Tag {Sku}";
        }
    }

    // The holder of a depot is a union, depots provides the weight of a crate.
    public static class UnionDepots
    {
        public sealed class Query
        {
            public List<Depot> Depots => [new(1), new(2), new(3)];
        }

        [EntityKey("nr")]
        public sealed record Depot(int Nr)
        {
            public int Weight => 10 * Nr;

            [Provides("... on Crate { weight }")]
            public IHolder? Holder => Nr is 3 ? new Bag("b3") : new Crate($"s{Nr}");
        }

        [UnionType("Holder")]
        public interface IHolder;

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IHolder
        {
            [ExternalField]
            public int Weight => GetWeightOf(Sku);
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IHolder;
    }

    public static class UnionParts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Depot? GetDepotByNr(int nr) => new(nr);

            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Part? GetPartById(string id) => new(id);
        }

        [EntityKey("nr")]
        [Context("box")]
        public sealed record Depot(int Nr)
        {
            public string? Name => $"Depot {Nr}";
        }

        [EntityKey("sku")]
        [Context("box")]
        public sealed record Crate(string Sku)
        {
            public Part? Part => new($"p{Sku[1]}");
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku)
        {
            public Part? Part => new($"p{Sku[1]}");
        }

        [EntityKey("id")]
        public sealed record Part(string Id)
        {
            public string? GetCost([Require("$box.weight")] int weight) => $"{Id}:{weight}";
        }
    }

    // things lists the things, weights and labels both look up the item of a thing.
    public static class Things
    {
        public sealed class Query
        {
            public List<Thing> Things => [new("t1"), new("t2"), new("t3")];

            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("id")]
        public sealed record Thing([property: Shareable] string Id);

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku);
    }

    public static class ThingWeights
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Thing? GetThingById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Thing([property: Shareable] string Id)
        {
            [Shareable]
            public Item? Item => new($"s{Id[1]}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public int Weight => GetWeightOf(Sku);
        }
    }

    public static class ThingLabels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Thing? GetThingById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Thing([property: Shareable] string Id)
        {
            [Shareable]
            public Item? Item => new($"s{Id[1]}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Label => $"Label {Sku}";
        }
    }

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }
}
