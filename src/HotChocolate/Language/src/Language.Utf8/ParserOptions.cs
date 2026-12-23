namespace HotChocolate.Language;

/// <summary>
/// The GraphQL parser options.
/// </summary>
public sealed class ParserOptions
{
    /// <summary>
    /// Initializes a new instance of <see cref="ParserOptions"/>.
    /// </summary>
    /// <param name="noLocations">
    /// Defines that the parse shall not preserve syntax node locations.
    /// </param>
    /// <param name="allowFragmentVariables">
    /// Defines that the parser shall parse fragment variables.
    /// </param>
    /// <param name="maxAllowedNodes">
    /// Parser CPU and memory usage is linear to the number of nodes in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    ///
    /// To prevent this you can set a maximum number of nodes allowed within a document.
    /// </param>
    /// <param name="maxAllowedTokens">
    /// Parser CPU and memory usage is linear to the number of tokens in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    ///
    /// To prevent this you can set a maximum number of tokens allowed within a document.
    /// </param>
    /// <param name="maxAllowedFields">
    /// The maximum number of fields allowed within a query document.
    /// </param>
    /// <param name="maxAllowedDirectives">
    /// The maximum number of directives allowed per location (e.g. per field, per operation).
    /// </param>
    /// <param name="maxAllowedRecursionDepth">
    /// The maximum allowed recursion depth when parsing a document.
    /// This prevents stack overflow from deeply nested queries.
    /// </param>
    public ParserOptions(
        bool noLocations = false,
        bool allowFragmentVariables = false,
        int maxAllowedNodes = int.MaxValue,
        int maxAllowedTokens = int.MaxValue,
        int maxAllowedFields = 2048,
        int maxAllowedDirectives = 4,
        int maxAllowedRecursionDepth = 200)
        : this(
            new ParserOptionsExperimental(allowFragmentVariables),
            noLocations,
            maxAllowedNodes,
            maxAllowedTokens,
            maxAllowedFields,
            maxAllowedDirectives,
            maxAllowedRecursionDepth)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ParserOptions"/>.
    /// </summary>
    /// <param name="experimental">
    /// The experimental parser options.
    /// </param>
    /// <param name="noLocations">
    /// Defines that the parse shall not preserve syntax node locations.
    /// </param>
    /// <param name="maxAllowedNodes">
    /// Parser CPU and memory usage is linear to the number of nodes in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    ///
    /// To prevent this you can set a maximum number of nodes allowed within a document.
    /// </param>
    /// <param name="maxAllowedTokens">
    /// Parser CPU and memory usage is linear to the number of tokens in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    ///
    /// To prevent this you can set a maximum number of tokens allowed within a document.
    /// </param>
    /// <param name="maxAllowedFields">
    /// The maximum number of fields allowed within a query document.
    /// </param>
    /// <param name="maxAllowedDirectives">
    /// The maximum number of directives allowed per location (e.g. per field, per operation).
    /// </param>
    /// <param name="maxAllowedRecursionDepth">
    /// The maximum allowed recursion depth when parsing a document.
    /// This prevents stack overflow from deeply nested queries.
    /// </param>
    public ParserOptions(
        ParserOptionsExperimental experimental,
        bool noLocations = false,
        int maxAllowedNodes = int.MaxValue,
        int maxAllowedTokens = int.MaxValue,
        int maxAllowedFields = 2048,
        int maxAllowedDirectives = 4,
        int maxAllowedRecursionDepth = 200)
        : this(
            experimental,
            noLocations,
            maxAllowedNodes,
            maxAllowedNodesPerBatch: int.MaxValue,
            maxAllowedTokens,
            maxAllowedFields,
            maxAllowedDirectives,
            maxAllowedRecursionDepth)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="ParserOptions"/>.
    /// </summary>
    /// <param name="experimental">
    /// The experimental parser options.
    /// </param>
    /// <param name="noLocations">
    /// Defines that the parse shall not preserve syntax node locations.
    /// </param>
    /// <param name="maxAllowedNodes">
    /// The maximum number of nodes allowed within a document.
    /// </param>
    /// <param name="maxAllowedNodesPerBatch">
    /// The maximum number of nodes that the documents of a request batch can have together.
    /// </param>
    /// <param name="maxAllowedTokens">
    /// The maximum number of tokens allowed within a document.
    /// </param>
    /// <param name="maxAllowedFields">
    /// The maximum number of fields allowed within a query document.
    /// </param>
    /// <param name="maxAllowedDirectives">
    /// The maximum number of directives allowed per location (e.g. per field, per operation).
    /// </param>
    /// <param name="maxAllowedRecursionDepth">
    /// The maximum allowed recursion depth when parsing a document.
    /// This prevents stack overflow from deeply nested queries.
    /// </param>
    public ParserOptions(
        ParserOptionsExperimental experimental,
        bool noLocations,
        int maxAllowedNodes,
        int maxAllowedNodesPerBatch,
        int maxAllowedTokens,
        int maxAllowedFields,
        int maxAllowedDirectives,
        int maxAllowedRecursionDepth)
    {
        Experimental = experimental ?? throw new ArgumentNullException(nameof(experimental));
        NoLocations = noLocations;
        MaxAllowedNodes = maxAllowedNodes;
        MaxAllowedNodesPerBatch = maxAllowedNodesPerBatch;
        MaxAllowedTokens = maxAllowedTokens;
        MaxAllowedFields = maxAllowedFields;
        MaxAllowedDirectives = maxAllowedDirectives;
        MaxAllowedRecursionDepth = maxAllowedRecursionDepth;
    }

