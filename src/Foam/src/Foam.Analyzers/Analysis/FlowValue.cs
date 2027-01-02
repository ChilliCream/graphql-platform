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
    private FlowValue? _resultElement;
    private FlowValue[]? _resultTupleItems;
    private FlowTypeInfo? _resultCheckType;

    public string? Type { get; } = type;

    public bool IsChild { get; } = child;

    public bool HasUnknownFacts { get; init; }

    /// <summary>
    /// The type is the declared result of a non-generic step or of a child input, or it follows from such types alone,
    /// as that of a projection. The type of any other value can come from an expression that the input compilation
    /// binds to another method.
    /// </summary>
    public bool HasDeclaredType
    {
        get => TupleItems is { } items ? items.All(static item => item.HasDeclaredType) : field;
        init;
    }

    public FlowTypeInfo? StaticType { get; } = valueType;

    /// <summary>
    /// The name of the type that the value has once the steps are generated, or <c>null</c> when it is not certain.
    /// <see cref="Type"/> can be a guess of C#, or <c>null</c> while lowering still has to compute it. The group of a
    /// <c>WhenAll</c> and the results of a loop have a certain name without a <see cref="StaticType"/>. A tuple takes it
    /// from its items, because C# can guess the type of the group.
    /// </summary>
    public string? CertainType
    {
        get => TupleItems is { } items ? Helpers.TupleItems.Format([.. items.Select(static item => item.CertainType)])
            : field ?? (StaticType is null ? null : Type ?? StaticType.DisplayName);
        init;
    }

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

    public FlowValue? ResultElement
    {
        get => Identity._resultElement;
        set => Identity._resultElement = value;
    }

    public FlowValue[]? ResultTupleItems
    {
        get => TupleItems ?? Identity.TupleItems ?? Identity._resultTupleItems;
        set => Identity._resultTupleItems = value;
    }

    public FlowTypeInfo? ResultCheckType
    {
        get => StaticType ?? Identity._resultCheckType;
        init => _resultCheckType = value;
    }

    public FlowValue WithType(FlowTypeInfo view, bool preservesIdentity)
        => new(view.DisplayName, preservesIdentity && IsChild, view, preservesIdentity ? Identity : null)
        {
            HasUnknownFacts = preservesIdentity && HasUnknownFacts,
            HasDeclaredType = !view.HasIncompleteIdentity
        };

    /// <summary>
    /// The same value after a test that it is not null.
    /// </summary>
    public FlowValue WithoutNull()
        => (Type ?? StaticType?.DisplayName)?.EndsWith("?", StringComparison.Ordinal) == true
            ? new(Trim(Type), IsChild, StaticType?.WithoutNull(), Identity)
            {
                HasUnknownFacts = HasUnknownFacts,
                HasDeclaredType = HasDeclaredType,
                CertainType = Trim(CertainType)
            }
            : this;

    private static string? Trim(string? name)
        => name?.EndsWith("?", StringComparison.Ordinal) == true ? name.Substring(0, name.Length - 1) : name;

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
            CertainType = CertainType,
            AnswerProofs = proofs
        };

    public FlowValue WithDeclaredType()
        => new(Type, IsChild, StaticType)
        {
            HasUnknownFacts = HasUnknownFacts,
            HasDeclaredType = true,
            CertainType = CertainType
        };

    /// <summary>
    /// The same value with the type that a wrapper declares for it.
    /// </summary>
    public FlowValue WithDeclaredType(FlowTypeInfo type)
        => new(type.DisplayName, IsChild, type, Identity)
        {
            HasUnknownFacts = HasUnknownFacts,
            HasDeclaredType = true,
            TupleItems = TupleItems
        };

    /// <summary>
    /// The value with a type that follows from declared types. Lowering still computes the name that it writes.
    /// </summary>
    public FlowValue WithLinkedType(FlowTypeInfo type)
        => new(Type, IsChild, type)
        {
            HasUnknownFacts = HasUnknownFacts,
            HasDeclaredType = true,
            CertainType = type.DisplayName
        };

    public FlowValue Replace() => new(Type, valueType: StaticType) { CertainType = CertainType };
}
