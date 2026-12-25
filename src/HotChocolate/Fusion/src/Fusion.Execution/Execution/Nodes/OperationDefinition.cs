using System.Collections.Immutable;
using System.Runtime.InteropServices;
using HotChocolate.Execution;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Nodes;

internal abstract class OperationDefinition : IOperationPlanNode
{
    private readonly OperationRequirement[] _requirements;
    private readonly string[] _forwardedVariables;
    private readonly ExecutionNodeCondition[] _conditions;
    private readonly ExecutionNodeCondition[][] _conditionAlternatives;
    private OperationResultShape? _resultShape;
    private int[] _parentDependencies = [];
    private IOperationPlanNode[] _dependents = [];
    private IOperationPlanNode[] _dependencies = [];
    private IOperationPlanNode[] _optionalDependencies = [];
    private int _parentDependencyCount;
    private int _dependentCount;
    private int _dependencyCount;
    private int _optionalDependencyCount;

    protected OperationDefinition(
        int id,
        OperationSourceText operation,
        string? lookupTypeName,
        string? schemaName,
        SelectionPath source,
        OperationRequirement[] requirements,
        string[] forwardedVariables,
        ResultSelectionSet resultSelectionSet,
        ExecutionNodeCondition[] conditions,
        ExecutionNodeCondition[][] conditionAlternatives,
        bool requiresFileUpload)
    {
        Id = id;
        SourceText = operation;
        Document = Utf8GraphQLOperationParser.Parse(operation.Value, ParserOptions.Trusted);
        LookupTypeName = lookupTypeName;
        SchemaName = schemaName;
        Source = source;
        _requirements = requirements;
        _forwardedVariables = forwardedVariables;
        ResultSelectionSet = resultSelectionSet.WithOperation(Document, source);
        _conditions = conditions;
        _conditionAlternatives = conditionAlternatives;
        RequiresFileUpload = requiresFileUpload;
    }

    /// <summary>
    /// Gets the unique identifier of this operation definition within the plan.
    /// </summary>
    public int Id { get; }

    /// <summary>
    /// Gets the source text and metadata for the GraphQL operation that this
    /// definition represents.
    /// </summary>
    public OperationSourceText SourceText { get; }

    /// <summary>
    /// Gets the parsed syntax tree of the operation source text.
    /// </summary>
    public Utf8OperationDocument Document { get; }

    /// <summary>
    /// Gets the name of the type that the body of the operation's single root selection is
    /// selected on, or <c>null</c> when the operation is not a lookup.
    /// </summary>
    public string? LookupTypeName { get; }

    /// <summary>
    /// Gets the name of the source schema that this operation targets,
    /// or <c>null</c> when the schema is determined dynamically at runtime.
    /// </summary>
    public string? SchemaName { get; }

    /// <summary>
    /// Gets the path to the local selection set (the selection set within the
    /// source schema request) to extract the data from.
    /// </summary>
    public SelectionPath Source { get; }

    /// <summary>
    /// Gets the data requirements that must be satisfied before this operation
    /// can be executed.
    /// </summary>
    public ReadOnlySpan<OperationRequirement> Requirements => _requirements;

    internal ImmutableArray<OperationRequirement> GetRequirementsArray()
        => ImmutableCollectionsMarshal.AsImmutableArray(_requirements);

    /// <summary>
    /// Gets the names of the variables that are forwarded from the original
    /// client request into this operation.
    /// </summary>
    public ReadOnlySpan<string> ForwardedVariables => _forwardedVariables;

    internal ImmutableArray<string> GetForwardedVariablesArray()
        => ImmutableCollectionsMarshal.AsImmutableArray(_forwardedVariables);

    /// <summary>
    /// Gets the result selection set that describes which fields this operation
    /// populates in the composite result.
    /// </summary>
    public ResultSelectionSet ResultSelectionSet { get; }

    /// <summary>
    /// Gets the shapes that the results of this operation are expected to have.
    /// </summary>
    public OperationResultShape ResultShape => _resultShape ?? InitializeResultShape();

    /// <summary>
    /// Gets the conditions that control whether this operation is skipped.
    /// </summary>
    public ReadOnlySpan<ExecutionNodeCondition> Conditions => _conditions;

