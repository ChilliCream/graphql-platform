using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;

namespace HotChocolate.Fusion.PostMergeValidationRules;

public sealed class PolicyTransitiveRequirementsRuleTests : RuleTestBase
{
    protected override object Rule { get; } = new PolicyTransitiveRequirementsRule();

    private const string Directives =
        """
        directive @authenticated on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR

        directive @requiresScopes(scopes: [[String!]!]!)
            on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR

        directive @policy(policies: [[String!]!]!)
            on FIELD_DEFINITION | OBJECT | INTERFACE | ENUM | SCALAR
        """;

    [Fact]
    public void Validate_Should_Succeed_When_NoMemberIsProtected()
    {
        // arrange & act & assert
        AssertValid(RequireSchemas(requiring: "", dependency: ""));
    }

    [Fact]
    public void Validate_Should_Succeed_When_DependencyIsNotProtected()
    {
        // arrange & act & assert
        AssertValid(RequireSchemas(requiring: "@authenticated", dependency: ""));
    }

    [Fact]
    public void Validate_Should_Succeed_When_RequiringFieldHasTheSameScopes()
    {
        // arrange & act & assert
        AssertValid(
            RequireSchemas(
                requiring: """@requiresScopes(scopes: [["read"]])""",
                dependency: """@requiresScopes(scopes: [["read"]])"""));
    }

    [Fact]
    public void Validate_Should_Succeed_When_RequiringFieldStrengthensTheScopes()
    {
        // arrange & act & assert
        AssertValid(
            RequireSchemas(
                requiring: """@requiresScopes(scopes: [["read", "pii"]])""",
                dependency: """@requiresScopes(scopes: [["read"]])"""));
    }

    [Fact]
    public void Validate_Should_Succeed_When_EveryAlternativeCoversSomeDependencyAlternative()
    {
        // arrange & act & assert
        AssertValid(
            RequireSchemas(
                requiring: """@requiresScopes(scopes: [["a", "x"], ["b", "y"]])""",
                dependency: """@requiresScopes(scopes: [["a"], ["b"]])"""));
    }

    [Fact]
    public void Validate_Should_Succeed_When_RequiringFieldHasTheSamePolicyAndAuthentication()
    {
        // arrange & act & assert
        AssertValid(
            RequireSchemas(
                requiring: """@authenticated @policy(policies: [["tenant"]])""",
                dependency: """@authenticated @policy(policies: [["tenant"]])"""));
    }

