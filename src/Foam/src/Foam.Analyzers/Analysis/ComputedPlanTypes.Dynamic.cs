using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analysis;

// An object and a dynamic value are the same at run time, but C# picks the overload of a call with a dynamic
// argument at run time. A copy therefore declares its variables with the static types of the authored code.
internal partial class ComputedPlanTypes
{
    public const string DynamicStepRejection = "dynamically built step";

    private readonly SortedDictionary<int, DynamicVariableInfo> _dynamicVariables = [];
    private HashSet<TextSpan>? _dynamicConditions;

    /// <summary>
    /// The variables with dynamic in the type of the plan or of the authored code. Read fills them.
    /// </summary>
    public EquatableArray<DynamicVariableInfo> DynamicVariables => new(_dynamicVariables.Values);

    /// <summary>
    /// The conditions that can be dynamic, relative to the method start. Read fills them.
    /// </summary>
    public IReadOnlyCollection<TextSpan>? DynamicConditions => _dynamicConditions;

    // The type that the authored code gives the variable. It is the type of the plan except for a lambda
    // parameter that has dynamic where the plan has object, or the other way round.
    private string? ReadAuthoredType(string? planned, int declaration)
    {
        if (planned is null)
        {
            return null;
        }
        if (_dynamicVariables.TryGetValue(declaration, out var known))
        {
            return known.ParameterType ?? planned;
        }

        // A comment without an end leaves a parameter without a name, at the end of the method.
        var position = method.SpanStart + declaration;
        var authored =
            method.FullSpan.Contains(position) && method.FindToken(position).Parent is ParameterSyntax parameter
                ? model.GetDeclaredSymbol(parameter, cancellationToken)?.Type
                : null;
        // The symbol decides whether the name means the type dynamic. A type without the name needs no binding.
        if (planned.IndexOf("dynamic", StringComparison.Ordinal) < 0
                && (authored is null || !SymbolExtensions.ContainsDynamic(authored))
            || ReadLinkedType(planned, method.SpanStart) is not { } linked)
        {
            return planned;
        }

        var differs =
            authored is not null
            && !SymbolEqualityComparer.Default.Equals(authored, linked)
            && (SymbolExtensions.ContainsDynamic(authored) || SymbolExtensions.ContainsDynamic(linked))
            && model.Compilation.ClassifyConversion(linked, authored).IsIdentity;
        var variable = new DynamicVariableInfo(declaration)
        {
            IsDynamic = linked.TypeKind == TypeKind.Dynamic,
            ParameterType = differs ? _names.Format(authored!) : null
        };
        if (variable.IsDynamic || differs)
        {
            _dynamicVariables.Add(declaration, variable);
        }
        return variable.ParameterType ?? planned;
    }

    // C# binds a call with a dynamic argument at run time. A loop without type arguments then takes the overload for
    // checks and fails on the step. The factory of a step of the project does not exist yet, so C# has no type for its
    // call here, while the plan knows the calls and the types of their arguments.
    private bool RejectDynamicBody(PlanOperationInfo loop, InvocationExpressionSyntax call)
    {
        if (FindGenericName(call.Expression) is not null
            || loop.FlowChildren[0].Site is not { } site
            || FindSite(site) is not ExpressionSyntax body
            || !IsDynamicStep(body))
        {
            return false;
        }

        var step = model.GetDeclaredSymbol(method, cancellationToken)?.ReturnType;
        AddTypeRejection(
            loop,
            SymbolExtensions.Unwrap(body),
            DynamicStepRejection,
            step is INamedTypeSymbol { TypeArguments: { Length: 1 } results } ? results[0].TypeName() : "T");
        return true;

        bool IsDynamicStep(ExpressionSyntax expression)
            => SymbolExtensions.Unwrap(expression) switch
            {
                InvocationExpressionSyntax invocation when IsStep(loop, Relative(invocation.Span)) => invocation
                    .ArgumentList.Arguments.Any(argument =>
                        IsDynamicStep(argument.Expression) || IsDynamicValue(argument.Expression)
                    ),
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => IsDynamicStep(
                    access.Expression),
                ConditionalExpressionSyntax conditional => IsDynamicStep(conditional.WhenTrue)
                    || IsDynamicStep(conditional.WhenFalse),
                SwitchExpressionSyntax match => match.Arms.Any(arm => IsDynamicStep(arm.Expression)),
                _ => false
            };

        static bool IsStep(PlanOperationInfo node, TextSpan invocation)
            => node.Call is not null && node.Site == invocation
            || node.FlowChildren.Any(child => IsStep(child, invocation));
    }

    private bool IsDynamicValue(ExpressionSyntax expression)
        => model.GetTypeInfo(expression, cancellationToken).Type is { TypeKind: TypeKind.Dynamic }
        || ReadSlots(expression) is { Count: > 0 } slots && InferOrDynamic(expression, slots, out _) == "dynamic";

