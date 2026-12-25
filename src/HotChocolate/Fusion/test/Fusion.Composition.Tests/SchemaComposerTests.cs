using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.SyntaxWalkers;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion;

public sealed class SchemaComposerTests
{
    [Fact]
    public void Compose_Should_ResolveOnlyParentContext_When_RequireMapMixesParentAndRouterContext()
    {
        // arrange
        const string map = "$tenant.locale ?? $context.locale";
        var source = new SourceSchemaText(
            "A",
            $$"""
            type Query {
                tenant: Tenant
                orderById(id: ID!): Order @lookup @internal
            }

            type Tenant @context(name: "tenant") {
                locale: String!
                orders: [Order!]!
            }

            type Order @key(fields: "id") {
                id: ID!
                label(locale: String! @require(field: "{{map}}")): String!
            }

            input RouterContext @routerContext {
                locale: String @fromEnvironmentVariable(name: "LOCALE")
            }
            """);
        var composer = new SchemaComposer([source], new SchemaComposerOptions(), new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess, result.IsFailure ? result.Errors[0].Message : null);
        Assert.Equal(["tenant"], FieldSelectionMapContextNamesExtractor.Instance.Extract(
            new FieldSelectionMapParser(map).Parse()));
    }

    [Fact]
    public void Compose_Should_ReportUnsetContext_When_RequireMapReferencesArgs()
    {
        // arrange
        var source = new SourceSchemaText(
            "A",
            """
            type Query {
                value(x: ID!, input: ID! @require(field: "$args.x")): ID
            }
            """);
        var log = new CompositionLog();
        var composer = new SchemaComposer([source], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Single(log).ToString().MatchInlineSnapshot(
            """
            {
                "message": "The @require directive on argument 'Query.value(input:)' in schema 'A' references the context 'args', which is not set by any type in the schema.",
                "code": "REQUIRE_CONTEXT_NOT_SET",
                "severity": "Error",
                "coordinate": "Query.value(input:)",
                "member": "require",
                "schema": "A",
                "extensions": {}
            }
            """);
    }

    [Fact]
    public void Compose_Should_ReportUnsetContext_When_RequireMapReferencesResponse()
    {
        // arrange
        var source = new SourceSchemaText(
            "A",
            """
            type Query {
                value(input: Int! @require(field: "$response.status")): ID
            }
            """);
        var log = new CompositionLog();
        var composer = new SchemaComposer([source], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Single(log).ToString().MatchInlineSnapshot(
            """
            {
                "message": "The @require directive on argument 'Query.value(input:)' in schema 'A' references the context 'response', which is not set by any type in the schema.",
                "code": "REQUIRE_CONTEXT_NOT_SET",
                "severity": "Error",
                "coordinate": "Query.value(input:)",
                "member": "require",
                "schema": "A",
                "extensions": {}
            }
            """);
    }

    [Fact]
    public void Compose_Should_EmitExecutionMetadataDefinitions()
    {
        // arrange
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var document = result.Value.ToSyntaxNode();
        var executionMetadataDefinitions = new DocumentNode(
            document.Definitions
                .Where(definition => definition is EnumTypeDefinitionNode
                {
                    Name.Value: "fusion__NodeResolution"
                        or "fusion__ShareableFieldRuntimeTypeRouting"
                }
                    or DirectiveDefinitionNode { Name.Value: "fusion__execution" })
                .ToArray());

        executionMetadataDefinitions.ToString().MatchInlineSnapshot(
            """
            enum fusion__NodeResolution {
              GATEWAY
              SOURCE_SCHEMA
            }

            enum fusion__ShareableFieldRuntimeTypeRouting {
              SOURCE_LOCAL
              COMMON_RUNTIME_TYPES
            }

            directive @fusion__execution(
              nodeResolution: fusion__NodeResolution! = GATEWAY
              shareableFieldRuntimeTypeRouting: fusion__ShareableFieldRuntimeTypeRouting! = SOURCE_LOCAL
            ) on SCHEMA
            """);
    }

    [Fact]
    public void Compose_Should_WarnAboutInheritedPolicy_When_ImplementationFieldIsProtected()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query { search: SearchResult }

                    interface SearchResult { title: String }

                    type Article implements SearchResult { title: String @authenticated }

                    type Video implements SearchResult { title: String }
                    """)
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        Assert.Equal(
            [
                "POLICY_INHERITED:SearchResult.title",
                "POLICY_INHERITED:Video.title"
            ],
            log.Select(e => $"{e.Code}:{e.Coordinate}"));
    }

    [Theory]
    [InlineData(NodeResolution.Gateway)]
    [InlineData(NodeResolution.SourceSchema)]
    public void Compose_Should_EmitNodeResolution(NodeResolution nodeResolution)
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            Merger =
            {
                EnableGlobalObjectIdentification = nodeResolution is NodeResolution.SourceSchema,
                NodeResolution = nodeResolution
            }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var document = result.Value.ToSyntaxNode();
        var schemaDefinition = document.Definitions
            .OfType<SchemaDefinitionNode>()
            .Single();
        var executionApplication = schemaDefinition.Directives.Single(
            directive => directive.Name.Value == "fusion__execution");

        executionApplication.ToString().MatchInlineSnapshot(
            nodeResolution is NodeResolution.Gateway
                ? """
                @fusion__execution(
                  nodeResolution: GATEWAY
                  shareableFieldRuntimeTypeRouting: SOURCE_LOCAL
                )
                """
                : """
                @fusion__execution(
                  nodeResolution: SOURCE_SCHEMA
                  shareableFieldRuntimeTypeRouting: SOURCE_LOCAL
                )
                """);
    }

    [Fact]
    public void Compose_Should_NotEmitCostOptions_When_DefaultListSizeIsUnset()
    {
        // arrange
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var document = result.Value.ToSyntaxNode();
        var schemaDefinition = document.Definitions
            .OfType<SchemaDefinitionNode>()
            .Single();

        schemaDefinition.Directives
            .Where(directive => directive.Name.Value == "fusion__cost_options")
            .Select(directive => directive.ToString())
            .ToArray()
            .MatchInlineSnapshots([]);
    }

    [Fact]
    public void Compose_Should_EmitCostOptions_When_DefaultListSizeIsSet()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            Merger = { DefaultListSize = 7 }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var document = result.Value.ToSyntaxNode();
        var schemaDefinition = document.Definitions
            .OfType<SchemaDefinitionNode>()
            .Single();
        var costOptionsApplications = schemaDefinition.Directives
            .Where(directive => directive.Name.Value == "fusion__cost_options")
            .ToArray();

        var costOptionsApplication = Assert.Single(costOptionsApplications);
        costOptionsApplication.ToString().MatchInlineSnapshot(
            """
            @fusion__cost_options(defaultListSize: 7)
            """);
    }

    [Fact]
    public void Compose_Should_EmitAllCostOptions_When_AllCostSettingsAreSet()
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            Merger =
            {
                DefaultListSize = 7,
                MaxFieldCost = 100.5,
                MaxTypeCost = 200.5,
                EnforceCostLimits = false,
                SkipCostAnalyzer = true,
                MaxResponseSize = 300.5,
                CostPlanCacheSize = 400,
                CaseBudget = 500,
                CaseBudgetExceededBehavior = CaseBudgetExceededBehavior.Overestimate
            }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var document = result.Value.ToSyntaxNode();
        var schemaDefinition = document.Definitions
            .OfType<SchemaDefinitionNode>()
            .Single();
        var costOptionsApplication = schemaDefinition.Directives.Single(
            directive => directive.Name.Value == "fusion__cost_options");

        costOptionsApplication.ToString().MatchInlineSnapshot(
            """
            @fusion__cost_options(
              defaultListSize: 7
              maxFieldCost: 100.5
              maxTypeCost: 200.5
              enforceCostLimits: false
              skipAnalyzer: true
              maxResponseSize: 300.5
              costPlanCacheSize: 400
              caseBudget: 500
              caseBudgetExceededBehavior: OVERESTIMATE
            )
            """);
    }

    [Theory]
    [InlineData(ShareableFieldRuntimeTypeRouting.SourceLocal)]
    [InlineData(ShareableFieldRuntimeTypeRouting.CommonRuntimeTypes)]
    public void Compose_Should_EmitShareableFieldRuntimeTypeRouting(
        ShareableFieldRuntimeTypeRouting routing)
    {
        // arrange
        var options = new SchemaComposerOptions
        {
            ApolloFederationCompatibility = { ShareableFieldRuntimeTypeRouting = routing }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            new CompositionLog());

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var document = result.Value.ToSyntaxNode();
        var schemaDefinition = document.Definitions
            .OfType<SchemaDefinitionNode>()
            .Single();
        var executionApplication = schemaDefinition.Directives.Single(
            directive => directive.Name.Value == "fusion__execution");

        executionApplication.ToString().MatchInlineSnapshot(
            routing is ShareableFieldRuntimeTypeRouting.SourceLocal
                ? """
                @fusion__execution(
                  nodeResolution: GATEWAY
                  shareableFieldRuntimeTypeRouting: SOURCE_LOCAL
                )
                """
                : """
                @fusion__execution(
                  nodeResolution: GATEWAY
                  shareableFieldRuntimeTypeRouting: COMMON_RUNTIME_TYPES
                )
                """);
    }

    [Fact]
    public void Compose_Should_Succeed_When_FlatRequireReadsAnExternalFieldAndUnreferencedDefinitionsAreKept()
    {
        // arrange
        var log = new CompositionLog();
        var options = new SchemaComposerOptions
        {
            Merger = { RemoveUnreferencedDefinitions = false }
        };
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "Products",
                    """
                    type Query {
                      productById(id: ID!): Product @lookup
                    }

                    type Product @key(fields: "id") {
                      id: ID!
                      name: String
                      weight: Int
                    }
                    """),
                new SourceSchemaText(
                    "Shipping",
                    """
                    type Query {
                      productById(id: ID!): Product @lookup @internal
                    }

                    type Product @key(fields: "id") {
                      id: ID!
                      weight: Int @external
                      shippingCost(weight: Int @require(field: "weight")): Float
                    }
                    """)
            ],
            options,
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log.Select(e => $"{e.Code}: {e.Message}"));
    }

    [Fact]
    public void Compose_Should_ReportExternalUnused_When_NothingReferencesTheExternalFieldAndUnreferencedDefinitionsAreKept()
    {
        // arrange
        var log = new CompositionLog();
        var options = new SchemaComposerOptions
        {
            Merger = { RemoveUnreferencedDefinitions = false }
        };
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "Products",
                    """
                    type Query {
                      productById(id: ID!): Product @lookup
                    }

                    type Product @key(fields: "id") {
                      id: ID!
                      name: String
                      weight: Int
                    }
                    """),
                new SourceSchemaText(
                    "Reviews",
                    """
                    type Query {
                      reviewById(id: ID!): Review @lookup
                      productById(id: ID!): Product @lookup @internal
                    }

                    type Review @key(fields: "id") {
                      id: ID!
                      product: Product
                    }

                    type Product @key(fields: "id") {
                      id: ID!
                      name: String @external
                    }
                    """)
            ],
            options,
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "EXTERNAL_UNUSED: The external field 'Product.name' in schema 'Reviews' is not referenced by a @provides directive in the schema."
            ],
            log.Select(e => $"{e.Code}: {e.Message}"));
    }

    [Fact]
    public void Compose_Should_Fail_When_GlobalObjectIdentificationIsDisabledForSourceSchemaNodeResolution()
    {
        // arrange
        var log = new CompositionLog();
        var options = new SchemaComposerOptions
        {
            Merger = { NodeResolution = NodeResolution.SourceSchema }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "Source-schema node resolution requires global object identification to be enabled.",
                "code": "INVALID_NODE_RESOLUTION",
                "severity": "Error",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_TheIsFieldSelectionIsOnlyAContextPath()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                        tenantById(tenant: ID! @is(field: "$tenantContext.id")): Tenant @lookup
                    }

                    type Tenant @context(name: "tenantContext") {
                        id: ID!
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The @is directive on argument 'Query.tenantById(tenant:)' in schema 'A' contains a context path. A context path is only allowed in the 'field' argument of the @require directive.",
                "code": "IS_FIELDS_HAS_CONTEXT_PATH",
                "severity": "Error",
                "coordinate": "Query.tenantById(tenant:)",
                "member": "is",
                "schema": "A",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_NodeResolutionIsInvalid()
    {
        // arrange
        var log = new CompositionLog();
        var options = new SchemaComposerOptions
        {
            Merger = { NodeResolution = (NodeResolution)42 }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The node resolution mode '42' is invalid.",
                "code": "INVALID_NODE_RESOLUTION",
                "severity": "Error",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_ShareableFieldRuntimeTypeRoutingIsInvalid()
    {
        // arrange
        var log = new CompositionLog();
        var options = new SchemaComposerOptions
        {
            ApolloFederationCompatibility =
            {
                ShareableFieldRuntimeTypeRouting = (ShareableFieldRuntimeTypeRouting)42
            }
        };
        var composer = new SchemaComposer(
            [new SourceSchemaText("A", "type Query { ping: String }")],
            options,
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The shareable field runtime type routing mode '42' is invalid.",
                "code": "INVALID_SHAREABLE_FIELD_RUNTIME_TYPE_ROUTING",
                "severity": "Error",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_MergedDeprecatedTypeIsReferencedByNonDeprecatedField()
    {
        // arrange
        // Both source schemas are valid on their own. The first one deprecates 'Product' and
        // deprecates the field returning it, the second one neither deprecates 'Product' nor the
        // field returning it.
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                        productById(id: ID!): Product @deprecated(reason: "Use item.")
                    }

                    type Product @deprecated(reason: "Use Item.") {
                        id: ID! @shareable
                    }
                    """),
                new SourceSchemaText(
                    "B",
                    """
                    type Query {
                        product: Product
                    }

                    type Product {
                        id: ID! @shareable
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The merged field 'product' in type 'Query' cannot reference the deprecated type 'Product'. Either deprecate the field or change its return type.",
                "code": "REFERENCE_TO_DEPRECATED_TYPE",
                "severity": "Error",
                "coordinate": "Query.product",
                "member": "product",
                "schema": "default",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Succeed_When_CursorFieldAndArgumentAreValid()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "Events",
                    """
                    type Query {
                        version: String
                    }

                    type Subscription {
                        onUserChanged(after: String @eventCursor): UserChangedEvent
                            @eventStream(message: "{ id changeType }")
                    }

                    type UserChangedEvent {
                        id: ID!
                        changeType: String!
                        cursor: String @eventCursor
                    }
                    """)
            ],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        result.Value.MatchInlineSnapshot(
            """
            schema {
                query: Query
                subscription: Subscription
            }

            type Query @fusion__type(schema: EVENTS) {
                version: String @fusion__field(schema: EVENTS)
            }

            type Subscription @fusion__type(schema: EVENTS) {
                onUserChanged(after: String @fusion__inputField(schema: EVENTS)): UserChangedEvent
                    @fusion__field(schema: EVENTS)
                    @fusion__eventStream(
                        schema: EVENTS
                        topics: ["onUserChanged"]
                        message: "{ id changeType }"
                        cursorField: "cursor"
                        cursorArgument: "after"
                    )
            }

            type UserChangedEvent @fusion__type(schema: EVENTS) {
                changeType: String! @fusion__field(schema: EVENTS)
                cursor: String @fusion__field(schema: EVENTS)
                id: ID! @fusion__field(schema: EVENTS)
            }
            """);
    }

    [Fact]
    public void Compose_Should_Succeed_When_InvalidFieldDeprecationIsWarning()
    {
        // arrange
        // 'User.name' is deprecated but the 'Node.name' it implements is not, which the schema
        // validator reports as HCV0011. It defaults to a warning, so composition proceeds.
        var log = new CompositionLog();
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    interface Node {
                        id: ID!
                        name: String
                    }

                    type User implements Node {
                        id: ID!
                        name: String @deprecated(reason: "Use fullName.")
                    }

                    type Query {
                        user: User
                    }
                    """)
            ],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            log);

        // act
        var result = schemaComposer.Compose();

        // assert
        // The schema validator reports the same HCV0011 warning once per validation pass, so the
        // log carries two identical entries.
        Assert.True(result.IsSuccess);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The field 'User.name' must not be deprecated without the corresponding field in the interface 'Node' being deprecated. (Schema: 'A')",
                "code": "HCV0011",
                "severity": "Warning",
                "coordinate": "User.name",
                "member": "name",
                "schema": "A",
                "extensions": {
                    "field": "name",
                    "implementedField": "name",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Objects.Type-Validation"
                }
            }
            """,
            """
            {
                "message": "The field 'User.name' must not be deprecated without the corresponding field in the interface 'Node' being deprecated. (Schema: 'A')",
                "code": "HCV0011",
                "severity": "Warning",
                "coordinate": "User.name",
                "member": "name",
                "schema": "A",
                "extensions": {
                    "field": "name",
                    "implementedField": "name",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Objects.Type-Validation"
                }
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_InvalidFieldDeprecationIsError()
    {
        // arrange
        // The same deprecation inconsistency, but the source schema opts into treating it as an
        // error, so composition fails.
        var log = new CompositionLog();
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    interface Node {
                        id: ID!
                        name: String
                    }

                    type User implements Node {
                        id: ID!
                        name: String @deprecated(reason: "Use fullName.")
                    }

                    type Query {
                        user: User
                    }
                    """)
            ],
            new SchemaComposerOptions
            {
                Merger = { AddFusionDefinitions = false },
                SourceSchemas =
                {
                    ["A"] = new SourceSchemaOptions
                    {
                        InvalidFieldDeprecationSeverity = LogSeverity.Error
                    }
                }
            },
            log);

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The field 'User.name' must not be deprecated without the corresponding field in the interface 'Node' being deprecated. (Schema: 'A')",
                "code": "HCV0011",
                "severity": "Error",
                "coordinate": "User.name",
                "member": "name",
                "schema": "A",
                "extensions": {
                    "field": "name",
                    "implementedField": "name",
                    "specifiedBy": "https://spec.graphql.org/September2025/#sec-Objects.Type-Validation"
                }
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_SatisfiabilityEnabledAndSchemaUnsatisfiable()
    {
        // arrange
        // 'User' is reachable from both schemas, but neither exposes a lookup, so the field owned by
        // the other schema cannot be reached. Satisfiability validation is enabled by default.
        var log = new CompositionLog();
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                        profileById(id: ID!): Profile
                    }

                    type Profile {
                        id: ID!
                        user: User
                    }

                    type User {
                        id: ID! @shareable
                        name: String
                    }
                    """),
                new SourceSchemaText(
                    "B",
                    """
                    type Query {
                        orders: [Order]
                    }

                    type Order {
                        id: ID!
                        user: User
                    }

                    type User {
                        id: ID! @shareable
                        membershipStatus: String
                    }
                    """)
            ],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            log);

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsFailure);
        // Two distinct unsatisfiable paths are reported; order them so the snapshot is stable
        // regardless of the order the validator emits them in.
        log.Select(e => e.Message)
            .Order(StringComparer.Ordinal)
            .MatchInlineSnapshots(
            [
                """
                Unable to access the field 'User.membershipStatus'.
                  Unable to transition between schemas 'A' and 'B' for access to field 'B:User.membershipStatus<String>'.
                    No lookups found for type 'User' in schema 'B'.
                """,
                """
                Unable to access the field 'User.name'.
                  Unable to transition between schemas 'B' and 'A' for access to field 'A:User.name<String>'.
                    No lookups found for type 'User' in schema 'A'.
                """
            ]);
    }

    [Fact]
    public void Compose_Should_FailWithLookupMustHaveArgumentsError_When_LookupFieldHasNoArguments()
    {
        // arrange
        var log = new CompositionLog();
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                        product: Product @lookup @internal
                    }

                    type Product {
                        id: ID!
                        name: String
                    }
                    """)
            ],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            log);

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The lookup field 'Query.product' in schema 'A' must declare at least one argument.",
                "code": "LOOKUP_MUST_HAVE_ARGUMENTS",
                "severity": "Error",
                "coordinate": "Query.product",
                "member": "product",
                "schema": "A",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_NotProduceShareableError_When_TagExclusionOrphansType()
    {
        // arrange
        // Schema A's Product is only reachable via Mutation. When Mutation is removed by
        // tag exclusion, Product becomes orphaned. Without pruning, Product.name would
        // collide with Schema B's Product.name and trigger an InvalidFieldSharing error.
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                        book(id: ID!): Book @lookup
                    }

                    type Mutation @tag(name: "internal") {
                        createProduct(name: String!): Product
                    }

                    type Book {
                        id: ID!
                        title: String!
                    }

                    type Product {
                        id: ID!
                        name: String!
                    }

                    directive @tag(name: String!) repeatable on OBJECT
                    """),
                new SourceSchemaText(
                    "B",
                    """
                    type Query {
                        productById(id: ID!): Product @lookup
                    }

                    type Product {
                        id: ID!
                        name: String!
                    }
                    """)
            ],
            new SchemaComposerOptions
            {
                Merger = { AddFusionDefinitions = false },
                SourceSchemas =
                {
                    ["A"] = new SourceSchemaOptions
                    {
                        Preprocessor = new SourceSchemaPreprocessorOptions
                        {
                            ExcludeByTag = ["internal"]
                        }
                    }
                }
            },
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        result.Value.MatchInlineSnapshot(
            """
            schema {
                query: Query
            }

            type Query @fusion__type(schema: A) @fusion__type(schema: B) {
                book(id: ID! @fusion__inputField(schema: A)): Book @fusion__field(schema: A)
                productById(id: ID! @fusion__inputField(schema: B)): Product
                    @fusion__field(schema: B)
            }

            type Book
                @fusion__type(schema: A)
                @fusion__lookup(
                    schema: A
                    key: "id"
                    field: "book(id: ID!): Book"
                    map: ["id"]
                    path: null
                    internal: false
                ) {
                id: ID! @fusion__field(schema: A)
                title: String! @fusion__field(schema: A)
            }

            type Product
                @fusion__type(schema: B)
                @fusion__lookup(
                    schema: B
                    key: "id"
                    field: "productById(id: ID!): Product"
                    map: ["id"]
                    path: null
                    internal: false
                ) {
                id: ID! @fusion__field(schema: B)
                name: String! @fusion__field(schema: B)
            }
            """);
    }

    [Fact]
    public void Compose_Should_ApplyExtensions_When_ExtensionsAreProvided()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                        productById1(id: ID!): Product
                        productById2(id: ID!): Product
                        lookups: InternalLookups!
                    }

                    type Product {
                        id: ID!
                        hidden: Int
                    }

                    type InternalLookups {
                        productBySku(sku: ID!): Product
                    }
                    """,
                    """
                    extend type Query {
                        productById1(id: ID!): Product @lookup
                        productById2(id: ID!): Product @internal
                        lookups: InternalLookups! @internal
                    }

                    extend type Product {
                        sku: String!
                        hidden: Int @inaccessible
                    }

                    extend type InternalLookups @internal {
                        productBySku(sku: ID!): Product @lookup
                    }
                    """)
            ],
            new SchemaComposerOptions { Merger = { AddFusionDefinitions = false } },
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        result.Value.MatchInlineSnapshot(
            """
            schema {
                query: Query
            }

            type Query @fusion__type(schema: A) {
                productById1(id: ID! @fusion__inputField(schema: A)): Product
                    @fusion__field(schema: A)
            }

            type Product
                @fusion__type(schema: A)
                @fusion__lookup(
                    schema: A
                    key: "id"
                    field: "productById1(id: ID!): Product"
                    map: ["id"]
                    path: null
                    internal: false
                )
                @fusion__lookup(
                    schema: A
                    key: "sku"
                    field: "productBySku(sku: ID!): Product"
                    map: ["sku"]
                    path: "lookups"
                    internal: true
                ) {
                hidden: Int @fusion__field(schema: A) @fusion__inaccessible
                id: ID! @fusion__field(schema: A)
                sku: String! @fusion__field(schema: A)
            }
            """);
    }

    [Fact]
    public void Compose_Should_UnionEnumValues_When_OutputOnlyEnumDiffersAcrossApolloSubgraphs()
    {
        // arrange
        // Both Apollo subgraphs define "OrderPriority" with differing values, but the enum is
        // only used in output positions, so the values are merged by union.
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "catalog",
                    """
                    extend schema
                        @link(
                            url: "https://specs.apollo.dev/federation/v2.3"
                            import: ["@key"])

                    type Query {
                        orderById: Order
                    }

                    type Order @key(fields: "id") {
                        id: ID!
                        priority: OrderPriority
                    }

                    enum OrderPriority {
                        LOW
                        HIGH
                        RUSH
                    }
                    """),
                new SourceSchemaText(
                    "warehouse",
                    """
                    extend schema
                        @link(
                            url: "https://specs.apollo.dev/federation/v2.3"
                            import: ["@key"])

                    type Query {
                        trackedOrder: Order
                    }

                    type Order @key(fields: "id") {
                        id: ID!
                        fulfillmentPriority: OrderPriority
                    }

                    enum OrderPriority {
                        LOW
                        HIGH
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var enumType = result.Value.ToSyntaxNode().Definitions
            .OfType<EnumTypeDefinitionNode>()
            .Single(definition => definition.Name.Value == "OrderPriority");

        enumType.ToString().MatchInlineSnapshot(
            """
            enum OrderPriority
              @fusion__type(schema: CATALOG)
              @fusion__type(schema: WAREHOUSE) {
              LOW @fusion__enumValue(schema: CATALOG) @fusion__enumValue(schema: WAREHOUSE)
              HIGH @fusion__enumValue(schema: CATALOG) @fusion__enumValue(schema: WAREHOUSE)
              RUSH @fusion__enumValue(schema: CATALOG)
            }
            """);
    }

    [Fact]
    public void Compose_Should_UnionEnumValues_When_OutputOnlyEnumValuesDifferSymmetricallyAcrossApolloSubgraphs()
    {
        // arrange
        // Each Apollo subgraph declares a value for "OrderPriority" that the other lacks, but
        // the enum is only used in output positions, so the values are merged by union.
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "catalog",
                    """
                    extend schema
                        @link(
                            url: "https://specs.apollo.dev/federation/v2.3"
                            import: ["@key"])

                    type Query {
                        orderById: Order
                    }

                    type Order @key(fields: "id") {
                        id: ID!
                        priority: OrderPriority
                    }

                    enum OrderPriority {
                        LOW
                        RUSH
                    }
                    """),
                new SourceSchemaText(
                    "warehouse",
                    """
                    extend schema
                        @link(
                            url: "https://specs.apollo.dev/federation/v2.3"
                            import: ["@key"])

                    type Query {
                        trackedOrder: Order
                    }

                    type Order @key(fields: "id") {
                        id: ID!
                        fulfillmentPriority: OrderPriority
                    }

                    enum OrderPriority {
                        LOW
                        EXPRESS
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var enumType = result.Value.ToSyntaxNode().Definitions
            .OfType<EnumTypeDefinitionNode>()
            .Single(definition => definition.Name.Value == "OrderPriority");

        enumType.ToString().MatchInlineSnapshot(
            """
            enum OrderPriority
              @fusion__type(schema: CATALOG)
              @fusion__type(schema: WAREHOUSE) {
              LOW @fusion__enumValue(schema: CATALOG) @fusion__enumValue(schema: WAREHOUSE)
              RUSH @fusion__enumValue(schema: CATALOG)
              EXPRESS @fusion__enumValue(schema: WAREHOUSE)
            }
            """);
    }

    [Fact]
    public void Compose_Should_ReportEnumValuesMismatch_When_StrictMergeBehaviorConfigured()
    {
        // arrange
        // The strict merge behavior overrules the Apollo subgraph detection, so the differing
        // output-only enum values are reported.
        var log = new CompositionLog();
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "catalog",
                    """
                    extend schema
                        @link(
                            url: "https://specs.apollo.dev/federation/v2.3"
                            import: ["@key"])

                    type Query {
                        orderById: Order
                    }

                    type Order @key(fields: "id") {
                        id: ID!
                        priority: OrderPriority
                    }

                    enum OrderPriority {
                        LOW
                        HIGH
                        RUSH
                    }
                    """),
                new SourceSchemaText(
                    "warehouse",
                    """
                    extend schema
                        @link(
                            url: "https://specs.apollo.dev/federation/v2.3"
                            import: ["@key"])

                    type Query {
                        trackedOrder: Order
                    }

                    type Order @key(fields: "id") {
                        id: ID!
                        fulfillmentPriority: OrderPriority
                    }

                    enum OrderPriority {
                        LOW
                        HIGH
                    }
                    """)
            ],
            new SchemaComposerOptions
            {
                Merger = { EnumValuesMergeBehavior = EnumValuesMergeBehavior.Strict }
            },
            log);

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsFailure);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
                "message": "The enum type 'OrderPriority' in schema 'warehouse' must define the value 'RUSH'.",
                "code": "ENUM_VALUES_MISMATCH",
                "severity": "Error",
                "coordinate": "OrderPriority",
                "member": "OrderPriority",
                "schema": "warehouse",
                "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void SourceSchemaRules_Should_ContainTheRegisteredRuleSet()
    {
        // act
        var rules = SchemaComposer.SourceSchemaRules.Select(r => r.GetType().Name);

        // assert
        Assert.Equal(
            [
                "PolicyDirectiveArgumentRule",
                "PolicyOnInterfaceObjectRule",
                "ContextNameInvalidRule",
                "ContextOnInterfaceObjectRule",
                "CostDirectiveDefinitionRule",
                "DisallowedInaccessibleElementsRule",
                "ExternalOnInterfaceRule",
                "ExternalOverrideCollisionRule",
                "ExternalProvidesCollisionRule",
                "ExternalRequireCollisionRule",
                "ExternalUnusedRule",
                "EventCursorMarkerRule",
                "InterfaceObjectKeyMissingRule",
                "InvalidShareableUsageRule",
                "IsFieldsHasContextPathRule",
                "IsInvalidFieldTypeRule",
                "IsInvalidSyntaxRule",
                "IsInvalidUsageRule",
                "KeyDirectiveInFieldsArgumentRule",
                "KeyFieldsSelectInvalidTypeRule",
                "KeyInvalidArgumentsRule",
                "KeyInvalidFieldsTypeRule",
                "KeyInvalidSyntaxRule",
                "ListSizeDirectiveArgumentRule",
                "LookupMustHaveArgumentsRule",
                "LookupReturnsListRule",
                "LookupReturnsNonNullableTypeRule",
                "OverrideFromSelfRule",
                "OverrideOnInterfaceRule",
                "ProvidesDirectiveInFieldsArgumentRule",
                "ProvidesFieldsHasArgumentsRule",
                "ProvidesFieldsMissingExternalRule",
                "ProvidesInvalidFieldsRule",
                "ProvidesInvalidFieldsTypeRule",
                "ProvidesInvalidSyntaxRule",
                "ProvidesOnNonCompositeFieldRule",
                "QueryRootTypeInaccessibleRule",
                "RequireContextDefaultValueRule",
                "RequireContextNotSetRule",
                "RequireContextOnInterfaceRule",
                "RequireInvalidFieldTypeRule",
                "RequireInvalidSyntaxRule",
                "RootMutationUsedRule",
                "RootQueryUsedRule",
                "RootSubscriptionUsedRule",
                "EventStreamMessageInvalidFieldsRule",
                "EventStreamTopicsEmptyRule"
            ],
            rules);
    }

    [Fact]
    public void PreMergeRules_Should_ContainTheRegisteredRuleSet()
    {
        // act
        var rules = SchemaComposer
            .CreatePreMergeRules(new SchemaComposerOptions())
            .Select(r => r.GetType().Name);

        // assert
        Assert.Equal(
            [
                "PolicyDirectiveRule",
                "EnumValuesMismatchRule",
                "ExternalArgumentDefaultMismatchRule",
                "ExternalArgumentMissingRule",
                "ExternalArgumentTypeMismatchRule",
                "ExternalMissingOnBaseRule",
                "ExternalTypeMismatchRule",
                "FieldArgumentNotSharedRule",
                "FieldArgumentTypesMergeableRule",
                "FieldWithMissingRequiredArgumentRule",
                "InputFieldDefaultMismatchRule",
                "InputFieldNotSharedRule",
                "InputFieldTypesMergeableRule",
                "InputWithMissingRequiredFieldsRule",
                "InputWithMissingOneOfRule",
                "InterfaceObjectKeyMismatchRule",
                "InterfaceObjectNoInterfaceRule",
                "InvalidFieldSharingRule",
                "MultipleEventStreamSourcesRule",
                "OptInFeatureStabilityMismatchRule",
                "OutputFieldTypesMergeableRule",
                "SpecifiedByUrlMismatchRule",
                "TypeKindMismatchRule"
            ],
            rules);
    }

    [Fact]
    public void PostMergeRules_Should_ContainTheRegisteredRuleSet()
    {
        // act
        var rules = SchemaComposer
            .CreatePostMergeRules(new SchemaComposerOptions())
            .Select(r => r.GetType().Name);

        // assert
        Assert.Equal(
            [
                "PolicyInheritedRule",
                "PolicyTransitiveRequirementsRule",
                "EmptyMergedEnumTypeRule",
                "EmptyMergedInputObjectTypeRule",
                "EmptyMergedInterfaceTypeRule",
                "EmptyMergedObjectTypeRule",
                "EmptyMergedUnionTypeRule",
                "EnumTypeDefaultValueInaccessibleRule",
                "EventStreamMessageAbstractTypeRequiresTypeNameRule",
                "ImplementedByInaccessibleRule",
                "ImplementWithoutDefaultRule",
                "InterfaceFieldNoImplementationRule",
                "InterfaceObjectFieldRequiresImplementRule",
                "InvalidMergedGraphQLRule",
                "InvalidProjectedFieldSharingRule",
                "IsInvalidFieldsRule",
                "KeyInvalidFieldsRule",
                "NonNullInputFieldIsInaccessibleRule",
                "NoQueriesRule",
                "ReferenceToDeprecatedTypeRule",
                "ReferenceToInaccessibleTypeRule",
                "ReferenceToInternalTypeRule",
                "RequireInvalidFieldsRule",
                "UnreachableSourceFieldRule"
            ],
            rules);
    }

    [Fact]
    public void Compose_Should_ReportOnlyInvalidSchema_When_ValidSchemaFollowsIt()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    // lang=graphql
                    """
                    schema {
                        query: Query
                    }

                    type Receipt {
                        id: ID!
                        total: Int
                    }
                    """),
                new SourceSchemaText("B", "type Query { ping: String }")
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Errors);
        Assert.Equal("Source schema parsing failed.", error.Message);
        var entry = Assert.Single(log);
        Assert.Equal("A", entry.Schema?.Name);
        Assert.Equal(
            "Invalid GraphQL in source schema. Exception message: "
            + "The query root type 'Query' is not defined..",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_KeepClientDirective_When_EveryApolloSubgraphDefinesIt()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "catalog",
                    """
                    extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

                    directive @marker(note: String!) on FIELD

                    type Product @key(fields: "id") {
                      id: ID!
                      name: String
                    }

                    type Query {
                      products: [Product]
                    }
                    """),
                new SourceSchemaText(
                    "pricing",
                    """
                    extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

                    directive @marker(note: String!) on FIELD

                    type Product @key(fields: "id") {
                      id: ID!
                      price: Int
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var clientDirectives = new DocumentNode(
            result.Value.ToSyntaxNode().Definitions
                .OfType<DirectiveDefinitionNode>()
                .Where(definition => !definition.Name.Value.StartsWith("fusion__", StringComparison.Ordinal))
                .ToArray());

        clientDirectives.ToString().MatchInlineSnapshot(
            """
            directive @marker(note: String!) on FIELD
            """);
    }

    [Fact]
    public void Compose_Should_DeprecateClientDirective_When_ADirectiveExtensionDeprecatesIt()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "A",
                    """
                    type Query {
                      a: String
                    }

                    directive @marker on FIELD

                    extend directive @marker @deprecated(reason: "Use @label.")
                    """),
                new SourceSchemaText(
                    "B",
                    """
                    type Query {
                      b: String
                    }

                    directive @marker on FIELD
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var clientDirectives = new DocumentNode(
            result.Value.ToSyntaxNode().Definitions
                .OfType<DirectiveDefinitionNode>()
                .Where(definition => !definition.Name.Value.StartsWith(
                    "fusion__",
                    StringComparison.Ordinal))
                .ToArray());

        clientDirectives.ToString().MatchInlineSnapshot(
            """
            directive @marker @deprecated(reason: "Use @label.") on FIELD
            """);
    }

    [Fact]
    public void Compose_Should_KeepClientDirectiveArgumentTypes_When_OnlyTheDirectiveReferencesThem()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    directive @marker(level: Level!, options: MarkerOptions) on FIELD | VARIABLE_DEFINITION

                    enum Level {
                      LOW
                      HIGH
                    }

                    input MarkerOptions {
                      note: String
                    }

                    type Query {
                      a: String
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    directive @marker(level: Level!, options: MarkerOptions) on FIELD | VARIABLE_DEFINITION

                    enum Level {
                      LOW
                      HIGH
                    }

                    input MarkerOptions {
                      note: String
                    }

                    type Query {
                      b: String
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var clientDirectiveDefinitions = new DocumentNode(
            result.Value.ToSyntaxNode().Definitions
                .Where(definition => definition
                    is DirectiveDefinitionNode { Name.Value: "marker" }
                    or EnumTypeDefinitionNode { Name.Value: "Level" }
                    or InputObjectTypeDefinitionNode { Name.Value: "MarkerOptions" })
                .ToArray());

        clientDirectiveDefinitions.ToString().MatchInlineSnapshot(
            """
            input MarkerOptions @fusion__type(schema: A) @fusion__type(schema: B) {
              note: String @fusion__inputField(schema: A) @fusion__inputField(schema: B)
            }

            enum Level @fusion__type(schema: A) @fusion__type(schema: B) {
              LOW @fusion__enumValue(schema: A) @fusion__enumValue(schema: B)
              HIGH @fusion__enumValue(schema: A) @fusion__enumValue(schema: B)
            }

            directive @marker(level: Level!, options: MarkerOptions) on
              | FIELD
              | VARIABLE_DEFINITION
            """);
    }

    [Fact]
    public void Compose_Should_PruneClientDirectiveArgumentTypes_When_ASourceDoesNotDefineTheDirective()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    directive @marker(level: Level) on FIELD

                    enum Level {
                      LOW
                      HIGH
                    }

                    type Query {
                      a: String
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    enum Level {
                      LOW
                      MEDIUM
                    }

                    type Query {
                      b: Level
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var definitions = new DocumentNode(
            result.Value.ToSyntaxNode().Definitions
                .Where(definition => definition
                    is DirectiveDefinitionNode { Name.Value: "marker" }
                    or EnumTypeDefinitionNode { Name.Value: "Level" })
                .ToArray());

        definitions.ToString().MatchInlineSnapshot(
            """
            enum Level @fusion__type(schema: B) {
              LOW @fusion__enumValue(schema: B)
              MEDIUM @fusion__enumValue(schema: B)
            }
            """);
    }

    [Fact]
    public void Compose_Should_Succeed_When_OneSidedClientDirectiveArgumentTypeSharesANameWithAnObjectType()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    directive @marker(level: Level) on FIELD

                    enum Level {
                      LOW
                      HIGH
                    }

                    type Query {
                      a: String
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    type Level {
                      name: String
                    }

                    type Query {
                      b: Level
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        var definitions = new DocumentNode(
            result.Value.ToSyntaxNode().Definitions
                .Where(definition => definition
                    is DirectiveDefinitionNode { Name.Value: "marker" }
                    or ObjectTypeDefinitionNode { Name.Value: "Level" }
                    or EnumTypeDefinitionNode { Name.Value: "Level" })
                .ToArray());

        definitions.ToString().MatchInlineSnapshot(
            """
            type Level @fusion__type(schema: B) {
              name: String @fusion__field(schema: B)
            }
            """);
    }

    [Fact]
    public void Compose_Should_DropClientDirective_When_ArgumentEnumValuesDiffer()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    directive @format(style: Style) on FIELD

                    directive @marker(note: String) on FIELD

                    enum Style {
                      A
                      B
                    }

                    type Query {
                      a: String
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    directive @format(style: Style) on FIELD

                    directive @marker(note: String) on FIELD

                    enum Style {
                      A
                      B
                      C
                    }

                    type Query {
                      b: String
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        PrintClientDirectivesAndTypes(result.Value, "Style").MatchInlineSnapshot(
            """
            directive @marker(note: String) on FIELD
            """);
    }

    [Fact]
    public void Compose_Should_DropClientDirective_When_NestedArgumentInputTypesDiffer()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    directive @format(options: FormatOptions) on FIELD

                    directive @marker(note: String) on FIELD

                    input FormatOptions {
                      inner: InnerOptions
                    }

                    input InnerOptions {
                      x: String!
                    }

                    type Query {
                      a: String
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    directive @format(options: FormatOptions) on FIELD

                    directive @marker(note: String) on FIELD

                    input FormatOptions {
                      inner: InnerOptions
                    }

                    input InnerOptions {
                      y: String
                    }

                    type Query {
                      b: String
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        PrintClientDirectivesAndTypes(result.Value, "FormatOptions", "InnerOptions").MatchInlineSnapshot(
            """
            directive @marker(note: String) on FIELD
            """);
    }

    [Fact]
    public void Compose_Should_DropClientDirective_When_ArgumentTypeHasInaccessibleField()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    directive @format(options: FormatOptions) on FIELD

                    directive @marker(note: String) on FIELD

                    input FormatOptions {
                      secret: String! @inaccessible
                      note: String
                    }

                    type Query {
                      a: String
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    directive @format(options: FormatOptions) on FIELD

                    directive @marker(note: String) on FIELD

                    input FormatOptions {
                      secret: String! @inaccessible
                      note: String
                    }

                    type Query {
                      b: String
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        PrintClientDirectivesAndTypes(result.Value, "FormatOptions").MatchInlineSnapshot(
            """
            directive @marker(note: String) on FIELD
            """);
    }

    [Fact]
    public void Compose_Should_MergeOutputEnumByUnion_When_ClientDirectiveArgumentEnumValuesDiffer()
    {
        // arrange
        var schemaComposer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "a",
                    """
                    extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

                    directive @marker(level: Level) on FIELD

                    enum Level {
                      LOW
                      HIGH
                    }

                    type Query {
                      levelA: Level
                    }
                    """),
                new SourceSchemaText(
                    "b",
                    """
                    extend schema @link(url: "https://specs.apollo.dev/federation/v2.3", import: ["@key"])

                    directive @marker(level: Level) on FIELD

                    enum Level {
                      LOW
                      MEDIUM
                    }

                    type Query {
                      levelB: Level
                    }
                    """)
            ],
            new SchemaComposerOptions(),
            new CompositionLog());

        // act
        var result = schemaComposer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        PrintClientDirectivesAndTypes(result.Value, "Level").MatchInlineSnapshot(
            """
            enum Level @fusion__type(schema: A) @fusion__type(schema: B) {
              LOW @fusion__enumValue(schema: A) @fusion__enumValue(schema: B)
              HIGH @fusion__enumValue(schema: A)
              MEDIUM @fusion__enumValue(schema: B)
            }
            """);
    }

    [Fact]
    public void Compose_Should_ReportKeyInvalidFieldsType_When_LookupReturnsTypeWithNonStringKey()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "Accounts",
                    """
                    type Query { userById(id: ID!): User @lookup }

                    type User @key(fields: true) { id: ID! name: String }
                    """)
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "KEY_INVALID_FIELDS_TYPE: A @key directive on type 'User' in schema 'Accounts' "
                + "must specify a string value for the 'fields' argument."
            ],
            log.Select(e => $"{e.Code}: {e.Message}"));
    }

    [Fact]
    public void Compose_Should_ReportKeyInvalidFieldsType_When_ImplementedInterfaceHasNonStringKey()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "Accounts",
                    """
                    type Query { nodes: [Entity] }

                    interface Entity @key(fields: true) { id: ID! }

                    type User implements Entity { id: ID! name: String }
                    """)
            ],
            new SchemaComposerOptions(),
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "KEY_INVALID_FIELDS_TYPE: A @key directive on type 'Entity' in schema 'Accounts' "
                + "must specify a string value for the 'fields' argument."
            ],
            log.Select(e => $"{e.Code}: {e.Message}"));
    }

    [Fact]
    public void Compose_Should_ReportKeyInvalidFieldsType_When_ShareableIsInferredForTypeWithNonStringKey()
    {
        // arrange
        var log = new CompositionLog();
        var options = new SchemaComposerOptions();
        options.SourceSchemas["Accounts"] = new SourceSchemaOptions
        {
            Preprocessor = { InferShareable = true }
        };
        var composer = new SchemaComposer(
            [
                new SourceSchemaText(
                    "Accounts",
                    """
                    type Query { user: User }

                    type User @key(fields: true) { id: ID! name: String }
                    """),
                new SourceSchemaText(
                    "Reviews",
                    """
                    type Query { reviewedUser: User }

                    type User @key(fields: true) { id: ID! name: String }
                    """)
            ],
            options,
            log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Equal(
            [
                "KEY_INVALID_FIELDS_TYPE: A @key directive on type 'User' in schema 'Accounts' "
                + "must specify a string value for the 'fields' argument.",
                "KEY_INVALID_FIELDS_TYPE: A @key directive on type 'User' in schema 'Reviews' "
                + "must specify a string value for the 'fields' argument."
            ],
            log.Select(e => $"{e.Code}: {e.Message}"));
    }

    private static string PrintClientDirectivesAndTypes(
        MutableSchemaDefinition schema,
        params string[] typeNames)
    {
        var definitions = schema.ToSyntaxNode().Definitions
            .Where(definition => definition switch
            {
                DirectiveDefinitionNode directiveDefinition
                    => !directiveDefinition.Name.Value.StartsWith("fusion__", StringComparison.Ordinal),
                INamedSyntaxNode namedType => typeNames.Contains(namedType.Name.Value),
                _ => false
            })
            .ToArray();

        return new DocumentNode(definitions).ToString();
    }
}
