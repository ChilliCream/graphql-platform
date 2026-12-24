namespace HotChocolate.Fusion.Planning;

public sealed class RequirementAbstractTypeTests : FusionTestBase
{
    [Fact]
    public void Plan_Should_FetchFieldPerType_When_RequirementPassesExternalInterfaceField()
    {
        // arrange
        // c declares Media.owner but Photo.owner is external in c and served by b.
        var schema = ComposeSchema(
            ProviderSchema,
            CatalogSchema,
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldPerType_When_ExternalFieldIsRequiredInSameSchema()
    {
        // arrange
        // c keeps Photo.owner as an external field because Item.photoOwner requires it.
        var schema = ComposeSchema(
            ProviderSchemaWithItemPhoto,
            CatalogSchemaWithPhotoOwner,
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldPerType_When_RequiringFieldIsDeferred()
    {
        // arrange
        var schema = ComposeSchema(ProviderSchema, CatalogSchema, LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                ... @defer {
                  ownerLabel
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldsPerType_When_RequirementPassesTwoInterfaceFields()
    {
        // arrange
        // Photo.owner and Company.name, of the interfaces Media and Party, are external in c.
        var schema = ComposeSchema(
            """
            # name: b
            type Query {
              photoById(id: String!): Photo @lookup
              companyById(id: String!): Company @lookup
            }

            type Photo @key(fields: "id") {
              id: String!
              owner: Party
            }

            interface Party {
              id: String!
              name: String
            }

            type Company implements Party @key(fields: "id") {
              id: String!
              name: String @shareable
            }
            """,
            """
            # name: c
            type Query {
              items: [Item!]!
              itemById(id: String!): Item @lookup @internal
            }

            type Item @key(fields: "id") {
              id: String!
              media: Media
            }

            interface Media {
              id: String!
              owner: Party
            }

            type Photo implements Media @key(fields: "id") {
              id: String!
              owner: Party @external
            }

            type Video implements Media {
              id: String!
              owner: Party
            }

            interface Party {
              id: String!
              name: String
            }

            type Person implements Party {
              id: String!
              name: String
            }

            type Company implements Party @key(fields: "id") {
              id: String!
              name: String @external
            }
            """,
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                id
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchMutationFieldOnce_When_RequirementPassesExternalInterfaceField()
    {
        // arrange
        var schema = ComposeSchema(
            ProviderSchema,
            CreateCatalogSchemaWithRootFields(withItemLookup: true),
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createItem {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchFieldPerType_When_RequirementBelowSubscriptionField()
    {
        // arrange
        var schema = ComposeSchema(
            ProviderSchema,
            CreateCatalogSchemaWithRootFields(withItemLookup: true),
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            subscription {
              itemCreated {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchQueryFieldOnce_When_CatalogHasNoItemLookup()
    {
        // arrange
        var schema = ComposeSchema(
            ProviderSchema,
            CreateCatalogSchemaWithRootFields(withItemLookup: false),
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              items {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchMutationFieldOnce_When_CatalogHasNoItemLookup()
    {
        // arrange
        var schema = ComposeSchema(
            ProviderSchema,
            CreateCatalogSchemaWithRootFields(withItemLookup: false),
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createItem {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_FetchSubscriptionFieldOnce_When_CatalogHasNoItemLookup()
    {
        // arrange
        var schema = ComposeSchema(
            ProviderSchema,
            CreateCatalogSchemaWithRootFields(withItemLookup: false),
            LabelSchema);

        // act
        var plan = PlanOperation(
            schema,
            """
            subscription {
              itemCreated {
                ownerLabel
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    private const string ProviderSchema =
        """
        # name: b
        type Query {
          photoById(id: String!): Photo @lookup
          ownerById(id: String!): Owner @lookup
        }

        type Photo @key(fields: "id") {
          id: String!
          owner: Owner
        }

        type Owner @key(fields: "id") {
          id: String!
          name: String @shareable
        }
        """;

    private const string ProviderSchemaWithItemPhoto =
        """
        # name: b
        type Query {
          itemById(id: String!): Item @lookup @internal
          photoById(id: String!): Photo @lookup
          ownerById(id: String!): Owner @lookup
        }

        type Item @key(fields: "id") {
          id: String!
          photo: Photo
        }

        type Photo @key(fields: "id") {
          id: String!
          owner: Owner
        }

        type Owner @key(fields: "id") {
          id: String!
          name: String @shareable
        }
        """;

    private const string CatalogSchema =
        """
        # name: c
        type Query {
          items: [Item!]!
          itemById(id: String!): Item @lookup @internal
        }

        type Item @key(fields: "id") {
          id: String!
          media: Media
        }

        interface Media {
          id: String!
          owner: Owner
        }

        type Photo implements Media @key(fields: "id") {
          id: String!
          owner: Owner @external
        }

        type Video implements Media {
          id: String!
          owner: Owner
        }

        type Owner @key(fields: "id") {
          id: String!
          name: String @shareable
        }
        """;

    private static string CreateCatalogSchemaWithRootFields(bool withItemLookup)
        => $$"""
        # name: c
        type Query {
          items: [Item!]!
          {{(withItemLookup ? "itemById(id: String!): Item @lookup @internal" : string.Empty)}}
        }

        type Mutation {
          createItem: Item!
        }

        type Subscription {
          itemCreated: Item!
        }

        type Item @key(fields: "id") {
          id: String!
          media: Media
        }

        interface Media {
          id: String!
          owner: Owner
        }

        type Photo implements Media @key(fields: "id") {
          id: String!
          owner: Owner @external
        }

        type Video implements Media {
          id: String!
          owner: Owner
        }

        type Owner @key(fields: "id") {
          id: String!
          name: String @shareable
        }
        """;

    private const string CatalogSchemaWithPhotoOwner =
        """
        # name: c
        type Query {
          items: [Item!]!
          itemById(id: String!): Item @lookup @internal
        }

        type Item @key(fields: "id") {
          id: String!
          media: Media
          photo: Photo @external
          photoOwner(name: String @require(field: "photo.owner.name")): String!
        }

        interface Media {
          id: String!
          owner: Owner
        }

        type Photo implements Media @key(fields: "id") {
          id: String!
          owner: Owner @external
        }

        type Video implements Media {
          id: String!
          owner: Owner
        }

        type Owner @key(fields: "id") {
          id: String!
          name: String @shareable
        }
        """;

    private const string LabelSchema =
        """
        # name: r
        type Query {
          itemById(id: String!): Item @lookup @internal
        }

        type Item @key(fields: "id") {
          id: String!
          ownerLabel(name: String @require(field: "media.owner.name")): String!
        }
        """;
}
