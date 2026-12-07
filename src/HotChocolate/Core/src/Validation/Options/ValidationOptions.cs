namespace HotChocolate.Validation.Options;

/// <summary>
/// The validation options.
/// </summary>
public sealed class ValidationOptions
    : IMaxExecutionDepthOptionsAccessor
    , IErrorOptionsAccessor
    , IIntrospectionOptionsAccessor
{
    /// <summary>
    /// Specifies whether fields whose return types differ only in nullability can be merged.
    /// Defaults to <c>false</c>.
    /// </summary>
    public bool EnableCovariantFieldMerging { get; set; }

    /// <summary>
    /// Specifies whether empty selection sets (<c>{ }</c>) are valid on composite fields, on
    /// fragments, and in query and mutation operations, as the GraphQL September 2026
    /// specification allows. Defaults to <c>true</c>.
    /// </summary>
    [Obsolete(
        "Empty selection sets are valid as of the GraphQL September 2026 specification "
        + "and are enabled by default. This option will be removed in version 17.")]
    public bool EnableEmptySelectionSets { get; set; } = true;

    /// <summary>
    /// Gets the maximum allowed depth of a query. The default value is
    /// <see langword="null"/>. The minimum allowed value is <c>1</c>.
    /// </summary>
    public int? MaxAllowedExecutionDepth
    {
        get;
        set
        {
            field = value < 1 ? 1 : value;
        }
    }

    /// <summary>
    /// Specifies that the max execution depth analysis
    /// shall skip introspection fields.
    /// </summary>
    public bool SkipIntrospectionFields { get; set; }

    /// <summary>
    /// Specifies how many errors are allowed before the validation is aborted.
    /// Defaults to <c>5</c>.
    /// </summary>
    public int MaxAllowedErrors
    {
        get;
        set
        {
            // if the value is lower than 1 we will set it to the default.
            if (value < 1)
            {
                value = 5;
            }

            field = value;
        }
    } = 5;

    /// <summary>
    /// Specifies the maximum number of locations added to a validation error.
    /// Defaults to <c>5</c>.
    /// </summary>
    public int MaxLocationsPerError
    {
        get;
        set
        {
            // if the value is lower than 1 we will set it to the default.
            if (value < 1)
            {
                value = 5;
            }

            field = value;
        }
    } = 5;

    public bool DisableIntrospection { get; set; }

    public bool DisableDepthRule { get; set; }

    public ushort MaxAllowedOfTypeDepth
    {
        get;
        set => field = value > 0 ? value : (ushort)1;
    } = 16;

    public ushort MaxAllowedListRecursiveDepth
    {
        get;
        set => field = value > 0 ? value : (ushort)16;
    } = 1;

    /// <summary>
    /// <para>
    /// The maximum depth to which the selection sets of an operation can be nested
    /// when its fragment spreads are followed.
    /// </para>
    /// <para>Default: <c>200</c></para>
    /// </summary>
    public int MaxAllowedSelectionSetDepth
    {
        get;
        set
        {
            if (value < 1)
            {
                value = 200;
            }

            field = value;
        }
    } = 200;

    /// <summary>
    /// <para>
    /// The maximum number of selections an operation can have once its fragment
    /// spreads are followed. Fields, inline fragments and fragment spreads each
    /// count as one selection, and the selections of a fragment count every time
    /// the fragment is spread.
    /// </para>
    /// <para>Default: <c>100,000</c></para>
    /// </summary>
    public int MaxAllowedSelections
    {
        get;
        set
        {
            if (value < 1)
            {
                value = 100_000;
            }

            field = value;
        }
    } = 100_000;

    /// <summary>
    /// <para>
    /// The maximum number of field-merge comparisons allowed during
    /// overlapping-fields-can-be-merged validation. This prevents
    /// adversarial queries with deeply nested inline fragments from
    /// consuming unbounded CPU.
    /// </para>
    /// <para>Default: <c>100,000</c></para>
    /// </summary>
    public int MaxAllowedFieldMergeComparisons
    {
        get;
        set
        {
            if (value < 1)
            {
                value = 100_000;
            }

            field = value;
        }
    } = 100_000;

    /// <summary>
    /// <para>
    /// The maximum number of fragment visits allowed during validation.
    /// Each time a fragment spread is entered counts as one visit.
    /// This prevents adversarial queries with deeply nested or repeated
    /// fragment spreads from consuming unbounded CPU.
    /// An operation that exceeds the limit is rejected.
    /// </para>
    /// <para>Default: <c>1,000</c></para>
    /// </summary>
    public int MaxAllowedFragmentVisits
    {
        get;
        set
        {
            if (value < 1)
            {
                value = 1_000;
            }

            field = value;
        }
    } = 1_000;

    /// <summary>
    /// <para>
    /// The maximum number of fragment syntax nodes a validation rule may walk again for further
    /// operations of a document. A document that exceeds it is rejected.
    /// </para>
    /// <para>Default: <c>100,000</c></para>
    /// </summary>
    public int MaxAllowedRepeatedFragmentNodes
    {
        get;
        set
        {
            if (value < 1)
            {
                value = 100_000;
            }

            field = value;
        }
    } = 100_000;
}
