using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    // C# binds the bare call to Foam.Flow when the factory of the step with that name cannot take the arguments.
    private bool IsRejectedByHidingStep(InvocationExpressionSyntax call, SimpleNameSyntax name)
    {
        if (!HasFlowOperation(call, name))
        {
            return false;
        }

        var args = call.ArgumentList.Arguments;
        var hasFactory = false;
        foreach (var parameters in ReadHidingStepParameters(call, name))
        {
            if (CanTake(call, parameters, args))
            {
                return false;
            }
            hasFactory = true;
        }
        return hasFactory;
    }

    // With one hiding step, plan analysis can check the arguments whose types come from other steps.
    private bool CanFallBackToFlow(InvocationExpressionSyntax call, SimpleNameSyntax name)
        => HasFlowOperation(call, name) && ReadHidingStepParameters(call, name).Take(2).Count() == 1;

    private bool HasFlowOperation(InvocationExpressionSyntax call, SimpleNameSyntax name)
    {
        var count = call.ArgumentList.Arguments.Count;
        return Symbols.Flow.Any(flow =>
            flow.GetMembers(name.Identifier.ValueText)
                .OfType<IMethodSymbol>()
                .Any(operation =>
                    count <= operation.Parameters.Length
                    && count >= operation.Parameters.Count(static parameter => !parameter.IsOptional)
                )
        );
    }

    // C# lists only the member for such a call, so the factories of referenced steps come from the imports.
    private bool CanStepBehindMemberTake(InvocationExpressionSyntax call, SimpleNameSyntax name)
        => ReadSourceStepParameters(name)
            .Concat(
                _factories
                    .GetImportNamespaces(qualifier: null)
                    .SelectMany(ns =>
                        _imports.FindFactories(ns, "Steps", name.Identifier.ValueText, FindFactoryArity(name))
                    )
                    .Select(static factory => factory.Parameters))
            .Any(parameters => CanTake(call, parameters, call.ArgumentList.Arguments));

    private IEnumerable<ImmutableArray<IParameterSymbol>> ReadHidingStepParameters(
        InvocationExpressionSyntax call,
        SimpleNameSyntax name)
        => ReadSourceStepParameters(name)
            .Concat(
                Model
                    .GetMemberGroup(call.Expression, CancellationToken)
                    .OfType<IMethodSymbol>()
                    .Where(method => method.HasAttribute(Symbols.StepFactoryAttribute))
                    .Select(static method => method.Parameters));

    // A source step has no factory yet. Its factory takes the inputs of the positional constructor.
    private IEnumerable<ImmutableArray<IParameterSymbol>> ReadSourceStepParameters(SimpleNameSyntax name)
    {
        foreach (var record in FindSourceSteps(name, factory: null))
        {
            if (StepConstructorInspector.FindSourceConstructor(record, CancellationToken) is { } constructor)
            {
                yield return constructor.Parameters;
            }
        }
    }

    private bool CanTake(
        InvocationExpressionSyntax call,
        ImmutableArray<IParameterSymbol> parameters,
        SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var taken = new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default);
        for (var i = 0; i < args.Count; i++)
        {
            var parameter =
                args[i].NameColon is { Name.Identifier.ValueText: var named }
                    ? parameters.FirstOrDefault(item =>
                        CSharpIdentifier.GetParameterName(item.Name) == CSharpIdentifier.Escape(named)
                    )
                : i < parameters.Length ? parameters[i] : null;
            if (parameter is null || !CanPass(call, args[i].Expression, parameter.Type))
            {
                return false;
            }
            taken.Add(parameter);
        }
        return parameters.All(parameter => parameter.IsOptional || taken.Contains(parameter));
    }

    // Answers true when the input compilation cannot tell, so that a valid call to the step is never rejected.
    private bool CanPass(InvocationExpressionSyntax call, ExpressionSyntax argument, ITypeSymbol input)
    {
        var value = SymbolExtensions.Unwrap(argument);
        while (value.IsKind(SyntaxKind.SuppressNullableWarningExpression))
        {
            value = SymbolExtensions.Unwrap(((PostfixUnaryExpressionSyntax)value).Operand);
        }
        if (CanPassEachPart(call, value, input))
        {
            return true;
        }
        // A collection expression or a formattable string takes its type from the input.
        if (value is CollectionExpressionSyntax
            || value is InterpolatedStringExpressionSyntax && input.SpecialType != SpecialType.System_String
            || SymbolExtensions.HasOpenType(input)
            || SymbolExtensions.HasTypePart(input, IsError))
        {
            return true;
        }
        var type = Model.GetTypeInfo(value, CancellationToken).Type;
        // Null, default, new() and lambdas have no type of their own, also not as elements of a tuple.
        // A generic method keeps its type parameter while C# cannot infer the type argument from a source step's value.
        if (type is null || SymbolExtensions.HasOpenType(type, TypeParameterKind.Method))
        {
            return true;
        }
        // A step named like an operation has the type of Flow's result until its factory exists.
        if (SymbolExtensions.HasTypePart(type, IsError)
            || value is InvocationExpressionSyntax { Expression: SimpleNameSyntax name }
                && FindSourceSteps(name, factory: null).Any())
        {
            return CanPassStepCall(value, input);
        }
        return MayHaveMisboundType(call, value)
            || Model.ClassifyConversion(value, input).IsImplicit
            // A step record gets its step interfaces from the generator.
            || SymbolExtensions.HasTypePart(input, static part => part.TypeKind == TypeKind.Interface)
                && SymbolExtensions.HasTypePart(type, HoldsSourceStep);
    }

    // C# converts a tuple element by element and a switch expression arm by arm, also when the whole does not convert.
    private bool CanPassEachPart(InvocationExpressionSyntax call, ExpressionSyntax value, ITypeSymbol input)
    {
        if (value is SwitchExpressionSyntax selection)
        {
            return selection.Arms.All(arm =>
                arm.Expression is ThrowExpressionSyntax || CanPass(call, arm.Expression, input)
            );
        }
        var target = input
            is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : input;
        return value is TupleExpressionSyntax tuple
            && target is INamedTypeSymbol { IsTupleType: true } elements
            && elements.TupleElements.Length == tuple.Arguments.Count
            && tuple
                .Arguments.Select((item, i) => (item.Expression, elements.TupleElements[i].Type))
                .All(part => CanPass(call, part.Expression, part.Type));
    }

    // A value that holds or reads the result of a bare call to a hiding step can have a type that comes from Flow.
    // A variable counts by its position, so an earlier call that does not feed it keeps the check silent too.
    private bool MayHaveMisboundType(InvocationExpressionSyntax call, ExpressionSyntax value)
        => HasUnknownPart(value)
        || value.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(IsHidingStepCall)
        || call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } composition
            && value
                .DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(identifier =>
                    FindTypeOrigin(identifier) is { } origin
                    && composition
                        .DescendantNodes()
                        .OfType<InvocationExpressionSyntax>()
                        .Any(other =>
                            other != call
                            && other.Span.End <= origin.End
                            && !origin.Body.Contains(other.Span)
                            && IsHidingStepCall(other)
                        )
                );

    // For a range, pattern or lambda variable, a call can decide its type when it ends before End and is not part of
    // Body.
    private (int End, TextSpan Body)? FindTypeOrigin(IdentifierNameSyntax identifier)
    {
        var symbol = Model.GetSymbolInfo(identifier, CancellationToken).Symbol;
        if (symbol is IRangeVariableSymbol or ILocalSymbol)
        {
            var declaration = symbol.DeclaringSyntaxReferences[0].GetSyntax(CancellationToken);
            return
                declaration
                    is SingleVariableDesignationSyntax
                    {
                        Parent: DeclarationPatternSyntax or RecursivePatternSyntax { Type: not null }
                    }
                ? null
                : (declaration.Span.End, default);
        }
        if (symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.LambdaMethod } }
            && symbol
                .DeclaringSyntaxReferences[0]
                .GetSyntax(CancellationToken)
                .FirstAncestorOrSelf<AnonymousFunctionExpressionSyntax>()
                is { } lambda)
        {
            // Named arguments can put the source of the parameter after the lambda.
            var taker = lambda.FirstAncestorOrSelf<InvocationExpressionSyntax>();
            return (taker?.Span.End ?? lambda.SpanStart, lambda.Span);
        }
        return null;
    }

    // C# can infer a wrong type from the other parts while the type of one part is unknown. The parts of an expression
    // with a written type do not change that type.
    private bool HasUnknownPart(ExpressionSyntax value)
        => !HasWrittenType(value)
        && value
            .DescendantNodesAndSelf(static node => !HasWrittenType(node))
            .OfType<ExpressionSyntax>()
            .Any(HasUnknownType);

    private static bool HasWrittenType(SyntaxNode node)
        => node is ObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax or CastExpressionSyntax;

    // A source step has no step interfaces before the generator ran.
    private bool HasUnknownType(ExpressionSyntax part)
        => Model.GetTypeInfo(part, CancellationToken).Type is { } type
        && SymbolExtensions.HasTypePart(type, item => IsError(item) || HoldsSourceStep(item));

    private bool IsHidingStepCall(InvocationExpressionSyntax call)
        => call.Expression is SimpleNameSyntax name
        && FactoryNameResolver.IsOperationName(name.Identifier.ValueText)
        && FindSourceSteps(name, factory: null).Any();

    private static bool IsError(ITypeSymbol type) => type.TypeKind == TypeKind.Error;

    private bool IsSourceStep(ITypeSymbol type)
        => !type.DeclaringSyntaxReferences.IsEmpty && type.HasAttribute(Symbols.StepAttribute);

    // A class such as 'Bag : List<ParseEmail>' names the step only in its interfaces.
    private bool HoldsSourceStep(ITypeSymbol type)
        => IsSourceStep(type) || type.AllInterfaces.Any(item => SymbolExtensions.HasTypePart(item, IsSourceStep));

    // A call to a source step returns the step's record. The input compilation cannot tell the type of a method call on
    // it, also not for a name such as 'Map', because the record or an extension can declare a method of that name.
    private bool CanPassStepCall(ExpressionSyntax argument, ITypeSymbol input)
    {
        if (SymbolExtensions.Unwrap(argument) is not InvocationExpressionSyntax call)
        {
            return true;
        }

        var qualified = _factories.HasFactoryQualifier(call, out var factory);
        var name = call.Expression switch
        {
            SimpleNameSyntax simple => simple,
            MemberAccessExpressionSyntax member when qualified => member.Name,
            _ => null
        };
        if (name is null
            || !qualified && (_factories.BindsToMember(name) || MayBindOutsideFlow(name)))
        {
            return true;
        }

        var records = FindSourceSteps(name, factory).ToList();
        return records.Count == 0
            || input.TypeKind == TypeKind.Interface
            || input.SpecialType == SpecialType.System_Object
            || records.Any(record =>
                record.Arity != 0 || Model.Compilation.ClassifyCommonConversion(record, input).IsImplicit
            );
    }

    // C# can take an imported method or a variable that holds a delegate instead of the step of that name.
    private bool MayBindOutsideFlow(SimpleNameSyntax name)
    {
        var info = Model.GetSymbolInfo(name, CancellationToken);
        return info.Symbol is { } symbol
            ? !symbol.ContainingType.IsDefinition(Symbols.Flow)
            : info
                .CandidateSymbols.OfType<IMethodSymbol>()
                .Any(method => !method.ContainingType.IsDefinition(Symbols.Flow));
    }
}