    // The type of a pattern variable that is dynamic, or for which C# and flow analysis disagree about it.
    private string? ReadDynamicPatternType(SingleVariableDesignationSyntax variable, ITypeSymbol declared)
    {
        var authored = PatternVariableTypes.Read(model, variable, declared, cancellationToken);
        if (authored.TypeKind == TypeKind.Dynamic)
        {
            return "dynamic";
        }
        if (SymbolEqualityComparer.Default.Equals(authored, declared))
        {
            return null;
        }

        var declaration = variable.Identifier.SpanStart - method.SpanStart;
        _dynamicVariables[declaration] = new(declaration);
        // The arm or branch that the value moves to states whether it may be null.
        return _names.Format(authored.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
    }

    // Infer names no type for a dynamic value. A pattern variable can have it, the value of a Map or a let cannot.
    private string? InferOrDynamic(
        SyntaxNode expression,
        IReadOnlyList<Slot> scope,
        out bool mayContainNull,
        bool preserveNullability = true,
        string? text = null)
        => Infer(expression, scope, out var rejection, out mayContainNull, preserveNullability, text: text)
            ?? (rejection?.Reason == TypeNameDiagnostic.Dynamic ? "dynamic" : null);

    // The type that C# gives the pattern variable that a probe selects, as in `(value is object and var x) ? x : ...`.
    private ITypeSymbol ReadProbedVariableType(SemanticModel probe, ExpressionSyntax body, ITypeSymbol type)
    {
        var selected = body switch
        {
            ConditionalExpressionSyntax conditional => conditional.WhenTrue,
            SwitchExpressionSyntax { Arms: { Count: > 0 } arms } => arms[0].Expression,
            _ => null
        };
        return
            selected is IdentifierNameSyntax name
            && probe.GetSymbolInfo(name, cancellationToken).Symbol is ILocalSymbol local
            && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                is SingleVariableDesignationSyntax variable
            ? PatternVariableTypes.Read(probe, variable, type, cancellationToken)
            : type;
    }

    private void ReadCondition(PlanOperationInfo node, IReadOnlyList<Slot> scope)
    {
        if (node.Site is { } site
            && FindSite(site) is ConditionalExpressionSyntax { Condition: var condition }
            && (
                model.GetTypeInfo(condition, cancellationToken).Type is { TypeKind: TypeKind.Dynamic }
                || ReadsDynamicValue(condition, scope)))
        {
            (_dynamicConditions ??= []).Add(Relative(condition.Span));
        }
    }

    // A value from a generated factory has no type where the condition is written. Follow the names that the
    // condition uses from the linked types instead of binding it again: Roslyn can fail on a pattern there.
    private bool ReadsDynamicValue(ExpressionSyntax condition, IReadOnlyList<Slot> scope)
    {
        var names = condition.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().ToArray();
        var types = new List<ITypeSymbol>();
        var followed = new List<HashSet<ITypeSymbol>>();
        foreach (var name in names.OfType<IdentifierNameSyntax>())
        {
            if (model.GetTypeInfo(name, cancellationToken).Type is { } unbound
                && ContainsErrorType(unbound, name.SpanStart)
                && FindVariableType(name, scope) is { } planned
                && ReadLinkedType(planned, name.SpanStart) is { } linked)
            {
                AddType(linked);
            }
        }
        if (types.Count == 0)
        {
            return false;
        }

        foreach (var name in names)
        {
            var binding = model.GetSymbolInfo(name, cancellationToken);
            AddTypes(binding.Symbol is { } symbol ? [symbol] : binding.CandidateSymbols);
        }
        // C# calls the last two without their name.
        var members = names
            .Select(static name => name.Identifier.ValueText)
            .Append(WellKnownMemberNames.DelegateInvokeName)
            .Append(WellKnownMemberNames.DeconstructMethodName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        // The list grows while it is read, by each type that a member adds.
        for (var i = 0; i < types.Count; i++)
        {
            if (SymbolExtensions.ContainsDynamic(types[i]))
            {
                return true;
            }

            foreach (var member in members)
            {
                AddTypes(
                    model.LookupSymbols(condition.SpanStart, types[i], member, includeReducedExtensionMethods: true));
            }
            for (var type = types[i]; type is not null; type = type.BaseType)
            {
                AddTypes(
                    type.GetMembers()
                        .Where(static member =>
                            member
                                is IPropertySymbol { IsIndexer: true }
                                    or IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator }
                        ));
            }
        }
        return false;

        void AddTypes(IEnumerable<ISymbol> symbols)
        {
            foreach (var symbol in symbols)
            {
                var found = symbol switch
                {
                    IMethodSymbol method => method
                        .Parameters.Select(static item => item.Type)
                        .Append(method.ReturnType),
                    IPropertySymbol property => [property.Type],
                    IFieldSymbol field => [field.Type],
                    ILocalSymbol local => [local.Type],
                    IParameterSymbol parameter => [parameter.Type],
                    ITypeSymbol type => [type],
                    _ => []
                };
                foreach (var type in found)
                {
                    AddType(type);
                }
            }
        }

        // A member such as Chunk nests the type of its receiver, so constructed types have no end. The definitions
        // in them have one, and what a value contains is followed for itself.
        void AddType(ITypeSymbol type)
        {
            var definitions = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var parts = new List<ITypeSymbol> { type };
            for (var i = 0; i < parts.Count; i++)
            {
                switch (parts[i])
                {
                    case IArrayTypeSymbol array:
                        definitions.Add(array.BaseType!);
                        parts.Add(array.ElementType);
                        break;
                    case INamedTypeSymbol named:
                        definitions.Add(named.OriginalDefinition);
                        parts.AddRange(named.TypeArguments);
                        break;
                    // The type parameter of a generic method is another one for each receiver.
                    case not ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }:
                        definitions.Add(parts[i]);
                        break;
                }
            }
            if (followed.Any(definitions.SetEquals))
            {
                return;
            }

            followed.Add(definitions);
            types.Add(type);
            foreach (var part in parts.Skip(1))
            {
                AddType(part);
            }
        }
    }
}
