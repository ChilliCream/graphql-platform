using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Object identity represents a binding, so aliases share evidence and new projections do not.
/// </summary>
internal sealed class FlowValue(
    string? type,
    bool child = false,
    FlowTypeInfo? valueType = null,
    FlowValue? identity = null)
{
    private readonly IReadOnlyList<AnswerProof>? _answerProofs;

    public string? Type { get; } = type;

    public bool IsChild { get; } = child;

    public bool HasUnknownFacts { get; init; }

    /// <summary>
    /// The type is the declared result of a non-generic step. Other types can come from an expression that the input
    /// compilation binds to another method.
    /// </summary>
    public bool HasDeclaredType { get; init; }

    public FlowTypeInfo? StaticType { get; } = valueType;

    public FlowValue Identity => identity ?? this;

    /// <summary>
    /// The facts that this value proves as the answer of a leaf. Every alias is the same answer, and any other value
    /// has none.
    /// </summary>
    public IReadOnlyList<AnswerProof>? AnswerProofs
    {
        get => Identity._answerProofs;
        private init => _answerProofs = value;
    }

    /// <summary>
    /// Whether the value, or an item of it, is the answer of a leaf that proves a fact.
    /// </summary>
    public bool HasAnswerProofs
        => AnswerProofs is not null || TupleItems?.Any(static item => item.HasAnswerProofs) == true;

    public FlowValue[]? TupleItems { get; init; }

    public FlowValue WithType(FlowTypeInfo view, bool preservesIdentity)
        => new(view.DisplayName, preservesIdentity && IsChild, view, preservesIdentity ? Identity : null)
        {
            HasUnknownFacts = preservesIdentity && HasUnknownFacts
        };

    /// <summary>
    /// The same value after a test that it is not null.
    /// </summary>
    public FlowValue WithoutNull()
        => Type?.EndsWith("?", StringComparison.Ordinal) == true
            ? new(Type.Substring(0, Type.Length - 1), IsChild, StaticType?.WithoutNull(), Identity)
            {
                HasUnknownFacts = HasUnknownFacts,
                HasDeclaredType = HasDeclaredType
            }
            : this;

    /// <summary>
    /// The value as a lambda parameter that differs from it in dynamic only.
    /// </summary>
    public FlowValue WithParameterType(ParameterTypeInfo parameter)
        => new(parameter.Name, IsChild, parameter.Type, Identity) { HasUnknownFacts = HasUnknownFacts };

    public FlowValue WithAnswerProofs(IReadOnlyList<AnswerProof> proofs)
        => new(Type, IsChild, StaticType)
        {
            HasUnknownFacts = HasUnknownFacts,
            HasDeclaredType = HasDeclaredType,
            AnswerProofs = proofs
        };

    public FlowValue Replace() => new(Type, valueType: StaticType);
}
