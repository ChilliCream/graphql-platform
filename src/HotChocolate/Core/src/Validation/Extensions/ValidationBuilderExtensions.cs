using System.Collections.Immutable;
using HotChocolate;
using HotChocolate.Validation;
using HotChocolate.Validation.Options;
using HotChocolate.Validation.Rules;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for configuring an <see cref="DocumentValidatorBuilder"/>
/// </summary>
public static class HotChocolateValidationBuilderExtensions
{
    /// <summary>
    /// <para>
    /// Every argument provided to a field or directive must be defined
    /// in the set of possible arguments of that field or directive.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Argument-Names
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Fields and directives treat arguments as a mapping of argument name
    /// to value.
    /// </para>
    /// <para>
    /// More than one argument with the same name in an argument set
    /// is ambiguous and invalid.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Argument-Uniqueness
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Arguments can be required. An argument is required if the argument
    /// type is non‐null and does not have a default value. Otherwise,
    /// the argument is optional.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Required-Arguments
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddArgumentRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor<ArgumentVisitor>();
    }

    /// <summary>
    /// <para>
    /// GraphQL servers define what directives they support.
    /// For each usage of a directive, the directive must be available
    /// on that server.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Directives-Are-Defined
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// GraphQL servers define what directives they support and where they
    /// support them.
    /// </para>
    /// <para>
    /// For each usage of a directive, the directive must be used in a
    /// location that the server has declared support for.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Directives-Are-in-Valid-Locations
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Directives are used to describe some metadata or behavioral change on
    /// the definition they apply to.
    /// </para>
    /// <para>
    /// When more than one directive of the
    /// same name is used, the expected metadata or behavior becomes ambiguous,
    /// therefore only one of each directive is allowed per location.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Directives-Are-Unique-per-Location
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddDirectiveRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor<DirectiveVisitor>();
    }

    /// <summary>
    /// <para>
    /// GraphQL execution will only consider the executable definitions
    /// Operation and Fragment.
    /// </para>
    /// <para>
    /// Type system definitions and extensions are not executable,
    /// and are not considered during execution.
    /// </para>
    /// <para>
    /// To avoid ambiguity, a document containing TypeSystemDefinition
    /// is invalid for execution.
    /// </para>
    /// <para>
    /// GraphQL documents not intended to be directly executed may
    /// include TypeSystemDefinition.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Executable-Definitions
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddDocumentRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddRule<DocumentRule>();
    }

    /// <summary>
    /// <para>
    /// The target field of a field selection must be defined on the scoped
    /// type of the selection set. There are no limitations on alias names.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Field-Selections
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Field selections on scalars or enums are never allowed,
    /// because they are the leaf nodes of any GraphQL query.
    /// </para>
    /// <para>
    /// Conversely, the leaf field selections of GraphQL queries
    /// must be of type scalar or enum. Leaf selections on objects,
    /// interfaces, and unions without subfields are disallowed.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Leaf-Field-Selections
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddFieldRules(
        this DocumentValidatorBuilder builder)
    {
        return builder
            .AddRule<FieldSelectionsRule>()
#pragma warning disable CS0618 // The obsolete option stays supported.
            .AddRule((_, o) => new LeafFieldSelectionsRule(o.EnableEmptySelectionSets))
#pragma warning restore CS0618
            .AddRule((_, o) => new OverlappingFieldsCanBeMergedRule(
                o.MaxAllowedFieldMergeComparisons,
                o.EnableCovariantFieldMerging));
    }

    /// <summary>
    /// <para>
    /// Fragment definitions are referenced in fragment spreads by name.
    /// To avoid ambiguity, each fragment’s name must be unique within a
    /// document.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragment-Name-Uniqueness
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Defined fragments must be used within a document.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragments-Must-Be-Used
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Fragments can only be declared on unions, interfaces, and objects.
    /// They are invalid on scalars.
    /// They can only be applied on non‐leaf fields.
    /// This rule applies to both inline and named fragments.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragments-on-Object-Interface-or-Union-Types
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Fragments are declared on a type and will only apply when the
    /// runtime object type matches the type condition.
    /// </para>
    /// <para>
    /// They also are spread within the context of a parent type.
    /// </para>
    /// <para>
    /// A fragment spread is only valid if its type condition could ever
    /// apply within the parent type.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragment-Spread-Is-Possible
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Named fragment spreads must refer to fragments defined within the
    /// document.
    /// </para>
    /// <para>
    /// It is a validation error if the target of a spread is not defined.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragment-Spread-Target-Defined
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// The graph of fragment spreads must not form any cycles including
    /// spreading itself. Otherwise, an operation could infinitely spread or
    /// infinitely execute on cycles in the underlying data.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragment-Spreads-Must-Not-Form-Cycles
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Fragments must be specified on types that exist in the schema.
    /// This applies for both named and inline fragments.
    /// If they are not defined in the schema, the query does not validate.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Fragment-Spread-Type-Existence
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddFragmentRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor<FragmentVisitor>();
    }

    /// <summary>
    /// <para>
    /// Every input field provided in an input object value must be defined in
    /// the set of possible fields of that input object’s expected type.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Input-Object-Field-Names
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Input objects must not contain more than one field of the same name,
    /// otherwise an ambiguity would exist which includes an ignored portion
    /// of syntax.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Input-Object-Field-Uniqueness
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Input object fields may be required. Much like a field may have
    /// required arguments, an input object may have required fields.
    /// </para>
    /// <para>
    /// An input field is required if it has a non‐null type and does not have
    /// a default value. Otherwise, the input object field is optional.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Input-Object-Required-Fields
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Literal values must be compatible with the type expected in the position
    /// they are found as per the coercion rules defined in the Type System
    /// chapter.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Values-of-Correct-Type
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddValueRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor<ValueVisitor>();
    }

    /// <summary>
    /// <para>
    /// If any operation defines more than one variable with the same name,
    /// it is ambiguous and invalid. It is invalid even if the type of the
    /// duplicate variable is the same.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Validation.Variables
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Variables can only be input types. Objects,
    /// unions, and interfaces cannot be used as inputs.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Variables-Are-Input-Types
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// All variables defined by an operation must be used in that operation
    /// or a fragment transitively included by that operation.
    /// </para>
    /// <para>
    /// Unused variables cause a validation error.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-All-Variables-Used
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Variables are scoped on a per‐operation basis. That means that
    /// any variable used within the context of an operation must be defined
    /// at the top level of that operation
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-All-Variable-Uses-Defined
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Variable usages must be compatible with the arguments
    /// they are passed to.
    /// </para>
    /// <para>
    /// Validation failures occur when variables are used in the context
    /// of types that are complete mismatches, or if a nullable type in a
    ///  variable is passed to a non‐null argument type.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-All-Variable-Usages-Are-Allowed
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddVariableRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor<VariableVisitor>();
    }

    /// <summary>
    /// <para>
    /// GraphQL allows a short‐hand form for defining query operations
    /// when only that one operation exists in the document.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Lone-Anonymous-Operation
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Each named operation definition must be unique within a document
    /// when referred to by its name.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Operation-Name-Uniqueness
    /// </para>
    /// <para>
    /// AND
    /// </para>
    /// <para>
    /// Subscription operations must have exactly one root field.
    /// </para>
    /// <para>
    /// https://spec.graphql.org/September2025/#sec-Single-Root-Field
    /// </para>
    /// </summary>
    public static DocumentValidatorBuilder AddOperationRules(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor<OperationVisitor>();
    }

    /// <summary>
    /// Adds a validation rule that restricts the depth of a GraphQL request.
    /// </summary>
    /// <param name="builder">
    /// The validation builder.
    /// </param>
    /// <param name="maxAllowedExecutionDepth">
    /// The max allowed GraphQL request depth.
    /// </param>
    /// <param name="skipIntrospectionFields">
    /// Specifies if depth analysis is skipped for introspection queries.
    /// </param>
    /// <param name="allowRequestOverrides">
    /// Defines if request depth overrides are allowed on a per-request basis.
    /// </param>
    /// <param name="isEnabled">
    /// A delegate that defines if the rule is enabled.
    /// </param>
    /// <returns>
    /// Returns the <see cref="DocumentValidatorBuilder"/> for configuration chaining.
    /// </returns>
    public static DocumentValidatorBuilder AddMaxExecutionDepthRule(
        this DocumentValidatorBuilder builder,
        int maxAllowedExecutionDepth,
        bool skipIntrospectionFields = false,
        bool allowRequestOverrides = false,
        Func<IServiceProvider, ValidationOptions, bool>? isEnabled = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .AddVisitor(
                factory: static (_, o) => new MaxExecutionDepthVisitor(o),
                isEnabled: isEnabled,
                priority: 2,
                isCacheable: !allowRequestOverrides)
            .ModifyOptions(o =>
            {
                o.MaxAllowedExecutionDepth = maxAllowedExecutionDepth;
                o.SkipIntrospectionFields = skipIntrospectionFields;
            });
    }

    /// <summary>
    /// Adds a validation rule that only allows requests to use <c>__schema</c> or <c>__type</c>
    /// if the request carries an introspection allowed flag.
    /// </summary>
    public static DocumentValidatorBuilder AddIntrospectionAllowedRule(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor(
            static (_, _) => new IntrospectionVisitor(),
            isEnabled: (_, o) => o.DisableIntrospection,
            priority: 0,
            isCacheable: false);
    }

    /// <summary>
    /// Adds a validation rule that restricts the depth of a GraphQL introspection request.
    /// </summary>
    public static DocumentValidatorBuilder AddIntrospectionDepthRule(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddVisitor(
            factory: static (_, o) => new IntrospectionDepthVisitor(o),
            isEnabled: (_, o) => !o.DisableDepthRule,
            priority: 1);
    }

    /// <summary>
    /// Adds a validation rule that restricts how deep the selection sets of a GraphQL operation
    /// can be nested and how many selections it can have when its fragment spreads are followed.
    /// </summary>
    public static DocumentValidatorBuilder AddOperationSizeRule(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddRule(
            (_, o) => new OperationSizeRule(o.MaxAllowedSelectionSetDepth, o.MaxAllowedSelections));
    }

    /// <summary>
    /// Adds a validation rule that restricts how deep the selection sets of a GraphQL operation
    /// can be nested when its fragment spreads are followed.
    /// </summary>
    [Obsolete("Use " + nameof(AddOperationSizeRule) + " instead, which also limits the number of selections.")]
    public static DocumentValidatorBuilder AddSelectionSetDepthRule(
        this DocumentValidatorBuilder builder)
    {
        return builder.AddOperationSizeRule();
    }

    /// <summary>
    /// Adds a validation rule that restricts the depth of coordinate cycles in GraphQL operations.
    /// </summary>
    public static DocumentValidatorBuilder AddMaxAllowedFieldCycleDepthRule(
        this DocumentValidatorBuilder builder,
        ushort? defaultCycleLimit = 3,
        (SchemaCoordinate Coordinate, ushort MaxAllowed)[]? coordinateCycleLimits = null,
        Func<IServiceProvider, ValidationOptions, bool>? isEnabled = null)
        => builder.AddVisitor(
            (_, _) => new MaxAllowedFieldCycleDepthVisitor(
                coordinateCycleLimits?.ToImmutableArray() ?? [],
                defaultCycleLimit),
            isEnabled: isEnabled,
            priority: 3);

    /// <summary>
    /// Removes a validation rule that restricts the depth of coordinate cycles in GraphQL operations.
    /// </summary>
    public static DocumentValidatorBuilder RemoveMaxAllowedFieldCycleDepthRule(
        this DocumentValidatorBuilder builder)
        => builder.RemoveVisitor<MaxAllowedFieldCycleDepthVisitor>();

    /// <summary>
    /// Adds the default validation rules.
    /// </summary>
    /// <param name="builder">
    /// The builder.
    /// </param>
    /// <returns>
    /// Returns the <see cref="DocumentValidatorBuilder"/> for configuration chaining.
    /// </returns>
    public static DocumentValidatorBuilder AddDefaultRules(
        this DocumentValidatorBuilder builder)
    {
        return builder
            .AddOperationSizeRule()
            .AddIntrospectionAllowedRule()
            .AddIntrospectionDepthRule()
            .AddDocumentRules()
            .AddOperationRules()
            .AddFieldRules()
            .AddArgumentRules()
            .AddFragmentRules()
            .AddValueRules()
            .AddDirectiveRules()
            .AddVariableRules();
    }
}
