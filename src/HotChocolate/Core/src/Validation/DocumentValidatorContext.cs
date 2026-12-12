using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Validation.Properties;

namespace HotChocolate.Validation;

/// <summary>
/// This interface represents the document validation context that can
/// be used by validation visitors to build up state.
/// </summary>
public sealed class DocumentValidatorContext : IFeatureProvider
{
    private readonly List<IError> _errors = [];
    private readonly PooledFeatureCollection _features;
    private readonly List<int> _fragmentVariableScopes = [];
    private readonly List<(string Name, VariableDefinitionNode? Shadowed)> _shadowedVariables = [];
    private ISchemaDefinition? _schema;
    private int _maxAllowedErrors;
    private int _maxLocationsPerError;

    /// <summary>
    /// Initializes a new instance of <see cref="DocumentValidatorContext"/>.
    /// </summary>
    public DocumentValidatorContext()
    {
        _features = new PooledFeatureCollection(this);
        _features.Set(this);
    }

    /// <summary>
    /// Gets the schema on which the validation is executed.
    /// </summary>
    public ISchemaDefinition Schema
    {
        get
        {
            if (_schema is null)
            {
                throw new InvalidOperationException(
                    Resources.DocumentValidatorContext_Context_Invalid_State);
            }
            return _schema;
        }
    }

    /// <summary>
    /// Gets the unique document identifier.
    /// </summary>
    public OperationDocumentId DocumentId { get; private set; }

    /// <summary>
    /// Gets the document that is being validated.
    /// </summary>
    public DocumentNode Document { get; private set; } = null!;

    /// <summary>
    /// The current visitation path of syntax nodes.
    /// </summary>
    public List<ISyntaxNode> Path { get; } = [];

    /// <summary>
    /// The current visitation path of selection sets.
    /// </summary>
    public List<SelectionSetNode> SelectionSets { get; } = [];

    /// <summary>
    /// Gets the fragment context used to track the fragments that are visited
    /// during the visitation of a document.
    /// </summary>
    public FragmentContext Fragments { get; } = new();

    /// <summary>
    /// Gets a map exposing the variable definitions by name.
    /// </summary>
    public Dictionary<string, VariableDefinitionNode> Variables { get; } = [];

    /// <summary>
    /// The current visitation path of types.
    /// </summary>
    public List<IType> Types { get; } = [];

    /// <summary>
    /// The current visitation path of directive types.
    /// </summary>
    public List<IDirectiveDefinition> Directives { get; } = [];

    /// <summary>
    /// The current visitation path of output fields.
    /// </summary>
    public List<IOutputFieldDefinition> OutputFields { get; } = [];

    /// <summary>
    /// The current visitation path of selections.
    /// </summary>
    public List<FieldNode> Fields { get; } = [];

    /// <summary>
    /// The current visitation path of input fields.
    /// </summary>
    public List<IInputValueDefinition> InputFields { get; } = [];

    /// <summary>
    /// The feature collection that is used to execute the validation.
    /// </summary>
    public IFeatureCollection Features => _features;

    /// <summary>
    /// A dictionary to store arbitrary visitor data.
    /// </summary>
    public Dictionary<string, object?> ContextData { get; } = [];

    /// <summary>
    /// A set that stores the visited fragments (type-name, spread-name).
    /// </summary>
    public HashSet<(string, string)> VisitedFragments { get; } = [];

    /// <summary>
    /// A list to track validation errors that occurred during the visitation.
    /// </summary>
    public IReadOnlyList<IError> Errors => _errors;

    /// <summary>
    /// Defines that a visitation has found an unexpected error
    /// that is no concern of the current validation rule.
    /// If no other error is found by any validation, this will
    /// lead to an unexpected validation error.
    /// </summary>
    public bool UnexpectedErrorsDetected { get; set; }

    /// <summary>
    /// Defines that a fatal error was detected and that the analyzer will be aborted.
    /// </summary>
    public bool FatalErrorDetected { get; set; }

    /// <summary>
    /// Defines that the result of the running non-cacheable rule is the same for every request
    /// that uses the current document.
    /// </summary>
    internal bool IsRequestIndependent { get; set; }

    /// <summary>
    /// The maximum number of locations per error.
    /// </summary>
    public int MaxLocationsPerError => _maxLocationsPerError;

