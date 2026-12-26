using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireConditionTests : FusionTestBase
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [Theory]
    [InlineData(
        false, false,
        """{"data":{"items":[{"id":"1"},{"id":"2"}]}}""",
        "c 1")]
    [InlineData(
        false, true,
        """{"data":{"items":[{"id":"1","y":"L[O1]"},{"id":"2","y":"L[O2]"}]}}""",
        "b 1, c 2")]
    [InlineData(
        true, false,
        """{"data":{"items":[{"id":"1","x":"L[O1]"},{"id":"2","x":"L[O2]"}]}}""",
        "b 1, c 2")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"id":"1","x":"L[O1]","y":"L[O1]"},{"id":"2","x":"L[O2]","y":"L[O2]"}]}}""",
        "b 1, c 2")]
    public async Task Require_Should_ReturnField_When_OtherAliasOfFieldIsExcluded(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, true,
        """{"data":{"items":[{"id":"1","y":"G[R1]"},{"id":"2","y":"G[R2]"}]}}""",
        "c 2, d 1")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"id":"1","x":"L[O1]","y":"G[R1]"},{"id":"2","x":"L[O2]","y":"G[R2]"}]}}""",
        "b 1, c 2, d 1")]
    public async Task Require_Should_ReturnField_When_FieldWithOtherRequirementSchemaIsExcluded(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: grade @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, false, true,
        """{"data":{"items":[{"id":"1","z":"G[R1]"},{"id":"2","z":"G[R2]"}]}}""",
        "c 2, d 1")]
    [InlineData(
        false, true, false,
        """{"data":{"items":[{"id":"1","y":"C[N1]"},{"id":"2","y":"C[N2]"}]}}""",
        "b 1, c 2")]
    public async Task Require_Should_ReturnField_When_TwoOfThreeFieldsAreExcluded(
        bool a,
        bool b,
        bool c,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!, $c: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: code @include(if: $b)
                z: grade @include(if: $c)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b, ["c"] = c });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Fact]
    public async Task Require_Should_ReturnField_When_OtherFragmentIsExcluded()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                ... @include(if: $a) {
                  x: label
                }
                ... @include(if: $b) {
                  y: label
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":"L[O1]"},{"id":"2","y":"L[O2]"}]}}""",
            response);
        Assert.Equal("b 1, c 2", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnField_When_OtherFieldIsSkipped()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @skip(if: $a)
                y: label @skip(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = false });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":"L[O1]"},{"id":"2","y":"L[O2]"}]}}""",
            response);
        Assert.Equal("b 1, c 2", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnField_When_OtherFieldBelowMutationIsExcluded()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            mutation($a: Boolean!, $b: Boolean!) {
              createItem(id: "2") {
                id
                x: label @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"createItem":{"id":"2","y":"L[O2]"}}}""",
            response);
        Assert.Equal("b 1, c 2", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnField_When_OtherFieldBelowNodeIsExcluded()
    {
        // arrange
        using var gateway = await CreateNodeGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              node(id: "SXRlbToy") {
                ... on Item {
                  id
                  x: label @include(if: $a)
                  y: label @include(if: $b)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"node":{"id":"SXRlbToy","y":"L[O2]"}}}""",
            response);
        Assert.Equal("b 1, c 2", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnField_When_ObjectFieldIsExcluded()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: vendor @include(if: $a) {
                  name
                }
                y: label @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":"L[O1]"},{"id":"2","y":"L[O2]"}]}}""",
            response);
        Assert.Equal("b 1, c 2", requests);
    }

    [Fact]
    public async Task Lookup_Should_ReturnField_When_FieldOfOtherSchemaIsExcluded()
    {
        // arrange
        using var gateway = await CreateOfferGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: estimate @include(if: $a)
                y: quote @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":"Q1"},{"id":"2","y":"Q2"}]}}""",
            response);
        Assert.Equal("c 1, g 1", requests);
    }

    [Theory]
    [InlineData(
        false, true,
        """{"data":{"items":[{"id":"1","y":"T[O1]"},{"id":"2","y":"T[O2]"}]}}""",
        "b 1, c 1, e 1")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"id":"1","x":"L[O1]","y":"T[O1]"},{"id":"2","x":"L[O2]","y":"T[O2]"}]}}""",
        "b 1, c 2, e 1")]
    public async Task Require_Should_ReturnField_When_RequirementIsSharedWithExcludedFieldOfOtherSchema(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: tag @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Fact]
    public async Task Require_Should_ReturnFirstField_When_RequirementIsSharedWithExcludedFieldOfOtherSchema()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: tag @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = false });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","x":"T[O1]"},{"id":"2","x":"T[O2]"}]}}""",
            response);
        Assert.Equal("b 1, c 1, e 1", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnField_When_RequiredFieldIsExcludedByClient()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: banner @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":"B[L[O1]]"},{"id":"2","y":"B[L[O2]]"}]}}""",
            response);
        Assert.Equal("b 1, c 2, e 1", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnFirstField_When_RequiredFieldIsExcludedByClient()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: banner @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = false });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","x":"B[L[O1]]"},{"id":"2","x":"B[L[O2]]"}]}}""",
            response);
        Assert.Equal("b 1, c 2, e 1", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnChainedField_When_IndependentFieldIsExcluded()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: grade @include(if: $a)
                y: banner @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false, ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":"B[L[O1]]"},{"id":"2","y":"B[L[O2]]"}]}}""",
            response);
        Assert.Equal("b 1, c 2, e 1", requests);
    }

    [Fact]
    public async Task Require_Should_ReturnFirstChainedField_When_IndependentFieldIsExcluded()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: banner @include(if: $a)
                y: grade @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = false });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","x":"B[L[O1]]"},{"id":"2","x":"B[L[O2]]"}]}}""",
            response);
        Assert.Equal("b 1, c 2, e 1", requests);
    }

    [Theory]
    [InlineData(
        false,
        """{"data":{"items":[{"id":"1","y":"S[B[L[O1]]]"},{"id":"2","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    [InlineData(
        true,
        """{"data":{"items":[{"id":"1","x":"L[O1]","y":"S[B[L[O1]]]"},{"id":"2","x":"L[O2]","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_ReturnUnconditionalField_When_ConditionalFieldSharesItsRequirementChain(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: seal
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, false,
        """{"data":{"items":[{"id":"1"},{"id":"2"}]}}""",
        "c 1")]
    [InlineData(
        false, true,
        """{"data":{"items":[{"id":"1","y":"L[O1]"},{"id":"2","y":"L[O2]"}]}}""",
        "b 1, c 2")]
    [InlineData(
        true, false,
        """{"data":{"items":[{"id":"1","x":"S[B[L[O1]]]"},{"id":"2","x":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"id":"1","x":"S[B[L[O1]]]","y":"L[O1]"},{"id":"2","x":"S[B[L[O2]]]","y":"L[O2]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_SkipRequirementChain_When_FirstFieldOfChainIsExcluded(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: label @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, false,
        """{"data":{"items":[{"id":"1"},{"id":"2"}]}}""",
        "c 1")]
    [InlineData(
        false, true,
        """{"data":{"items":[{"id":"1","y":"S[B[L[O1]]]"},{"id":"2","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    [InlineData(
        true, false,
        """{"data":{"items":[{"id":"1","x":"L[O1]"},{"id":"2","x":"L[O2]"}]}}""",
        "b 1, c 2")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"id":"1","x":"L[O1]","y":"S[B[L[O1]]]"},{"id":"2","x":"L[O2]","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_SkipRequirementChain_When_LastFieldOfChainIsExcluded(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: seal @include(if: $b)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, false, false,
        """{"data":{"items":[{"id":"1"},{"id":"2"}]}}""",
        "c 1")]
    [InlineData(
        true, false, false,
        """{"data":{"items":[{"id":"1","x":"L[O1]"},{"id":"2","x":"L[O2]"}]}}""",
        "b 1, c 2")]
    public async Task Require_Should_SkipRequirementChain_When_ChainedFieldsAreExcluded(
        bool a,
        bool b,
        bool c,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!, $c: Boolean!) {
              items {
                id
                x: label @include(if: $a)
                y: banner @include(if: $b)
                z: seal @include(if: $c)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b, ["c"] = c });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Fact]
    public async Task Require_Should_ReturnFields_When_ChainedRequirementsAlternateBetweenSchemas()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            {
              items {
                id
                x: banner
                y: seal
              }
            }
            """);

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","x":"B[L[O1]]","y":"S[B[L[O1]]]"},"""
            + """{"id":"2","x":"B[L[O2]]","y":"S[B[L[O2]]]"}]}}""",
            response);
        Assert.Equal("b 1, c 3, e 1", requests);
    }

    [Theory]
    [InlineData(
        false,
        """{"data":{"items":[{"id":"1"},{"id":"2"}]}}""",
        "c 1")]
    [InlineData(
        true,
        """{"data":{"items":[{"id":"1","x":"B[L[O1]]","y":"S[B[L[O1]]]"},"""
        + """{"id":"2","x":"B[L[O2]]","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_ReturnFields_When_ChainedRequirementsShareCondition(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              items {
                id
                x: banner @include(if: $a)
                y: seal @include(if: $a)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false,
        """{"data":{"items":[{"id":"1","x":"S[B[L[O1]]]"},{"id":"2","x":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    [InlineData(
        true,
        """{"data":{"items":[{"id":"1","y":"S[B[L[O1]]]"},{"id":"2","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_ReturnField_When_FieldIsSkippedAndIncludedByOneVariable(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              items {
                id
                x: seal @skip(if: $a)
                y: seal @include(if: $a)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Fact]
    public async Task Require_Should_ReturnDeferredField_When_OtherDeferredFieldIsExcluded()
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              items {
                id
                ... @defer {
                  x: banner @include(if: $a)
                  y: tag
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Lookup_Should_ReturnField_When_SchemaOfOtherFieldIsOffline()
    {
        // arrange
        using var gateway = await CreateOfferGatewayAsync(isEstimateSchemaOffline: true);
        var request = new OperationRequest(
            """
            {
              items {
                id
                x: estimate
                y: quote
              }
            }
            """);

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","x":null,"y":"Q1"},{"id":"2","x":null,"y":"Q2"}]}"""
            + ""","errors":[{"message":"Unexpected Execution Error","path":["items",0,"x"]},"""
            + """{"message":"Unexpected Execution Error","path":["items",1,"x"]}]}""",
            response);
        Assert.Equal("c 1, f 1, g 1", requests);
    }

    [Theory]
    [InlineData(
        false, false,
        """{"data":{"items":[{"id":"1","z":"B[L[O1]]"},{"id":"2","z":"B[L[O2]]"}]}}""",
        "b 1, c 2, e 1")]
    [InlineData(
        true, false,
        """{"data":{"items":[{"id":"1","x":"S[B[L[O1]]]","z":"B[L[O1]]"},{"id":"2","x":"S[B[L[O2]]]","z":"B[L[O2]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_ReturnField_When_SchemaOfExcludedFieldIsOffline(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync(isRatingSchemaOffline: true);
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: rating @include(if: $b)
                z: banner
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, true,
        """{"data":{"items":[{"id":"1","z":"B[L[O1]]"},{"id":"2","z":"B[L[O2]]"}]}}""",
        "b 1, c 2, e 1")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"id":"1","x":"S[B[L[O1]]]","z":"B[L[O1]]"},{"id":"2","x":"S[B[L[O2]]]","z":"B[L[O2]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_ReturnField_When_SchemaOfSkippedFieldIsOffline(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync(isRatingSchemaOffline: true);
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                x: seal @include(if: $a)
                y: rating @skip(if: $b)
                z: banner
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        true, false,
        """{"data":{"items":[{"x":"B[L[O1]]"},{"x":"B[L[O2]]"}]}}""",
        "b 1, c 2, e 1")]
    [InlineData(
        true, true,
        """{"data":{"items":[{"x":"B[L[O1]]","y":"S[B[L[O1]]]"},{"x":"B[L[O2]]","y":"S[B[L[O2]]]"}]}}""",
        "b 1, c 3, e 1")]
    public async Task Require_Should_RequestSchemaOnce_When_FieldThatNeedsFieldOfThatSchemaIsExcluded(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                x: banner @include(if: $a)
                ... @include(if: $a) {
                  y: seal @include(if: $b)
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        false, false,
        """{"data":{"items":["""
        + """{"id":"1","p":"B[L[O1]]","q":"T1","x":{"id":"2","y":{"id":"O2"}},"y":"B[L[O1]]"},"""
        + """{"id":"2","p":"B[L[O2]]","q":"T2","x":{"id":"1","y":{"id":"O1"}},"y":"B[L[O2]]"}]}}""",
        "b 1, c 2, e 1")]
    [InlineData(
        false, true,
        """{"data":{"items":["""
        + """{"id":"1","p":"B[L[O1]]","q":"T1","x":{"id":"2","y":{"id":"O2"}},"y":"B[L[O1]]"},"""
        + """{"id":"2","p":"B[L[O2]]","q":"T2","x":{"id":"1","y":{"id":"O1"}},"y":"B[L[O2]]"}]}}""",
        "b 1, c 2, e 1")]
    public async Task Require_Should_NotRequestOtherSchema_When_FragmentsHaveOppositeConditions(
        bool a,
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync(isRatingSchemaOffline: true);
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                ... @include(if: $b) {
                  p: banner
                  q: title
                }
                x: twin {
                  id @skip(if: $a)
                  y: vendor @skip(if: $a) {
                    id
                  }
                }
                y: banner
                z: tag @include(if: $a)
                ... @skip(if: $b) {
                  p: banner
                  q: title
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Lookup_Should_ReturnField_When_FragmentIsAlsoSpreadUnderExcludedCondition(bool a, bool b)
    {
        // arrange
        using var gateway = await CreateItemGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items {
                id
                ...F @include(if: $a)
                ...F @include(if: $b)
              }
            }

            fragment F on Item {
              y: vendor {
                id
                name
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":{"items":[{"id":"1","y":{"id":"O1","name":"V[O1]"}},{"id":"2","y":{"id":"O2","name":"V[O2]"}}]}}""",
            response);
        Assert.Equal("b 1, c 2, d 1", requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"orders":[{"buyer":null,"id":"1","shipping":"S[Z1]"},{"buyer":null,"id":"2","shipping":"S[Z2]"}]},"errors":[{"message":"Unexpected Execution Error","path":["orders",0,"buyer"]},{"message":"Unexpected Execution Error","path":["orders",1,"buyer"]}]}""",
        "a 2, b 1, d 1")]
    [InlineData(
        false,
        """{"data":{"orders":[{"bshipping":null,"buyer":null,"id":"1","shipping":"S[Z1]"},{"bshipping":null,"buyer":null,"id":"2","shipping":"S[Z2]"}]},"errors":[{"message":"A value that this field requires is not available.","path":["orders",0,"bshipping"]},{"message":"Unexpected Execution Error","path":["orders",0,"buyer"]},{"message":"A value that this field requires is not available.","path":["orders",1,"bshipping"]},{"message":"Unexpected Execution Error","path":["orders",1,"buyer"]}]}""",
        "a 2, b 1, d 1")]
    public async Task Require_Should_ReturnField_When_SchemaOfExcludedRequirementPathIsOffline(
        bool c,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateOrderGatewayAsync();
        var request = new OperationRequest(
            """
            query($c: Boolean!) {
              orders {
                id
                shipping
                buyer {
                  id
                }
                bshipping @skip(if: $c)
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["c"] = c });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"orders":[{"bstamp":null,"id":"1","price":"P[D1]"},{"bstamp":null,"id":"2","price":"P[D2]"}]},"errors":[{"message":"A value that this field requires is not available.","path":["orders",0,"bstamp"]},{"message":"A value that this field requires is not available.","path":["orders",1,"bstamp"]}]}""",
        "a 2, b 1, d 1")]
    [InlineData(
        false,
        """{"data":{"orders":[{"bprice":null,"bstamp":null,"id":"1","price":"P[D1]"},{"bprice":null,"bstamp":null,"id":"2","price":"P[D2]"}]},"errors":[{"message":"A value that this field requires is not available.","path":["orders",0,"bprice"]},{"message":"A value that this field requires is not available.","path":["orders",0,"bstamp"]},{"message":"A value that this field requires is not available.","path":["orders",1,"bprice"]},{"message":"A value that this field requires is not available.","path":["orders",1,"bstamp"]}]}""",
        "a 2, b 1, d 1")]
    public async Task Require_Should_ReturnFields_When_SchemaOfFieldsThatAddRequirementIsOffline(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateOrderGatewayAsync();
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              orders {
                id
                price
                bprice @skip(if: $a)
                bstamp
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Fact]
    public async Task Lookup_Should_NotReturnNullForNonNullField_When_SchemaOfFieldIsOffline()
    {
        // arrange
        using var gateway = await CreatePriceGatewayAsync(offlineSchema: "b");
        var request = new OperationRequest(
            """
            query($b: Boolean!) {
              items {
                id
                y: sku @include(if: $b)
                z: price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["b"] = true });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(
            """{"data":null,"errors":[{"message":"Unexpected Execution Error","path":["items",0,"y"]}]}""",
            response);
        Assert.Equal("b 1, c 1", requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"items":[{"id":"1","y":"K1","z":null},{"id":"2","y":"K2","z":null}]},"errors":[{"message":"Unexpected Execution Error","path":["items",0,"z"]},{"message":"Unexpected Execution Error","path":["items",1,"z"]}]}""",
        "b 1, c 1, h 1")]
    [InlineData(
        false,
        """{"data":{"items":[{"id":"1","z":null},{"id":"2","z":null}]},"errors":[{"message":"Unexpected Execution Error","path":["items",0,"z"]},{"message":"Unexpected Execution Error","path":["items",1,"z"]}]}""",
        "b 1, c 1, h 1")]
    public async Task Lookup_Should_ReturnField_When_SchemaThatRequiresTheFieldIsOffline(
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreatePriceGatewayAsync(offlineSchema: "h");
        var request = new OperationRequest(
            """
            query($b: Boolean!) {
              items {
                id
                y: sku @include(if: $b)
                z: price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"items":[{"id":"1","j":"K1","k":"R1","x":null,"y":null,"z":null},{"id":"2","j":"K2","k":"R2","x":null,"y":null,"z":null}]},"errors":[{"message":"Unexpected Execution Error","path":["items",0,"x"]},{"message":"A value that this field requires is not available.","path":["items",0,"y"]},{"message":"A value that this field requires is not available.","path":["items",0,"z"]},{"message":"Unexpected Execution Error","path":["items",1,"x"]},{"message":"A value that this field requires is not available.","path":["items",1,"y"]},{"message":"A value that this field requires is not available.","path":["items",1,"z"]}]}""",
        "b 1, c 1, d 1, h 1")]
    [InlineData(
        false,
        """{"data":{"items":[{"id":"1","j":"K1","k":"R1","y":null,"z":null},{"id":"2","j":"K2","k":"R2","y":null,"z":null}]},"errors":[{"message":"A value that this field requires is not available.","path":["items",0,"y"]},{"message":"A value that this field requires is not available.","path":["items",0,"z"]},{"message":"A value that this field requires is not available.","path":["items",1,"y"]},{"message":"A value that this field requires is not available.","path":["items",1,"z"]}]}""",
        "b 1, c 1, d 1, h 1")]
    public async Task Lookup_Should_ReturnFieldsOfSecondSelection_When_SchemaThatRequiresTheFieldIsOffline(
        bool b,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreatePriceGatewayAsync(offlineSchema: "h");
        var request = new OperationRequest(
            """
            query($a: Boolean!, $b: Boolean!) {
              items @include(if: $a) {
                id
                x: price @include(if: $b)
                y: tag
                z: tax
              }
              items @include(if: $a) {
                j: sku
                k: rating
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = b });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"createItem":{"id":"2","u":"B[L[O2]]","x":null,"y":null}},"errors":[{"message":"A value that this field requires is not available.","path":["createItem","x"]},{"message":"A value that this field requires is not available.","path":["createItem","y"]}]}""",
        "b 1, c 2, d 1, e 1")]
    [InlineData(
        false,
        """{"data":{"createItem":{"id":"2","u":"B[L[O2]]","x":null,"y":null,"z":null}},"errors":[{"message":"A value that this field requires is not available.","path":["createItem","x"]},{"message":"A value that this field requires is not available.","path":["createItem","y"]},{"message":"Unexpected Execution Error","path":["createItem","z"]}]}""",
        "b 1, c 2, d 1, e 1")]
    public async Task Mutation_Should_KeepResult_When_SchemaOfRequiredFieldIsOfflineAndSelectedFieldIsConditional(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateTaxedItemGatewayAsync(offlineSchema: "d");
        var request = new OperationRequest(
            """
            mutation($a: Boolean!) {
              createItem(id: "2") {
                id
                x: both
                y: vendor {
                  id
                  name
                }
                z: rating @skip(if: $a)
                u: banner
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"createItem":{"id":"2","u":null,"x":"G[R2]"}},"errors":[{"message":"A value that this field requires is not available.","path":["createItem","u"]}]}""",
        "b 1, c 2, d 1")]
    [InlineData(
        false,
        """{"data":{"createItem":{"id":"2","u":null,"x":"G[R2]","z":null}},"errors":[{"message":"A value that this field requires is not available.","path":["createItem","u"]},{"message":"Unexpected Execution Error","path":["createItem","z"]}]}""",
        "b 1, c 2, d 1")]
    public async Task Mutation_Should_KeepResult_When_SchemaOfConditionalFieldIsOffline(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateTaxedItemGatewayAsync(offlineSchema: "b");
        var request = new OperationRequest(
            """
            mutation($a: Boolean!) {
              createItem(id: "2") {
                id
                x: grade
                z: ownerName @skip(if: $a)
                u: tax
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData(
        true,
        """{"data":{"createItem":{"id":"2","x":{"id":"1","x":null},"y":null,"z":null}},"errors":[{"message":"A value that this field requires is not available.","path":["createItem","x","x"]},{"message":"A value that this field requires is not available.","path":["createItem","y"]},{"message":"A value that this field requires is not available.","path":["createItem","z"]}]}""",
        "b 1, c 1, d 1")]
    [InlineData(
        false,
        """{"data":{"createItem":{"id":"2","x":{"id":"1"},"y":null,"z":null}},"errors":[{"message":"A value that this field requires is not available.","path":["createItem","y"]},{"message":"A value that this field requires is not available.","path":["createItem","z"]}]}""",
        "b 1, c 1, d 1")]
    public async Task Mutation_Should_KeepResult_When_NestedFieldIsConditionalAndRequiredSchemaIsOffline(
        bool a,
        string expectedResponse,
        string expectedRequests)
    {
        // arrange
        using var gateway = await CreateTaxedItemGatewayAsync(offlineSchema: "b");
        var request = new OperationRequest(
            """
            mutation($a: Boolean!) {
              createItem(id: "2") {
                id
                x: twin {
                  id
                  x: label @include(if: $a)
                }
                y: both
                z: grade
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = a });

        // act
        var (response, requests) = await ExecuteAsync(gateway, request);

        // assert
        Assert.Equal(expectedResponse, response);
        Assert.Equal(expectedRequests, requests);
    }

    // Returns the response without its extensions, with the fields of each object in alphabetical
    // order, and the number of HTTP requests to each source schema.
    private static async Task<(string Response, string Requests)> ExecuteAsync(
        Gateway gateway,
        OperationRequest request)
    {
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        var body = await result.HttpResponseMessage.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        var response = JsonNode.Parse(body)!.AsObject();
        response.Remove("extensions");

        var requests = gateway.Interactions
            .OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => $"{t.Key} {t.Value.Count}");

        return (SortFields(response)!.ToJsonString(s_jsonOptions), string.Join(", ", requests));
    }

    private static JsonNode? SortFields(JsonNode? node)
        => node switch
        {
            JsonObject value => new JsonObject(
                value
                    .OrderBy(t => t.Key, StringComparer.Ordinal)
                    .Select(t => KeyValuePair.Create(t.Key, SortFields(t.Value)))),
            JsonArray value => new JsonArray([.. value.Select(SortFields)]),
            _ => node?.DeepClone()
        };

    private Task<Gateway> CreateItemGatewayAsync(bool isRatingSchemaOffline = false)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", b => b.AddQueryType<Owners.Query>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<Items.Query>().AddMutationType<Items.Mutation>(),
                    configureServices: services => services.AddSingleton<CallCounter>())),
                ("d", CreateSourceSchema(
                    "d",
                    b => b.AddQueryType<Ratings.Query>(),
                    isOffline: isRatingSchemaOffline)),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<Banners.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreateTaxedItemGatewayAsync(string offlineSchema)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<Skus.Query>(),
                    isOffline: offlineSchema == "b")),
                ("c", CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<TaxedItems.Query>().AddMutationType<TaxedItems.Mutation>())),
                ("d", CreateSourceSchema(
                    "d",
                    b => b.AddQueryType<Ratings.Query>(),
                    isOffline: offlineSchema == "d")),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<TaxedBanners.Query>())),
                ("h", CreateSourceSchema("h", b => b.AddQueryType<Prices.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreateNodeGatewayAsync()
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", b => b.AddQueryType<NodeOwners.Query>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<NodeItems.Query>()
                        .AddGlobalObjectIdentification(o => o.MarkNodeFieldAsLookup = true)))
            ]);

    private Task<Gateway> CreateOfferGatewayAsync(bool isEstimateSchemaOffline = false)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema("b", b => b.AddQueryType<Owners.Query>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<OfferItems.Query>(),
                    configureServices: services => services.AddSingleton<CallCounter>())),
                ("f", CreateSourceSchema(
                    "f",
                    b => b.AddQueryType<Estimates.Query>(),
                    isOffline: isEstimateSchemaOffline)),
                ("g", CreateSourceSchema("g", b => b.AddQueryType<Quotes.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreateOrderGatewayAsync()
        => CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<OrderPrices.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<Orders.Query>(),
                    configureServices: services => services.AddSingleton<CallCounter>())),
                ("d", CreateSourceSchema("d", b => b.AddQueryType<Buyers.Query>(), isOffline: true)),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<Stamps.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreatePriceGatewayAsync(string offlineSchema)
        => CreateCompositeSchemaAsync(
            [
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<Skus.Query>(),
                    isOffline: offlineSchema == "b")),
                ("c", CreateSourceSchema(
                    "c",
                    b => b.AddQueryType<PriceItems.Query>(),
                    configureServices: services => services.AddSingleton<CallCounter>())),
                ("d", CreateSourceSchema("d", b => b.AddQueryType<Ratings.Query>())),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<Taxes.Query>())),
                ("h", CreateSourceSchema(
                    "h",
                    b => b.AddQueryType<Prices.Query>(),
                    isOffline: offlineSchema == "h"))
            ],
            enableGlobalObjectIdentification: false);

    public sealed class CallCounter
    {
        private int _calls;

        // The order of the list changes on every call.
        public List<T> Rotate<T>(T first, T second)
            => Interlocked.Increment(ref _calls) % 2 == 1 ? [first, second] : [second, first];
    }

    public static class Items
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] CallCounter counter)
                => counter.Rotate(new Item("1"), new Item("2"));

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string Title => $"T{Id}";

            public Item Twin => new(Id == "1" ? "2" : "1");

            public string GetLabel([Require("ownerName")] string? name) => $"L[{name}]";

            public string GetCode([Require("stock")] string? stock) => $"C[{stock}]";

            public string GetGrade([Require("rating")] string? rating) => $"G[{rating}]";

            public string GetSeal([Require("banner")] string? banner) => $"S[{banner}]";

            public Vendor GetVendor([Require("ownerName")] string? name) => new(name ?? "none");
        }

        [EntityKey("id")]
        public sealed record Vendor(string Id);
    }

    public static class Owners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string? OwnerName => Id == "1" ? "O1" : "O2";

            public string? Stock => Id == "1" ? "N1" : "N2";
        }
    }

    public static class Ratings
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);

            [Lookup]
            [Internal]
            public Vendor? GetVendorById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string? Rating => Id == "1" ? "R1" : "R2";
        }

        [EntityKey("id")]
        public sealed record Vendor(string Id)
        {
            public string? Name => $"V[{Id}]";
        }
    }

    public static class Banners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string GetTag([Require("ownerName")] string? name) => $"T[{name}]";

            public string GetBanner([Require("label")] string? label) => $"B[{label}]";
        }
    }

    public static class TaxedItems
    {
        public sealed class Query
        {
            public Item GetItem() => new("1");

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Item Twin => new(Id == "1" ? "2" : "1");

            public string? GetLabel([Require("ownerName")] string? name) => $"L[{name}]";

            public string? GetGrade([Require("rating")] string? rating) => $"G[{rating}]";

            public string? GetBoth([Require("ownerName")] string? name, [Require("rating")] string? rating)
                => $"Z[{name},{rating}]";

            public Vendor? GetVendor([Require("ownerName")] string? name) => new(name ?? "none");
        }

        [EntityKey("id")]
        public sealed record Vendor(string Id);
    }

    public static class TaxedBanners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string? GetBanner([Require("label")] string? label) => $"B[{label}]";

            public string? GetTax([Require("price")] string? price) => $"X[{price}]";
        }
    }

    public static class NodeItems
    {
        public sealed class Query
        {
            public Item GetItem() => new("1");
        }

        [Node]
        [EntityKey("id")]
        public sealed record Item([property: ID] string Id)
        {
            [NodeResolver]
            public static Item Get(string id) => new(id);

            public string GetLabel([Require("ownerName")] string? name) => $"L[{name}]";
        }
    }

    public static class NodeOwners
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById([ID<Item>] string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item([property: ID<Item>] string Id)
        {
            public string? OwnerName => Id == "1" ? "O1" : "O2";
        }
    }

    // The schema has no lookup for its items, so it cannot serve its own fields with a requirement.
    public static class OfferItems
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] CallCounter counter)
                => counter.Rotate(new Item("1"), new Item("2"));
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [Shareable]
            public string? GetEstimate([Require("stock")] string? stock) => $"unreachable {stock}";

            [Shareable]
            public string? GetQuote([Require("stock")] string? stock) => $"unreachable {stock}";
        }
    }

    public static class Estimates
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [Shareable]
            public string? Estimate => Id == "1" ? "E1" : "E2";
        }
    }

    public static class Quotes
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [Shareable]
            public string? Quote => Id == "1" ? "Q1" : "Q2";
        }
    }

    public static class Orders
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] CallCounter counter)
                => counter.Rotate(new Order("1"), new Order("2"));

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public Customer? Customer => new($"c{Id}");
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            [Shareable]
            public Address? Address => new($"a{Id[1..]}");
        }

        [EntityKey("id")]
        public sealed record Address(string Id);
    }

    public static class OrderPrices
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);

            [Lookup]
            [Internal]
            public Address? GetAddressById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public string? GetPrice([Require("customer.discount")] string? discount) => $"P[{discount}]";

            public string? GetBprice([Require("buyer.discount")] string? discount) => $"P[{discount}]";

            public string? GetShipping([Require("customer.address.zone")] string? zone) => $"S[{zone}]";

            public string? GetBshipping([Require("buyer.address.zone")] string? zone) => $"S[{zone}]";
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public string? Discount => $"D{Id[1..]}";

            public string? Level => $"L{Id[1..]}";
        }

        [EntityKey("id")]
        public sealed record Address(string Id)
        {
            public string? Zone => $"Z{Id[1..]}";
        }
    }

    public static class Buyers
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public Customer? Buyer => new($"b{Id}");
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            [Shareable]
            public Address? Address => new($"a{Id[1..]}");
        }

        [EntityKey("id")]
        public sealed record Address(string Id);
    }

    public static class Stamps
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public string? GetBstamp([Require("buyer.level")] string? level) => $"T[{level}]";
        }
    }

    public static class PriceItems
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] CallCounter counter)
                => counter.Rotate(new Item("1"), new Item("2"));
        }

        [EntityKey("id")]
        public sealed record Item(string Id);
    }

    public static class Skus
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            [Shareable]
            public string Sku => $"K{Id}";

            public string? OwnerName => $"O{Id}";
        }
    }

    public static class Taxes
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string? GetTag([Require("ownerName")] string? name) => $"T[{name}]";

            public string? GetTax([Require("price")] string? price) => $"X[{price}]";
        }
    }

    public static class Prices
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
            public string? Price => $"P{Sku[1..]}";
        }
    }
}