    [Fact]
    public void Validate_Should_Succeed_When_RequiringTypeCarriesTheDependencyRequirement()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") @requiresScopes(scopes: [["read"]]) {
                id: ID!
                delivery(weight: Int! @require(field: "weight")): Int
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                weight: Int @requiresScopes(scopes: [["read"]])
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_NestedSelectionsAreCovered()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                delivery(weight: Int! @require(field: "dimension.weight")): Int
                    @requiresScopes(scopes: [["read", "pii"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                dimension: Dimension @requiresScopes(scopes: [["read"]])
            }

            type Dimension {
                weight: Int @requiresScopes(scopes: [["pii"]])
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_EachFieldOfAChainCoversItsDependency()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                label(price: Int! @require(field: "price")): String
                    @requiresScopes(scopes: [["finance", "pii"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                price(cost: Int! @require(field: "cost")): Int
                    @requiresScopes(scopes: [["finance"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema C
            type Product @key(fields: "id") {
                id: ID!
                cost: Int @requiresScopes(scopes: [["finance"]])
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_LookupKeyIsCoveredByTheServedFields()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Query { products: [Product] }

            type Product @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { productById(id: ID!): Product @lookup }

            type Product @key(fields: "id") {
                id: ID!
                name: String @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_LookupKeyIsServedByTheLookupSchemaOnly()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Query { productById(id: ID!): Product @lookup }

            type Product @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
                name: String
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_IsDirectiveSelectsAProtectedKeyOnTheLookupField()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Query { products: [Product] }

            type Product @key(fields: "id") {
                id: ID! @authenticated
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { productById(key: ID! @is(field: "id")): Product @lookup }

            type Product @key(fields: "id") {
                id: ID!
                name: String @authenticated
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringFieldDeclaresNoRequirement()
    {
        // arrange & act & assert
        AssertInvalid(
            RequireSchemas(
                requiring: "",
                dependency: """@requiresScopes(scopes: [["read"]])"""),
            [
                """
                {
                  "message": "The field 'Product.delivery' depends on 'Product.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.weight'. Not covered: '@requiresScopes'.",
                  "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.weight'.",
                  "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
                  "severity": "Error",
                  "coordinate": "Product.delivery",
                  "schema": "A",
                  "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_RequiringFieldDeclaresDifferentScopes()
    {
        // arrange & act & assert
        AssertInvalid(
            RequireSchemas(
                requiring: """@requiresScopes(scopes: [["other"]])""",
                dependency: """@requiresScopes(scopes: [["read"]])"""),
            [
                """
                {
                  "message": "The field 'Product.delivery' depends on 'Product.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.weight'. Not covered: '@requiresScopes'.",
                  "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.weight'.",
                  "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
                  "severity": "Error",
                  "coordinate": "Product.delivery",
                  "schema": "A",
                  "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_OneAlternativeDoesNotCoverTheDependency()
    {
        // arrange & act & assert
        AssertInvalid(
            RequireSchemas(
                requiring: """@requiresScopes(scopes: [["a"], ["b"]])""",
                dependency: """@requiresScopes(scopes: [["a"]])"""),
            [
                """
                {
                  "message": "The field 'Product.delivery' depends on 'Product.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.weight'. Not covered: '@requiresScopes'.",
                  "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.weight'.",
                  "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
                  "severity": "Error",
                  "coordinate": "Product.delivery",
                  "schema": "A",
                  "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_DependencyIsAuthenticatedAndRequiringFieldIsNot()
    {
        // arrange & act & assert
        AssertInvalid(
            RequireSchemas(
                requiring: """@requiresScopes(scopes: [["read"]])""",
                dependency: """@authenticated @requiresScopes(scopes: [["read"]])"""),
            [
                """
                {
                  "message": "The field 'Product.delivery' depends on 'Product.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.weight'. Not covered: '@authenticated'.",
                  "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.weight'.",
                  "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
                  "severity": "Error",
                  "coordinate": "Product.delivery",
                  "schema": "A",
                  "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_PolicyIsNotCovered()
    {
        // arrange & act & assert
        AssertInvalid(
            RequireSchemas(
                requiring: """@authenticated @policy(policies: [["tenant"]])""",
                dependency: """@authenticated @policy(policies: [["tenant", "audit"]])"""),
            [
                """
                {
                  "message": "The field 'Product.delivery' depends on 'Product.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.weight'. Not covered: '@policy'.",
                  "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.weight'.",
                  "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
                  "severity": "Error",
                  "coordinate": "Product.delivery",
                  "schema": "A",
                  "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_ListEveryUncoveredDirective_When_NothingIsCovered()
    {
        // arrange & act & assert
        AssertInvalid(
            RequireSchemas(
                requiring: "",
                dependency:
                    """
                    @authenticated
                    @requiresScopes(scopes: [["read"]])
                    @policy(policies: [["tenant"]])
                    """),
            [
                """
                {
                  "message": "The field 'Product.delivery' depends on 'Product.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.weight'. Not covered: '@authenticated', '@requiresScopes', '@policy'.",
                  "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.weight'.",
                  "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
                  "severity": "Error",
                  "coordinate": "Product.delivery",
                  "schema": "A",
                  "extensions": {}
                }
                """
            ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_DependencyReturnTypeRequirementIsFlattenedOntoTheField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                delivery(weight: Int! @require(field: "dimension.weight")): Int
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                dimension: Dimension
            }

            type Dimension @authenticated {
                weight: Int
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.delivery' depends on 'Dimension.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Dimension.weight'. Not covered: '@authenticated'.",
              "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Dimension.weight'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.delivery",
              "schema": "A",
              "extensions": {}
            }
            """,
            """
            {
              "message": "The field 'Product.delivery' depends on 'Product.dimension' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Product.dimension'. Not covered: '@authenticated'.",
              "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Product.dimension'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.delivery",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_NestedSelectionReachesAProtectedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                delivery(weight: Int! @require(field: "dimension.weight")): Int
                    @requiresScopes(scopes: [["read"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                dimension: Dimension @requiresScopes(scopes: [["read"]])
            }

            type Dimension {
                weight: Int @requiresScopes(scopes: [["pii"]])
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.delivery' depends on 'Dimension.weight' through 'Product.delivery(weight:)' in schema 'A', but does not declare all policy requirements of 'Dimension.weight'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Dimension.weight'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.delivery",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ContextPathReachesAProtectedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type User @context(name: "userContext") {
                id: ID!
                locale: String @requiresScopes(scopes: [["pii"]])
            }

            type Product @key(fields: "id") {
                id: ID!
                label(locale: String @require(field: "$userContext.locale")): String
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.label' depends on 'User.locale' through 'Product.label(locale:)' in schema 'A', but does not declare all policy requirements of 'User.locale'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Product.label' in schema 'A' so that they cover every requirement of 'User.locale'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.label",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ContextPathWithTypeConditionReachesAProtectedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type User @context(name: "account") {
                id: ID!
                locale: String
            }

            type Organization @context(name: "account") {
                id: ID!
                defaultLocale: String @requiresScopes(scopes: [["pii"]])
            }

            type Product @key(fields: "id") {
                id: ID!
                label(
                    locale: String
                        @require(field: "$account<User>.locale | $account<Organization>.defaultLocale")
                ): String
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.label' depends on 'Organization.defaultLocale' through 'Product.label(locale:)' in schema 'A', but does not declare all policy requirements of 'Organization.defaultLocale'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Product.label' in schema 'A' so that they cover every requirement of 'Organization.defaultLocale'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.label",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_ContextPathReachesACoveredField()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type User @context(name: "userContext") {
                id: ID!
                locale: String @requiresScopes(scopes: [["pii"]])
            }

            type Product @key(fields: "id") {
                id: ID!
                label(locale: String @require(field: "$userContext.locale")): String
                    @requiresScopes(scopes: [["pii"]])
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ObjectConstructionReachesAProtectedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                delivery(
                    dimension: DimensionInput!
                        @require(field: "{ size: dimension.size, weight: dimension.weight }")
                ): Int
            }

            input DimensionInput {
                size: Int!
                weight: Int!
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                dimension: Dimension!
            }

            type Dimension {
                size: Int!
                weight: Int! @authenticated
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.delivery' depends on 'Dimension.weight' through 'Product.delivery(dimension:)' in schema 'A', but does not declare all policy requirements of 'Dimension.weight'. Not covered: '@authenticated'.",
              "resolution": "Declare the missing requirements on 'Product.delivery' in schema 'A' so that they cover every requirement of 'Dimension.weight'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.delivery",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ChoiceBranchesWithTypeConditionsReachAProtectedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                headline(
                    title: String!
                        @require(field: "media<Book>.isbn | media<Movie>.title")
                ): String
            }

            interface Media {
                title: String!
            }

            type Book implements Media {
                title: String!
                isbn: String!
            }

            type Movie implements Media {
                title: String!
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                media: Media
            }

            interface Media {
                title: String!
            }

            type Book implements Media {
                title: String!
                isbn: String!
            }

            type Movie implements Media {
                title: String! @authenticated
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.headline' depends on 'Movie.title' through 'Product.headline(title:)' in schema 'A', but does not declare all policy requirements of 'Movie.title'. Not covered: '@authenticated'.",
              "resolution": "Declare the missing requirements on 'Product.headline' in schema 'A' so that they cover every requirement of 'Movie.title'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.headline",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_ChainDoesNotCoverItsOwnDependency()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                label(price: Int! @require(field: "price")): String
                    @requiresScopes(scopes: [["finance"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                price(cost: Int! @require(field: "cost")): Int
                    @requiresScopes(scopes: [["finance"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema C
            type Product @key(fields: "id") {
                id: ID!
                cost: Int @requiresScopes(scopes: [["finance", "internal"]])
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.price' depends on 'Product.cost' through 'Product.price(cost:)' in schema 'B', but does not declare all policy requirements of 'Product.cost'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Product.price' in schema 'B' so that they cover every requirement of 'Product.cost'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.price",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_LookupKeyIsNotCoveredByAServedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Query { products: [Product] }

            type Product @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { productById(id: ID!): Product @lookup }

            type Product @key(fields: "id") {
                id: ID!
                name: String
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Product.name' depends on 'Product.id' through 'Query.productById' in schema 'B', but does not declare all policy requirements of 'Product.id'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Product.name' in schema 'B' so that they cover every requirement of 'Product.id'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Product.name",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_UnionLookupKeyIsNotCoveredByAServedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Query { dogs: [Dog] }

            type Dog @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { animalById(id: ID!): Animal @lookup }

            union Animal = Dog | Cat

            type Dog @key(fields: "id") {
                id: ID!
                name: String
            }

            type Cat @key(fields: "id") {
                id: ID!
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Dog.name' depends on 'Dog.id' through 'Query.animalById' in schema 'B', but does not declare all policy requirements of 'Dog.id'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Dog.name' in schema 'B' so that they cover every requirement of 'Dog.id'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Dog.name",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_UnionLookupKeyIsCoveredByTheServedFields()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Query { dogs: [Dog] }

            type Dog @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { animalById(id: ID!): Animal @lookup }

            union Animal = Dog | Cat

            type Dog @key(fields: "id") {
                id: ID!
                name: String @requiresScopes(scopes: [["admin"]])
            }

            type Cat @key(fields: "id") {
                id: ID!
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_InterfaceLookupKeyIsNotCoveredByAServedField()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Query { dogs: [Dog] }

            type Dog @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { animalById(id: ID!): Animal @lookup }

            interface Animal {
                id: ID!
            }

            type Dog implements Animal @key(fields: "id") {
                id: ID!
                name: String
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Dog.name' depends on 'Dog.id' through 'Query.animalById' in schema 'B', but does not declare all policy requirements of 'Dog.id'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Dog.name' in schema 'B' so that they cover every requirement of 'Dog.id'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Dog.name",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Succeed_When_InterfaceLookupKeyIsCoveredByTheServedFields()
    {
        // arrange & act & assert
        AssertValid(
        [
            $$"""
            # Schema A
            type Query { dogs: [Dog] }

            type Dog @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { animalById(id: ID!): Animal @lookup }

            interface Animal {
                id: ID!
            }

            type Dog implements Animal @key(fields: "id") {
                id: ID!
                name: String @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_UnionLookupKeyChoiceStartsWithABranchForAnotherMember()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Query { dogs: [Dog] cats: [Cat] }

            type Dog @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            type Cat @key(fields: "id") {
                id: ID!
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query { animalById(key: ID! @is(field: "<Cat>.id | <Dog>.id")): Animal @lookup }

            union Animal = Dog | Cat

            type Dog @key(fields: "id") {
                id: ID!
                name: String
            }

            type Cat @key(fields: "id") {
                id: ID!
                age: Int
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Dog.name' depends on 'Dog.id' through 'Query.animalById' in schema 'B', but does not declare all policy requirements of 'Dog.id'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Dog.name' in schema 'B' so that they cover every requirement of 'Dog.id'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Dog.name",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Validate_Should_Fail_When_NestedUnionLookupKeyChoiceProtectsALaterMember()
    {
        // arrange & act & assert
        AssertInvalid(
        [
            $$"""
            # Schema A
            type Query { dogs: [Dog] cats: [Cat] }

            type Dog @key(fields: "id") {
                id: ID!
            }

            type Cat @key(fields: "id") {
                id: ID! @requiresScopes(scopes: [["admin"]])
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Query {
                animalByKey(key: AnimalKey! @is(field: "{ id: <Dog>.id | <Cat>.id }")): Animal @lookup
            }

            input AnimalKey { id: ID! }

            union Animal = Dog | Cat

            type Dog @key(fields: "id") {
                id: ID!
                name: String
            }

            type Cat @key(fields: "id") {
                id: ID!
                age: Int
            }

            {{Directives}}
            """
        ],
        [
            """
            {
              "message": "The field 'Cat.age' depends on 'Cat.id' through 'Query.animalByKey' in schema 'B', but does not declare all policy requirements of 'Cat.id'. Not covered: '@requiresScopes'.",
              "resolution": "Declare the missing requirements on 'Cat.age' in schema 'B' so that they cover every requirement of 'Cat.id'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Cat.age",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Fail_When_NodeLookupInheritsAProtectedImplementorIdOntoASiblingImplementor()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(
        [
            new SourceSchemaText(
                "A",
                $$"""
                type Query { node(id: ID!): Node @lookup }

                interface Node {
                    id: ID!
                }

                type Article implements Node @key(fields: "id") @authenticated {
                    id: ID!
                }

                type Video implements Node @key(fields: "id") {
                    id: ID!
                }

                {{Directives}}
                """),
            new SourceSchemaText(
                "B",
                $$"""
                type Query {
                    articleById(id: ID!): Article @lookup
                    videoById(id: ID!): Video @lookup
                }

                type Article @key(fields: "id") {
                    id: ID!
                    title: String
                }

                type Video @key(fields: "id") {
                    id: ID!
                    duration: Int
                }

                {{Directives}}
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
              "message": "The member 'Article' is marked with @authenticated in the source schemas 'A' but not in the source schemas 'B'. The composed member requires authentication.",
              "resolution": "Add @authenticated to 'Article' in the source schemas 'B' to make the requirement explicit.",
              "code": "AUTHENTICATED_MISMATCH",
              "severity": "Warning",
              "coordinate": "Article",
              "schema": "A",
              "extensions": {}
            }
            """,
            """
            {
              "message": "The member 'Node.id' requires a policy through interface inheritance, but no source schema annotated it. The requirement comes from 'Article.id -> Node.id' in the source schemas 'A'.",
              "resolution": "Annotate 'Node.id' with the inherited requirement to make the intent explicit, or review the requirement in the source schemas 'A'.",
              "code": "POLICY_INHERITED",
              "severity": "Warning",
              "coordinate": "Node.id",
              "extensions": {}
            }
            """,
            """
            {
              "message": "The member 'Video.id' requires a policy through interface inheritance, but no source schema annotated it. The requirement comes from 'Article.id -> Node.id -> Video.id' in the source schemas 'A'.",
              "resolution": "Annotate 'Video.id' with the inherited requirement to make the intent explicit, or review the requirement in the source schemas 'A'.",
              "code": "POLICY_INHERITED",
              "severity": "Warning",
              "coordinate": "Video.id",
              "extensions": {}
            }
            """,
            """
            {
              "message": "The field 'Video.duration' depends on 'Video.id' through 'Query.videoById' in schema 'B', but does not declare all policy requirements of 'Video.id'. Not covered: '@authenticated'.",
              "resolution": "Declare the missing requirements on 'Video.duration' in schema 'B' so that they cover every requirement of 'Video.id'.",
              "code": "POLICY_TRANSITIVE_REQUIREMENTS_MISSING",
              "severity": "Error",
              "coordinate": "Video.duration",
              "schema": "B",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Succeed_When_LookupSchemaServesAFieldOfAnAuthenticatedEntity()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(ProductSchemas("@authenticated"), new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        log.Select(e => e.ToString()).MatchInlineSnapshots(
        [
            """
            {
              "message": "The member 'Product' is marked with @authenticated in the source schemas 'A' but not in the source schemas 'B'. The composed member requires authentication.",
              "resolution": "Add @authenticated to 'Product' in the source schemas 'B' to make the requirement explicit.",
              "code": "AUTHENTICATED_MISMATCH",
              "severity": "Warning",
              "coordinate": "Product",
              "schema": "A",
              "extensions": {}
            }
            """
        ]);
    }

    [Fact]
    public void Compose_Should_Succeed_When_LookupSchemaServesAFieldOfAnUnprotectedEntity()
    {
        // arrange
        var log = new CompositionLog();
        var composer = new SchemaComposer(ProductSchemas(""), new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
    }

    private static SourceSchemaText[] ProductSchemas([StringSyntax("graphql")] string policy)
    {
        return
        [
            new SourceSchemaText(
                "A",
                $$"""
                type Query { products: [Product] }

                type Product @key(fields: "id") {{policy}} {
                    id: ID!
                }

                {{Directives}}
                """),
            new SourceSchemaText(
                "B",
                $$"""
                type Query { productById(id: ID!): Product @lookup }

                type Product @key(fields: "id") {
                    id: ID!
                    reviews: [String]
                }

                {{Directives}}
                """)
        ];
    }

    private static string[] RequireSchemas(
        [StringSyntax("graphql")] string requiring,
        [StringSyntax("graphql")] string dependency)
    {
        return
        [
            $$"""
            # Schema A
            type Product @key(fields: "id") {
                id: ID!
                delivery(weight: Int! @require(field: "weight")): Int {{requiring}}
            }

            {{Directives}}
            """,
            $$"""
            # Schema B
            type Product @key(fields: "id") {
                id: ID!
                weight: Int {{dependency}}
            }

            {{Directives}}
            """
        ];
    }
}