    /// <summary>
    /// Gets the alternative condition sets of this operation. The operation runs only when
    /// every entry of <see cref="Conditions"/> passes and, if this list is not empty, at least
    /// one alternative has all of its conditions passing.
    /// </summary>
    public ReadOnlySpan<ExecutionNodeCondition[]> ConditionAlternatives => _conditionAlternatives;

    /// <summary>
    /// Gets whether this operation contains one or more variables that reference
    /// the Upload scalar.
    /// </summary>
    public bool RequiresFileUpload { get; }

    /// <summary>
    /// Gets the identifiers of steps in the parent plan scope that must
    /// complete before this operation definition can run.
    /// </summary>
    public ReadOnlySpan<int> ParentDependencies => _parentDependencies.AsSpan(0, _parentDependencyCount);

    /// <summary>
    /// Gets the nodes that cannot start until this operation definition has
    /// completed.
    /// </summary>
    public ReadOnlySpan<IOperationPlanNode> Dependents => _dependents.AsSpan(0, _dependentCount);

    /// <summary>
    /// Gets the nodes that must complete before this operation definition can
    /// start. These point to the original plan nodes (other operation definitions
    /// or standalone execution nodes), never to batch wrapper nodes.
    /// </summary>
    public ReadOnlySpan<IOperationPlanNode> Dependencies => _dependencies.AsSpan(0, _dependencyCount);

    /// <summary>
    /// Gets the nodes this operation definition runs after without requiring them to succeed.
    /// </summary>
    public ReadOnlySpan<IOperationPlanNode> OptionalDependencies
        => _optionalDependencies.AsSpan(0, _optionalDependencyCount);

    internal void AddDependency(IOperationPlanNode node)
    {
        if (_dependencies.Length == 0)
        {
            _dependencies = new IOperationPlanNode[4];
        }

        if (_dependencyCount == _dependencies.Length)
        {
            Array.Resize(ref _dependencies, _dependencyCount * 2);
        }

        _dependencies[_dependencyCount++] = node;
    }

    internal void AddOptionalDependency(IOperationPlanNode node)
    {
        if (_optionalDependencies.Length == 0)
        {
            _optionalDependencies = new IOperationPlanNode[4];
        }

        if (_optionalDependencyCount == _optionalDependencies.Length)
        {
            Array.Resize(ref _optionalDependencies, _optionalDependencyCount * 2);
        }

        _optionalDependencies[_optionalDependencyCount++] = node;
    }

    internal void AddParentDependency(int parentNodeId)
    {
        if (_parentDependencies.Length == 0)
        {
            _parentDependencies = new int[4];
        }

        if (_parentDependencyCount == _parentDependencies.Length)
        {
            Array.Resize(ref _parentDependencies, _parentDependencyCount * 2);
        }

        _parentDependencies[_parentDependencyCount++] = parentNodeId;
    }

    internal void AddDependent(IOperationPlanNode node)
    {
        if (_dependents.Length == 0)
        {
            _dependents = new IOperationPlanNode[4];
        }

        if (_dependentCount == _dependents.Length)
        {
            Array.Resize(ref _dependents, _dependentCount * 2);
        }

        _dependents[_dependentCount++] = node;
    }

    internal void Seal()
    {
        if (_dependencies.Length > _dependencyCount)
        {
            Array.Resize(ref _dependencies, _dependencyCount);
        }

        if (_dependents.Length > _dependentCount)
        {
            Array.Resize(ref _dependents, _dependentCount);
        }

        if (_optionalDependencies.Length > _optionalDependencyCount)
        {
            Array.Resize(ref _optionalDependencies, _optionalDependencyCount);
        }

        if (_parentDependencies.Length > _parentDependencyCount)
        {
            Array.Resize(ref _parentDependencies, _parentDependencyCount);
        }

        Array.Sort(_dependencies, static (a, b) => a.Id.CompareTo(b.Id));
        Array.Sort(_dependents, static (a, b) => a.Id.CompareTo(b.Id));
        Array.Sort(_optionalDependencies, static (a, b) => a.Id.CompareTo(b.Id));
        Array.Sort(_parentDependencies, static (a, b) => a.CompareTo(b));
    }

    private OperationResultShape InitializeResultShape()
    {
        var created = OperationResultShape.Create(Document);
        return Interlocked.CompareExchange(ref _resultShape, created, null) ?? created;
    }
}