    /// <summary>
    /// By default, the parser creates <see cref="ISyntaxNode" />s
    /// that know the location in the source that they correspond to.
    /// This configuration flag disables that behavior
    /// for performance or testing.
    /// </summary>
    public bool NoLocations { get; }

    /// <summary>
    /// <para>
    /// Parser CPU and memory usage is linear to the number of tokens in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    /// </para>
    /// <para>
    /// To prevent this you can set a maximum number of tokens allowed within a document.
    /// </para>
    /// </summary>
    public int MaxAllowedTokens { get; }

    /// <summary>
    /// <para>
    /// Parser CPU and memory usage is linear to the number of nodes in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    /// </para>
    /// <para>
    /// To prevent this you can set a maximum number of nodes allowed within a document.
    /// </para>
    /// </summary>
    public int MaxAllowedNodes { get; }

    /// <summary>
    /// Gets the maximum number of nodes that the documents of a request batch can have together.
    /// Documents that are already in the document cache do not count.
    /// </summary>
    public int MaxAllowedNodesPerBatch { get; }

    /// <summary>
    /// <para>
    /// Parser CPU and memory usage is linear to the number of nodes in a document
    /// however in extreme cases it becomes quadratic due to memory exhaustion.
    /// Parsing happens before validation so even invalid queries can burn lots of
    /// CPU time and memory.
    /// </para>
    /// <para>
    /// To prevent this you can set a maximum number of fields allowed within a document
    /// as fields is an easier way to estimate query size for GraphQL requests.
    /// </para>
    /// </summary>
    public int MaxAllowedFields { get; }

    /// <summary>
    /// The maximum number of directives allowed per location (e.g. per field,
    /// per operation, per fragment definition). Repeatable directives can be used
    /// to exhaust CPU and memory resources if not limited.
    /// </summary>
    public int MaxAllowedDirectives { get; }

    /// <summary>
    /// Gets the maximum allowed recursion depth of a parsed document.
    /// </summary>
    public int MaxAllowedRecursionDepth { get; }

    /// <summary>
    /// Gets the experimental parser options
    /// which are by default switched of.
    /// </summary>
    public ParserOptionsExperimental Experimental { get; }

    /// <summary>
    /// Gets the default parser options.
    /// </summary>
    public static ParserOptions Default { get; } = new();

    /// <summary>
    /// Gets the default parser options with the locations switched of.
    /// </summary>
    public static ParserOptions NoLocation { get; } = new(noLocations: true);

    /// <summary>
    /// Gets parser options for documents from a trusted source, such as persisted operation
    /// documents or documents the server produced itself. The limits that bound untrusted
    /// request parsing are lifted while the recursion depth guard remains.
    /// Never use these options to parse text received from a client.
    /// </summary>
    public static ParserOptions Trusted { get; } = new(
        maxAllowedNodes: int.MaxValue,
        maxAllowedTokens: int.MaxValue,
        maxAllowedFields: int.MaxValue,
        maxAllowedDirectives: int.MaxValue);
}
