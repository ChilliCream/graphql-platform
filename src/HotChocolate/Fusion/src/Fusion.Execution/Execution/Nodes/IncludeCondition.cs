using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Nodes;

internal readonly struct IncludeCondition : IEquatable<IncludeCondition>
{
    private readonly string? _skip;
    private readonly string? _include;

    public IncludeCondition(string? skip, string? include)
    {
        _skip = skip;
        _include = include;
    }

    public string? Skip => _skip;

    public string? Include => _include;

    /// <summary>
    /// Evaluates the condition against the variable values. A <c>@skip</c> variable is read
    /// before an <c>@include</c> variable.
    /// </summary>
    public ConditionState Evaluate(IVariableValueCollection variableValues, out bool hasNullVariable)
    {
        hasNullVariable = false;
        if (_skip is not null)
        {
            if (!TryGetBoolean(variableValues, _skip, out var skip))
            {
                return GetUnreadableState(variableValues, _skip, out hasNullVariable);
            }

            if (skip)
            {
                // The include directive is not evaluated, but its null must still stay off the wire.
                hasNullVariable = _include is not null && IsNull(variableValues, _include);
                return ConditionState.Excluded;
            }
        }

        if (_include is not null)
        {
            if (!TryGetBoolean(variableValues, _include, out var include))
            {
                return GetUnreadableState(variableValues, _include, out hasNullVariable);
            }

            if (!include)
            {
                return ConditionState.Excluded;
            }
        }

        return ConditionState.Included;
    }

    /// <summary>
    /// Gets the directive and the variable of the first condition variable that holds an
    /// explicit null.
    /// </summary>
    public bool TryGetNullVariable(
        IVariableValueCollection variableValues,
        [NotNullWhen(true)] out string? directiveName,
        [NotNullWhen(true)] out string? variableName)
    {
        if (_skip is not null && IsNull(variableValues, _skip))
        {
            directiveName = DirectiveNames.Skip.Name;
            variableName = _skip;
            return true;
        }

        if (_include is not null && IsNull(variableValues, _include))
        {
            directiveName = DirectiveNames.Include.Name;
            variableName = _include;
            return true;
        }

        directiveName = null;
        variableName = null;
        return false;
    }

    /// <summary>
    /// Reads the <c>if</c> value of a condition variable. A variable that is absent, holds an
    /// explicit null or is not a boolean is not read.
    /// </summary>
    public static bool TryGetBoolean(
        IVariableValueCollection variableValues,
        string variableName,
        out bool value)
    {
        if (variableValues.TryGetValue<BooleanValueNode>(variableName, out var booleanValue))
        {
            value = booleanValue.Value;
            return true;
        }

        value = false;
        return false;
    }

    /// <summary>
    /// Determines whether a condition variable holds an explicit null.
    /// </summary>
    public static bool IsNull(IVariableValueCollection variableValues, string variableName)
        => variableValues.TryGetValue<NullValueNode>(variableName, out _);

    private static ConditionState GetUnreadableState(
        IVariableValueCollection variableValues,
        string variableName,
        out bool hasNullVariable)
    {
        hasNullVariable = IsNull(variableValues, variableName);
        return hasNullVariable
            ? ConditionState.Invalid
            : throw new InvalidOperationException($"The variable {variableName} has an invalid value.");
    }

    public bool Equals(IncludeCondition other)
        => string.Equals(Skip, other.Skip, StringComparison.Ordinal)
            && string.Equals(Include, other.Include, StringComparison.Ordinal);

    public override bool Equals([NotNullWhen(true)] object? obj)
        => obj is IncludeCondition other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(Skip, Include);

    public static bool TryCreate(FieldNode field, out IncludeCondition includeCondition)
        => TryCreate(field.Directives, out includeCondition);

    public static bool TryCreate(InlineFragmentNode inlineFragment, out IncludeCondition includeCondition)
        => TryCreate(inlineFragment.Directives, out includeCondition);

    private static bool TryCreate(IReadOnlyList<DirectiveNode> directives, out IncludeCondition includeCondition)
    {
        string? skip = null;
        string? include = null;

        if (directives.Count == 0)
        {
            includeCondition = default;
            return false;
        }

        if (directives.Count == 1)
        {
            TryParseDirective(directives[0], ref skip, ref include);
            if (TryCreateIncludeCondition(out includeCondition))
            {
                return true;
            }
        }

        if (directives.Count == 2)
        {
            TryParseDirective(directives[0], ref skip, ref include);
            TryParseDirective(directives[1], ref skip, ref include);
            return TryCreateIncludeCondition(out includeCondition);
        }

        if (directives.Count == 3)
        {
            TryParseDirective(directives[0], ref skip, ref include);
            TryParseDirective(directives[1], ref skip, ref include);

            if (skip is not null && include is not null)
            {
                includeCondition = new IncludeCondition(skip, include);
                return true;
            }

            TryParseDirective(directives[2], ref skip, ref include);
            return TryCreateIncludeCondition(out includeCondition);
        }

        for (var i = 0; i < directives.Count; i++)
        {
            TryParseDirective(directives[i], ref skip, ref include);

            if (skip is not null && include is not null)
            {
                includeCondition = new IncludeCondition(skip, include);
                return true;
            }
        }

        includeCondition = default;
        return false;

        bool TryCreateIncludeCondition(out IncludeCondition includeCondition)
        {
            if (skip is not null || include is not null)
            {
                includeCondition = new IncludeCondition(skip, include);
                return true;
            }

            includeCondition = default;
            return false;
        }
    }

    private static void TryParseDirective(DirectiveNode directive, ref string? skip, ref string? include)
    {
        if (directive.Name.Value.Equals(DirectiveNames.Skip.Name, StringComparison.Ordinal)
            && directive.Arguments.Count == 1
            && directive.Arguments[0].Value is VariableNode skipVariable)
        {
            skip = skipVariable.Name.Value;
        }
        else if (directive.Name.Value.Equals(DirectiveNames.Include.Name, StringComparison.Ordinal)
            && directive.Arguments.Count == 1
            && directive.Arguments[0].Value is VariableNode includeVariable)
        {
            include = includeVariable.Name.Value;
        }
    }
}

/// <summary>
/// The outcome of evaluating an <see cref="IncludeCondition"/> for a request.
/// </summary>
internal enum ConditionState
{
    /// <summary>
    /// The selection is collected.
    /// </summary>
    Included,

    /// <summary>
    /// The selection is not collected.
    /// </summary>
    Excluded,

    /// <summary>
    /// A condition variable holds an explicit null, which raises an error where the
    /// selection set that holds the directive is collected.
    /// </summary>
    Invalid
}
