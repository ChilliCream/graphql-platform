using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Effects that escape an expression and the binding passed to the next operation.
/// </summary>
internal sealed class FlowResult(FlowValue value, PlanOperationInfo node)
{
    public LocationInfo? SuccessEnd { get; set; }

    public FlowValue Value { get; set; } = value;

    public PlanOperationInfo Node { get; set; } = node;

    public HashSet<string> Errors { get; } = [with(StringComparer.Ordinal)];

    public Dictionary<string, ErrorTypeInfo>? ErrorTypes { get; private set; }

    public bool HasOpenErrors { get; set; }

    public bool HasOpenChildErrors { get; set; }

    /// <summary>
    /// The types of child errors that no path passes on.
    /// </summary>
    public EquatableArray<ErrorTypeInfo> HandledChildErrors { get; private set; }

    public bool HasOpenErrorContract { get; set; }

    public bool HasUnknownCalleeErrors { get; set; }

    public MessageErrorSource MessageErrorSource { get; set; }

    public string? UnknownErrorCall { get; set; }

    public bool CanSucceed { get; set; } = true;

    public string? ConflictingErrorName { get; private set; }

    public void AddErrorType(ErrorTypeInfo type)
    {
        var types = ErrorTypes ??= [with(StringComparer.Ordinal)];
        if (types.TryGetValue(type.Name, out var previous) && !previous.HasSameType(type))
        {
            ConflictingErrorName ??= type.Name;
            return;
        }

        types[type.Name] = previous is null ? type : previous.Join(type);
    }

    public void AddHandledChildErrors(IEnumerable<ErrorTypeInfo> types)
    {
        var all = HandledChildErrors.Union(types).ToArray();
        HandledChildErrors = new(all.FirstOrDefault(static type => type.IsObject) is { } any ? [any] : all);
    }

    public void Include(FlowResult other)
    {
        Errors.UnionWith(other.Errors);
        if (other.ErrorTypes is { } types)
        {
            foreach (var name in other.Errors)
            {
                if (types.TryGetValue(name, out var type))
                {
                    AddErrorType(type);
                }
            }
        }
        HasOpenErrors |= other.HasOpenErrors;
        if (other.HasOpenChildErrors)
        {
            HandledChildErrors = HasOpenChildErrors
                ? HandledOnBoth(HandledChildErrors, other.HandledChildErrors)
                : other.HandledChildErrors;
        }
        HasOpenChildErrors |= other.HasOpenChildErrors;
        HasOpenErrorContract |= other.HasOpenErrorContract;
        HasUnknownCalleeErrors |= other.HasUnknownCalleeErrors;
        MessageErrorSource |= other.MessageErrorSource;
        UnknownErrorCall ??= other.UnknownErrorCall;
    }

    private static EquatableArray<ErrorTypeInfo> HandledOnBoth(
        EquatableArray<ErrorTypeInfo> left,
        EquatableArray<ErrorTypeInfo> right)
        => new(
            left.Where(error => right.Any(other => other.Covers(error)))
                .Union(right.Where(error => left.Any(other => other.Covers(error)))));

    public static FlowResult Leaf(PlanOperationKind kind, string? name = null, FlowValue? value = null)
        => new(value ?? new FlowValue(null), FlowOperationInfo.Create(kind, name, default));
}
