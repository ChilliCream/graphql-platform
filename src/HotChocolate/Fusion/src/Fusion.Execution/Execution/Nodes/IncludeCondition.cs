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
    /// Evaluates the condition for the specified variable values. A condition variable that holds
    /// an explicit null excludes the selection and is recorded at <paramref name="index"/> in
    /// <paramref name="invalid"/>.
    /// </summary>
    public bool IsIncluded(
        IVariableValueCollection variableValues,
        int index,
        ref PathIncludeFlagsBuilder invalid)
    {
        if (_skip is not null)
        {
            if (!variableValues.TryGetValue<BooleanValueNode>(_skip, out var value))
            {
                return ExcludeNull(variableValues, _skip, index, ref invalid);
            }

            if (value.Value)
            {
                return false;
            }
        }

        if (_include is not null)
        {
            if (!variableValues.TryGetValue<BooleanValueNode>(_include, out var value))
            {
                return ExcludeNull(variableValues, _include, index, ref invalid);
            }

            if (!value.Value)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Gets the directive name and the variable name of the condition variable
    /// that holds an explicit null in <paramref name="variableValues"/>.
    /// </summary>
    public (string Directive, string Variable) GetNullVariable(IVariableValueCollection variableValues)
        => _skip is not null && variableValues.TryGetValue<NullValueNode>(_skip, out _)
            ? (DirectiveNames.Skip.Name, _skip)
            : (DirectiveNames.Include.Name, _include!);

    private static bool ExcludeNull(
        IVariableValueCollection variableValues,
        string variableName,
        int index,
        ref PathIncludeFlagsBuilder invalid)
    {
        if (!variableValues.TryGetValue<NullValueNode>(variableName, out _))
        {
            throw new InvalidOperationException($"The variable {variableName} has an invalid value.");
        }

        invalid = invalid.Add(index);
        return false;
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
