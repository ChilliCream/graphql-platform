namespace HotChocolate.Validation.Options;

/// <summary>
/// The validation options.
/// </summary>
public sealed class ValidationOptions
    : IMaxExecutionDepthOptionsAccessor
    , IErrorOptionsAccessor
    , IIntrospectionOptionsAccessor
{
    private int? _maxAllowedExecutionDepth;
    private int _maxErrors = 5;
    private ushort _maxAllowedOfTypeDepth = 16;
    private ushort _maxAllowedListRecursiveDepth = 1;
    private int _maxAllowedSelectionSetDepth = 200;
    private int _maxAllowedSelections = 100_000;
    private int _maxAllowedRepeatedFragmentNodes = 100_000;

    /// <summary>
    /// Gets the maximum allowed depth of a query. The default value is
    /// <see langword="null"/>. The minimum allowed value is <c>1</c>.
    /// </summary>
    public int? MaxAllowedExecutionDepth
    {
        get => _maxAllowedExecutionDepth;
        set
        {
            _maxAllowedExecutionDepth = value < 1 ? 1 : value;
        }
    }

    /// <summary>
    /// Specifies that the max execution depth analysis
    /// shall skip introspection fields.
    /// </summary>
    public bool SkipIntrospectionFields { get; set; }

    /// <summary>
    /// Specifies how many errors are allowed before the validation is aborted.
    /// </summary>
    public int MaxAllowedErrors
    {
        get => _maxErrors;
        set
        {
            // if the value is lover than 1 we will set it to the default.
            if (value < 1)
            {
                value = 5;
            }

            _maxErrors = value;
        }
    }

    public bool DisableIntrospection { get; set; }

    public bool DisableDepthRule { get; set; }

    public ushort MaxAllowedOfTypeDepth
    {
        get => _maxAllowedOfTypeDepth;
        set => _maxAllowedOfTypeDepth = value > 0 ? value : (ushort)1;
    }

    public ushort MaxAllowedListRecursiveDepth
    {
        get => _maxAllowedListRecursiveDepth;
        set => _maxAllowedListRecursiveDepth = value > 0 ? value : (ushort)16;
    }

    /// <summary>
    /// <para>
    /// The maximum depth to which the selection sets of an operation can be nested
    /// when its fragment spreads are followed.
    /// </para>
    /// <para>Default: <c>200</c></para>
    /// </summary>
    public int MaxAllowedSelectionSetDepth
    {
        get => _maxAllowedSelectionSetDepth;
        set => _maxAllowedSelectionSetDepth = value < 1 ? 200 : value;
    }

    /// <summary>
    /// <para>
    /// The maximum number of selections an operation can have once its fragment
    /// spreads are followed. Fields, inline fragments and fragment spreads each
    /// count as one selection, and the selections of a fragment count every time
    /// the fragment is spread.
    /// </para>
    /// <para>Default: <c>100000</c></para>
    /// </summary>
    public int MaxAllowedSelections
    {
        get => _maxAllowedSelections;
        set => _maxAllowedSelections = value < 1 ? 100_000 : value;
    }

    /// <summary>
    /// <para>
    /// The maximum number of fragment syntax nodes a validation rule may walk again for further
    /// operations of a document. A document that exceeds it is rejected.
    /// </para>
    /// <para>Default: <c>100,000</c></para>
    /// </summary>
    public int MaxAllowedRepeatedFragmentNodes
    {
        get => _maxAllowedRepeatedFragmentNodes;
        set => _maxAllowedRepeatedFragmentNodes = value < 1 ? 100_000 : value;
    }
}