    public void Initialize(
        ISchemaDefinition schema,
        OperationDocumentId documentId,
        DocumentNode document,
        int maxAllowedErrors,
        int maxLocationsPerError,
        int maxAllowedFragmentVisits,
        IFeatureCollection? features)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAllowedErrors, 1);

        _schema = schema;
        DocumentId = documentId;
        Document = document;
        _maxAllowedErrors = maxAllowedErrors;
        _maxLocationsPerError = maxLocationsPerError;

        Fragments.SetMaxAllowedFragmentVisits(maxAllowedFragmentVisits);

        _features.Initialize(features);

        foreach (var definitionNode in document.Definitions)
        {
            if (definitionNode.Kind is SyntaxKind.FragmentDefinition)
            {
                var fragmentDefinition = Unsafe.As<FragmentDefinitionNode>(definitionNode);
                Fragments[fragmentDefinition.Name.Value] = fragmentDefinition;
            }
        }
    }

    /// <summary>
    /// Brings the variables that <paramref name="fragment"/> declares into scope. A declaration
    /// shadows a variable of the same name until the scope is left.
    /// </summary>
    /// <param name="fragment">
    /// The fragment definition whose variables shall be brought into scope.
    /// </param>
    public void EnterFragmentVariableScope(FragmentDefinitionNode fragment)
    {
        _fragmentVariableScopes.Add(_shadowedVariables.Count);

        var variableDefinitions = fragment.VariableDefinitions;

        for (var i = 0; i < variableDefinitions.Count; i++)
        {
            var variableDefinition = variableDefinitions[i];
            var variableName = variableDefinition.Variable.Name.Value;

            Variables.TryGetValue(variableName, out var shadowed);
            _shadowedVariables.Add((variableName, shadowed));
            Variables[variableName] = variableDefinition;
        }
    }

    /// <summary>
    /// Defines whether a fragment that is currently in scope declares
    /// <paramref name="variableName"/>.
    /// </summary>
    /// <param name="variableName">
    /// The name of the variable, without the leading dollar sign.
    /// </param>
    public bool IsFragmentVariable(string variableName)
    {
        // The innermost scope is at the end of the list.
        for (var i = _shadowedVariables.Count - 1; i >= 0; i--)
        {
            if (_shadowedVariables[i].Name.Equals(variableName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes the variables of the innermost fragment scope out of scope and restores the
    /// declarations they shadowed.
    /// </summary>
    public void LeaveFragmentVariableScope()
    {
        if (_fragmentVariableScopes.Count == 0)
        {
            return;
        }

        var start = _fragmentVariableScopes[^1];
        _fragmentVariableScopes.RemoveAt(_fragmentVariableScopes.Count - 1);

        for (var i = _shadowedVariables.Count - 1; i >= start; i--)
        {
            var (variableName, shadowed) = _shadowedVariables[i];

            if (shadowed is null)
            {
                Variables.Remove(variableName);
            }
            else
            {
                Variables[variableName] = shadowed;
            }
        }

        _shadowedVariables.RemoveRange(start, _shadowedVariables.Count - start);
    }

    /// <summary>
    /// Reports an error.
    /// </summary>
    /// <param name="error">
    /// The validation error that shall be reported.
    /// </param>
    public void ReportError(IError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        _errors.Add(error);

        if (_errors.Count >= _maxAllowedErrors)
        {
            throw new MaxValidationErrorsException();
        }
    }

    /// <summary>
    /// Resets the context between document visitations.
    /// We keep the Schema, DocumentId, and the Fragment lookups.
    /// </summary>
    internal void Reset()
    {
        Path.Clear();
        SelectionSets.Clear();
        Fragments.ResetForNextRule();
        Types.Clear();
        Directives.Clear();
        OutputFields.Clear();
        Fields.Clear();
        InputFields.Clear();
        VisitedFragments.Clear();
        _shadowedVariables.Clear();
        _fragmentVariableScopes.Clear();

        // we just make sure that all features are reset but we do not want
        // to fully reset the feature collection.
        foreach (var feature in Features)
        {
            if (feature.Value is ValidatorFeature validatorFeature)
            {
                validatorFeature.Reset();
            }
        }
    }

    /// <summary>
    /// Clears the context fully after a full validation run is completed,
    /// and this context is returned to the pool.
    /// </summary>
    internal void Clear()
    {
        _schema = null;
        Document = null!;
        UnexpectedErrorsDetected = false;
        FatalErrorDetected = false;
        IsRequestIndependent = false;
        _features.Reset();

        Path.Clear();
        SelectionSets.Clear();
        Fragments.Clear();
        Variables.Clear();
        _shadowedVariables.Clear();
        _fragmentVariableScopes.Clear();
        Types.Clear();
        Directives.Clear();
        OutputFields.Clear();
        Fields.Clear();
        InputFields.Clear();
        ContextData.Clear();
        VisitedFragments.Clear();
        _errors.Clear();
    }

    /// <summary>
    /// This context is used to track the fragments that are visited
    /// during the visitation of a document.
    /// </summary>
    public sealed class FragmentContext
    {
        private readonly HashSet<string> _visited = [];
        private readonly Dictionary<string, FragmentDefinitionNode> _fragments = [with(StringComparer.Ordinal)];
        private readonly Dictionary<string, int> _lastWalkOperations =
            [with(StringComparer.Ordinal)];
        private readonly Dictionary<string, int> _syntaxSizes = [with(StringComparer.Ordinal)];
        private int _maxAllowedFragmentVisits;
        private int _fragmentVisits;
        private int _maxAllowedRepeatedFragmentNodes = int.MaxValue;
        private int _repeatedFragmentNodes;
        private int _operation;

        public IEnumerable<string> Names => _fragments.Keys;

        public FragmentDefinitionNode this[string name]
        {
            get
            {
                return _fragments[name];
            }
            internal set
            {
                _fragments[name] = value;
            }
        }

        public bool TryGet(FragmentSpreadNode spread, [NotNullWhen(true)] out FragmentDefinitionNode? fragment)
            => _fragments.TryGetValue(spread.Name.Value, out fragment);

        public bool TryEnter(FragmentSpreadNode spread, [NotNullWhen(true)] out FragmentDefinitionNode? fragment)
        {
            if (_fragmentVisits >= _maxAllowedFragmentVisits)
            {
                fragment = null;
                return false;
            }

            if (_visited.Add(spread.Name.Value)
                && _fragments.TryGetValue(spread.Name.Value, out fragment))
            {
                _fragmentVisits++;
                return true;
            }

            fragment = null;
            return false;
        }

        // Removes the fragment name from _visited so that sibling spreads of the same
        // fragment can re-enter and re-walk the body. Callers that want per-spread
        // re-walks (e.g. CostAnalyzer) call this on leave. The base validation walker
        // intentionally does NOT call Leave so each fragment is walked at most once per
        // operation by default, which is what most validation rules want.
        public void Leave(FragmentSpreadNode spread)
            => _visited.Remove(spread.Name.Value);

        public void Leave(FragmentDefinitionNode fragment)
            => _visited.Remove(fragment.Name.Value);

        public bool Exists(FragmentSpreadNode spread)
            => _fragments.ContainsKey(spread.Name.Value);

        internal void SetMaxAllowedFragmentVisits(int maxAllowedFragmentVisits)
        {
            _maxAllowedFragmentVisits = maxAllowedFragmentVisits;
        }

        /// <summary>
        /// Returns <c>true</c> if the fragment of <paramref name="spread"/> exists and was not
        /// visited yet, but the fragment visits are used up.
        /// </summary>
        internal bool IsRefusedByVisitLimit(FragmentSpreadNode spread)
            => _fragmentVisits >= _maxAllowedFragmentVisits
                && !_visited.Contains(spread.Name.Value)
                && _fragments.ContainsKey(spread.Name.Value);

        internal void SetMaxAllowedRepeatedFragmentNodes(int maxAllowedRepeatedFragmentNodes)
        {
            _maxAllowedRepeatedFragmentNodes = maxAllowedRepeatedFragmentNodes;
        }

        /// <summary>
        /// Pays for walking <paramref name="fragment"/> in the current operation when an earlier
        /// operation already walked it, and returns <c>false</c> when the payment would exceed
        /// the allowed repeated fragment nodes.
        /// </summary>
        internal bool TryPayForRepeatedWalk(FragmentDefinitionNode fragment)
        {
            ref var lastOperation = ref CollectionsMarshal.GetValueRefOrAddDefault(
                _lastWalkOperations,
                fragment.Name.Value,
                out var walked);

            if (walked && lastOperation != _operation)
            {
                var syntaxSize = GetSyntaxSize(fragment);

                if (syntaxSize > _maxAllowedRepeatedFragmentNodes - _repeatedFragmentNodes)
                {
                    return false;
                }

                _repeatedFragmentNodes += syntaxSize;
            }

            lastOperation = _operation;

            return true;
        }

        internal void ResetForNextOperation()
        {
            _visited.Clear();
            _fragmentVisits = 0;
            _operation++;
        }

        internal void ResetForNextRule()
        {
            ResetForNextOperation();
            _lastWalkOperations.Clear();
            _repeatedFragmentNodes = 0;
        }

        internal void Clear()
        {
            _visited.Clear();
            _fragments.Clear();
            _fragmentVisits = 0;
            _lastWalkOperations.Clear();
            _syntaxSizes.Clear();
            _maxAllowedRepeatedFragmentNodes = int.MaxValue;
            _repeatedFragmentNodes = 0;
            _operation = 0;
        }

        private int GetSyntaxSize(FragmentDefinitionNode fragment)
        {
            if (_syntaxSizes.TryGetValue(fragment.Name.Value, out var cachedSyntaxSize))
            {
                return cachedSyntaxSize;
            }

            var syntaxSize = CountSyntaxNodes(fragment);
            _syntaxSizes[fragment.Name.Value] = syntaxSize;

            return syntaxSize;
        }

        private static int CountSyntaxNodes(ISyntaxNode node)
        {
            var count = 1;

            foreach (var child in node.GetNodes())
            {
                count += CountSyntaxNodes(child);
            }

            return count;
        }
    }
}
