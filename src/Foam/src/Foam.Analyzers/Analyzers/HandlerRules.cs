using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

internal static class HandlerRules
{
    public static void Analyze(SyntaxNodeAnalysisContext context, KnownTypeSymbols symbols)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        var model = context.SemanticModel;
        var cancellationToken = context.CancellationToken;
        if (ReadHandler(call, model, symbols, cancellationToken) is not { } handler)
        {
            return;
        }

        var inPlan = IsPlanSite(call, model, symbols, cancellationToken);
        var owner =
            context.ContainingSymbol?.ContainingType?.ToDisplayString() ?? DiagnosticSource.Quote(handler.Source);
        if (handler.Map || !inPlan)
        {
            foreach (var result in Results(handler.Lambda))
            {
                foreach (var value in ResultArms(result, model, cancellationToken))
                {
                    if (IsOriginalError(value, handler.Parameter, model, cancellationToken))
                    {
                        continue;
                    }

                    var type = model.GetTypeInfo(value, cancellationToken).Type;
                    if (type?.TypeKind == TypeKind.Error || value is ThrowExpressionSyntax)
                    {
                        continue;
                    }

                    if (handler.Map && IsStep(type, handler.Framework, symbols))
                    {
                        context.ReportDiagnostic(
                            FoamDiagnosticBuilder
                                .Create(Errors.StepFromMapError, value.GetLocation())
                                .Step(owner)
                                .What(string.Format(HandlerRules_Analyze_What, DiagnosticSource.Quote(value), owner))
                                .Guide(HandlerRules_Analyze_Guide)
                                .BuildDiagnostic());
                    }
                    else if (!handler.Map && !IsOrElseResult(type, handler.Value, symbols, model.Compilation))
                    {
                        var rejection = InvalidOrElse(
                            value.GetLocation(),
                            DiagnosticSource.Quote(value),
                            owner,
                            handler.Value.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
                        if (NamesError(value, handler.Parameter, model, cancellationToken, out var assigned)
                            && assigned is not null)
                        {
                            rejection.Found(string.Format(HandlerRules_Analyze_Found, assigned.Name));
                        }

                        context.ReportDiagnostic(rejection.BuildDiagnostic());
                    }
                }
            }
        }

        if (inPlan)
        {
            return;
        }

        foreach (var match in Switches(handler.Lambda))
        {
            if (CheckSwitch(match, handler, model, symbols, cancellationToken) is { } missing)
            {
                foreach (var error in missing)
                {
                    context.ReportDiagnostic(
                        IncompleteSwitch(
                                match.SwitchKeyword.GetLocation(),
                                owner,
                                handler.Name,
                                DiagnosticSource.Quote(handler.Source),
                                error)
                            .BuildDiagnostic());
                }
            }
        }
    }

    public static bool ReportsStepFromMapError(
        InvocationExpressionSyntax call,
        ExpressionSyntax creation,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => ReadHandler(call, model, symbols, cancellationToken) is { Map: true } handler
        && Results(handler.Lambda)
            .Any(result =>
                result.Span.Contains(creation.Span)
                && ResultArms(result, model, cancellationToken)
                    .Any(value =>
                        value.Span.Contains(creation.Span)
                        && value is not ThrowExpressionSyntax
                        && !IsOriginalError(value, handler.Parameter, model, cancellationToken)
                        && model.GetTypeInfo(value, cancellationToken).Type is { TypeKind: not TypeKind.Error } type
                        && IsStep(type, handler.Framework, symbols)
                    )
            );

    public static bool OwnsExhaustiveness(
        SwitchExpressionSyntax match,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => match.FirstAncestorOrSelf<LambdaExpressionSyntax>() is { } lambda
        && Outermost(lambda).Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
        && !IsPlanSite(call, model, symbols, cancellationToken)
        && ReadHandler(call, model, symbols, cancellationToken) is { } handler
        && handler.Lambda == lambda
        && CheckSwitch(match, handler, model, symbols, cancellationToken) is not null;

    public static bool IsOrElseResult(
        ITypeSymbol? type,
        ITypeSymbol? value,
        KnownTypeSymbols symbols,
        Compilation compilation)
        => type.IsDefinition(symbols.Failure)
        || type is INamedTypeSymbol result
            && result.IsDefinition(symbols.Result)
            && (value is null || SameRecoveryType(result.TypeArguments[0], value, compilation))
        || type is not null
            && StepInterfaces(type, symbols)
                .Any(step => value is null || SameRecoveryType(step.TypeArguments[0], value, compilation));

    public static bool SameRecoveryType(ITypeSymbol left, ITypeSymbol right, Compilation compilation)
        => SymbolEqualityComparer.Default.Equals(left, right)
        || FlowTypeInspector.Read(compilation, left) is { } first
            && FlowTypeInspector.Read(compilation, right) is { } second
            && first.IsSameType(second);

    public static FoamDiagnosticBuilder InvalidOrElse(Location site, string result, string owner, string value)
        => FoamDiagnosticBuilder
            .Create(Errors.ErrorFromOrElse, site)
            .Step(owner)
            .What(string.Format(HandlerRules_InvalidOrElse_What, result, owner))
            .Guide(string.Format(HandlerRules_InvalidOrElse_Guide, value));

    public static FoamDiagnosticBuilder IncompleteSwitch(
        Location site,
        string owner,
        string handler,
        string source,
        string? error)
        => FoamDiagnosticBuilder
            .Create(Errors.ErrorSwitchWithoutCatchAll, site)
            .Step(owner)
            .What(
                error is null
                    ? string.Format(HandlerRules_IncompleteSwitch_What, handler)
                    : string.Format(HandlerRules_IncompleteSwitch_WhatUnhandledError, handler, error))
            .Found(
                error is null
                    ? string.Format(HandlerRules_IncompleteSwitch_Found, source)
                    : string.Format(HandlerRules_IncompleteSwitch_FoundUnhandledError, source, error))
            .Guide(HandlerRules_IncompleteSwitch_Guide);

    private static bool IsStep(ITypeSymbol? type, IAssemblySymbol framework, KnownTypeSymbols symbols)
        => type is not null
        && (
            CompositionOperations.IsComputation(type, symbols)
            || framework.GetTypeByMetadataName("Foam.IStep") is { } marker
                && (
                    SymbolEqualityComparer.Default.Equals(type, marker)
                    || type.AllInterfaces.Any(item => SymbolEqualityComparer.Default.Equals(item, marker))));

    private static IEnumerable<INamedTypeSymbol> StepInterfaces(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (type is INamedTypeSymbol named && type.IsDefinition(symbols.Step))
        {
            yield return named;
        }
        foreach (var item in type.AllInterfaces)
        {
            if (item.IsDefinition(symbols.Step))
            {
                yield return item;
            }
        }
    }

    private static bool IsPlanSite(
        InvocationExpressionSyntax call,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { Parent: RecordDeclarationSyntax } method
        && model.GetDeclaredSymbol(method, cancellationToken) is { } declared
        && declared.ReturnType.IsDefinition(symbols.Step)
        && declared.ContainingType.HasAttribute(symbols.StepAttribute)
        && (
            declared.Name == "Execute"
            || StepExecution.IsPrivateComposition(declared, symbols, cancellationToken, includeRejected: true));

    private static Handler? ReadHandler(
        InvocationExpressionSyntax call,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        var callee = call.Expression is MemberBindingExpressionSyntax binding ? binding.Name : call.Expression;
        if (callee is not (SimpleNameSyntax or MemberAccessExpressionSyntax)
            || !CompositionOperationTable.Has(SymbolExtensions.NameOf(callee), CompositionOperationFlags.ErrorHandler)
            || model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol method
            || !method.ContainingType.IsDefinition(symbols.StepExtensions)
            || method.TypeArguments is not { Length: 1 } types)
        {
            return null;
        }

        var args = call.ArgumentList.Arguments;
        ExpressionSyntax? source;
        ExpressionSyntax? callback;
        if (method.ReducedFrom is not null
            && args.Count == 1
            && ReadReceiver(call) is { } receiver)
        {
            source = receiver;
            callback = args[0].Expression;
        }
        else if (args.Count == 2)
        {
            source = SymbolExtensions.ArgumentFor(args, 0, "source");
            callback = SymbolExtensions.ArgumentFor(args, 1, method.Name == "MapError" ? "selector" : "handler");
        }
        else
        {
            return null;
        }

        if (source is null
            || callback is null
            || SymbolExtensions.Unwrap(callback) is not LambdaExpressionSyntax lambda
            || OperationBinding.Read(model, lambda, cancellationToken)
                is not IAnonymousFunctionOperation { Symbol.Parameters: { Length: 1 } parameters })
        {
            return null;
        }

        return new(source, lambda, parameters[0], types[0], method.ContainingAssembly, method.Name);
    }

    private static ExpressionSyntax? ReadReceiver(InvocationExpressionSyntax call)
        => call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Expression,
            // In 'source?.OrElse(...)' the source stands before the '?' of the closest access that runs the call.
            MemberBindingExpressionSyntax => call.Ancestors()
                .OfType<ConditionalAccessExpressionSyntax>()
                .First(access => access.WhenNotNull.Span.Contains(call.Span))
                .Expression,
            _ => null
        };

    private static IEnumerable<ExpressionSyntax> Results(LambdaExpressionSyntax lambda)
        => lambda.Body is ExpressionSyntax expression
            ? [expression]
            : BodyNodes(lambda).OfType<ReturnStatementSyntax>().Select(r => r.Expression).OfType<ExpressionSyntax>();

    private static IEnumerable<SyntaxNode> BodyNodes(LambdaExpressionSyntax lambda)
        => lambda.Body.DescendantNodesAndSelf(static node =>
            node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
        );

    private static IEnumerable<SwitchExpressionSyntax> Switches(LambdaExpressionSyntax lambda)
        => BodyNodes(lambda).OfType<SwitchExpressionSyntax>();

    private static IEnumerable<ExpressionSyntax> ResultArms(
        ExpressionSyntax expression,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        expression = SymbolExtensions.Unwrap(expression);
        return expression switch
        {
            PostfixUnaryExpressionSyntax suppressed
                when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression) => ResultArms(
                suppressed.Operand,
                model,
                cancellationToken),
            CastExpressionSyntax cast when IsObjectCast(cast, model, cancellationToken) => ResultArms(
                cast.Expression,
                model,
                cancellationToken),
            ConditionalExpressionSyntax conditional => ResultArms(conditional.WhenTrue, model, cancellationToken)
                .Concat(ResultArms(conditional.WhenFalse, model, cancellationToken)),
            SwitchExpressionSyntax match => match.Arms.SelectMany(arm =>
                ResultArms(arm.Expression, model, cancellationToken)
            ),
            _ => [expression]
        };
    }

    public static bool IsObjectCast(CastExpressionSyntax cast, SemanticModel model, CancellationToken cancellationToken)
        => model.GetTypeInfo(cast.Type, cancellationToken).Type?.SpecialType == SpecialType.System_Object;

    // The designations that name the received error itself. A value type is copied out of its box, so
    // returning it creates a new object and is not the error itself. A variable declared next to other
    // patterns with 'and' or under 'not' names the same object; a 'var' designation counts only alone,
    // because the plan reads it as the error and not as a typed local.
    public static IEnumerable<SingleVariableDesignationSyntax> ReadErrorAliases(
        PatternSyntax pattern,
        SemanticModel model,
        CancellationToken cancellationToken,
        bool isWhole = true)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax parenthesized:
                return ReadErrorAliases(parenthesized.Pattern, model, cancellationToken, isWhole);
            case BinaryPatternSyntax binary when binary.IsKind(SyntaxKind.AndPattern):
                return ReadErrorAliases(binary.Left, model, cancellationToken, isWhole: false)
                    .Concat(ReadErrorAliases(binary.Right, model, cancellationToken, isWhole: false));
            case UnaryPatternSyntax unary when unary.IsKind(SyntaxKind.NotPattern):
                return ReadErrorAliases(unary.Pattern, model, cancellationToken, isWhole: false);
            case VarPatternSyntax { Designation: SingleVariableDesignationSyntax alias } when isWhole:
                return [alias];
            case DeclarationPatternSyntax { Designation: SingleVariableDesignationSyntax alias }
                when IsReferenceLocal(alias, model, cancellationToken):
                return [alias];
            case RecursivePatternSyntax { Designation: SingleVariableDesignationSyntax alias }
                when IsReferenceLocal(alias, model, cancellationToken):
                return [alias];
            default:
                return [];
        }

        static bool IsReferenceLocal(
            SingleVariableDesignationSyntax designation,
            SemanticModel model,
            CancellationToken cancellationToken)
            => model.GetDeclaredSymbol(designation, cancellationToken) is ILocalSymbol { Type.IsReferenceType: true };
    }

    private static bool IsOriginalError(
        ExpressionSyntax expression,
        IParameterSymbol parameter,
        SemanticModel model,
        CancellationToken cancellationToken)
        => NamesError(expression, parameter, model, cancellationToken, out var assigned) && assigned is null;

    // Whether the expression names the handler's parameter or an alias of it. 'assigned' is a name on that path
    // that the handler assigns.
    private static bool NamesError(
        ExpressionSyntax expression,
        IParameterSymbol parameter,
        SemanticModel model,
        CancellationToken cancellationToken,
        out ISymbol? assigned)
    {
        assigned = null;
        if (SymbolExtensions.Unwrap(expression) is not IdentifierNameSyntax identifier
            || model.GetSymbolInfo(identifier, cancellationToken).Symbol is not { } symbol)
        {
            return false;
        }

        if (!SymbolEqualityComparer.Default.Equals(symbol, parameter)
            && !(
                symbol is ILocalSymbol { DeclaringSyntaxReferences.Length: 1 } local
                && local.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken)
                    is SingleVariableDesignationSyntax designation
                && ReadAliasSite(designation) is { } site
                && ReadErrorAliases(site.Pattern, model, cancellationToken).Contains(designation)
                && NamesError(site.Governing, parameter, model, cancellationToken, out assigned)))
        {
            return false;
        }

        if (IsAssigned(symbol, parameter, model, cancellationToken))
        {
            assigned = symbol;
        }

        return true;
    }

    // A name that the handler assigns can hold another object, so it does not stand for the received error.
    private static bool IsAssigned(
        ISymbol symbol,
        IParameterSymbol parameter,
        SemanticModel model,
        CancellationToken cancellationToken)
        => parameter
            .DeclaringSyntaxReferences[0]
            .GetSyntax(cancellationToken)
            .FirstAncestorOrSelf<LambdaExpressionSyntax>()!
            .DescendantNodes()
            .OfType<IdentifierNameSyntax>()
            .Any(name =>
                name.Identifier.ValueText == symbol.Name
                && IsWritten(name)
                && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, cancellationToken).Symbol, symbol)
            );

    private static bool IsWritten(SyntaxNode node)
    {
        // A deconstruction writes each element of its tuple.
        while (
            node.Parent
                is ParenthesizedExpressionSyntax
                    or TupleExpressionSyntax
                    or ArgumentSyntax { Parent: TupleExpressionSyntax }
        )
        {
            node = node.Parent;
        }

        return node.Parent switch
        {
            AssignmentExpressionSyntax assignment => assignment.Left == node,
            ArgumentSyntax argument => argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword,
            RefExpressionSyntax => true,
            _ => false
        };
    }

    // The pattern that declares a designation and the expression that it tests: a switch expression arm,
    // a case label of a switch statement or an 'is' expression.
    private static (PatternSyntax Pattern, ExpressionSyntax Governing)? ReadAliasSite(
        SingleVariableDesignationSyntax designation)
        => designation
            .Ancestors()
            .FirstOrDefault(static node =>
                node is SwitchExpressionArmSyntax or CasePatternSwitchLabelSyntax or IsPatternExpressionSyntax
            ) switch
        {
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match } arm => (
                arm.Pattern,
                match.GoverningExpression),
            CasePatternSwitchLabelSyntax { Parent.Parent: SwitchStatementSyntax statement } label => (
                label.Pattern,
                statement.Expression),
            IsPatternExpressionSyntax test => (test.Pattern, test.Expression),
            _ => null
        };

    // Null denotes a switch whose compiler diagnostic we do not own. A null entry denotes an open contract.
    private static string?[]? CheckSwitch(
        SwitchExpressionSyntax match,
        Handler handler,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        if (!IsOriginalError(match.GoverningExpression, handler.Parameter, model, cancellationToken)
            || OperationBinding.Read(model, match, cancellationToken)
                is ISwitchExpressionOperation { IsExhaustive: true })
        {
            return null;
        }

        var patterns = match.Arms.Select(arm => ReadPattern(arm, model, cancellationToken)).ToArray();
        if (patterns.Any(static pattern => pattern.CoversAll && !pattern.HasGuard))
        {
            return [];
        }
        var errors = DeclaredErrors(handler, model, symbols, cancellationToken);
        if (errors is null)
        {
            return [null];
        }

        var missing = errors
            .Where(error => !patterns.Any(pattern => pattern.CanMatchDeclaredCase(error)))
            .Select(static error => error.Name.Replace("global::", ""))
            .ToArray();
        return missing.Length != 0 || errors.All(error => patterns.Any(pattern => pattern.Covers(error)))
            ? missing
            : null;
    }

    private static ErrorTypeInfo[]? DeclaredErrors(
        Handler handler,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        var type = model.GetTypeInfo(handler.Source, cancellationToken).Type;
        // A nullable struct step runs as the struct, so its errors are the struct's errors.
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }
        if (type is null)
        {
            return null;
        }

        var contract = type.GetAttributes()
            .FirstOrDefault(attribute => attribute.AttributeClass.IsDefinition(symbols.StepContractAttribute));
        if (contract?.NamedArguments.Any(static argument => argument is { Key: "HasOpenErrors", Value.Value: true })
            == true)
        {
            return null;
        }

        var marker = handler.Framework.GetTypeByMetadataName("Foam.IStep`2");
        var typed = (
            type is INamedTypeSymbol named ? type.AllInterfaces.Insert(0, named) : type.AllInterfaces).FirstOrDefault(
            item =>
                SymbolEqualityComparer.Default.Equals(item.OriginalDefinition, marker)
                && SymbolEqualityComparer.Default.Equals(item.TypeArguments[0], handler.Value)
        );
        if (typed is null)
        {
            return
                contract is not null
                && (
                    contract.ConstructorArguments.Length == 0
                    || contract.ConstructorArguments[0]
                        is { Kind: TypedConstantKind.Array, IsNull: false, Values.IsEmpty: true })
                ? []
                : null;
        }

        var error = typed.TypeArguments[1];
        if (error.IsDefinition(symbols.Failure))
        {
            return null;
        }

        // Older Roslyn hosts expose union cases as single-argument constructors. A generated Error union keeps its
        // constructors private and lists its cases as the factories of its nested IUnionMembers interface.
#pragma warning disable RSEXPERIMENTAL006 // Union case metadata is needed on the older Roslyn analyzer target.
        var cases = error is INamedTypeSymbol { IsUnion: true } union
#pragma warning restore RSEXPERIMENTAL006
            ? union.GetTypeMembers("IUnionMembers").FirstOrDefault() is { } members
                ? members
                    .GetMembers("Create")
                    .OfType<IMethodSymbol>()
                    .Select(static factory => factory.Parameters[0].Type)
                : union
                    .InstanceConstructors.Where(static constructor => constructor.Parameters.Length == 1)
                    .Select(static constructor => constructor.Parameters[0].Type)
            : [error];
        return cases
            .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default)
            .Select(item => ErrorTypeInfo.From(item, model.Compilation))
            .ToArray();
    }

    public static ErrorPatternInfo ReadPattern(
        SwitchExpressionArmSyntax arm,
        SemanticModel model,
        CancellationToken cancellationToken,
        MethodTypeArguments? typeArguments = null,
        bool allowOpen = false)
    {
        var types = new List<ErrorTypeInfo>();
        var partialTypes = new List<ErrorTypeInfo>();
        var all = false;
        var unclassified = false;
        Read(arm.Pattern);
        return new(all, arm.WhenClause is not null, new(types), new(partialTypes), unclassified);

        void Read(PatternSyntax pattern)
        {
            switch (pattern)
            {
                case ParenthesizedPatternSyntax enclosed:
                    Read(enclosed.Pattern);
                    return;
                case BinaryPatternSyntax binary when binary.IsKind(SyntaxKind.OrPattern):
                    Read(binary.Left);
                    Read(binary.Right);
                    return;
                case VarPatternSyntax
                or DiscardPatternSyntax
                or RecursivePatternSyntax
                {
                    Type: null,
                    PositionalPatternClause: null,
                    PropertyPatternClause.Subpatterns.Count: 0
                }
                or UnaryPatternSyntax
                {
                    Pattern: ConstantPatternSyntax { Expression.RawKind: (int)SyntaxKind.NullLiteralExpression }
                }:
                    all = true;
                    return;
            }

            var type = pattern switch
            {
                TypePatternSyntax typed => model.GetTypeInfo(typed.Type, cancellationToken).Type,
                DeclarationPatternSyntax declared => model.GetTypeInfo(declared.Type, cancellationToken).Type,
                RecursivePatternSyntax { Type: { } recursive } => model.GetTypeInfo(recursive, cancellationToken).Type,
                ConstantPatternSyntax constant => model
                    .GetSymbolInfo(constant.Expression, cancellationToken)
                    .Symbol switch
                {
                    ITypeSymbol symbol => symbol,
                    IAliasSymbol { Target: ITypeSymbol target } => target,
                    _ => null
                },
                _ => null
            };
            if (type is not null && typeArguments is not null)
            {
                type = typeArguments.Apply(type);
            }
            var partial =
                pattern
                is RecursivePatternSyntax { PositionalPatternClause: not null }
                    or RecursivePatternSyntax { PropertyPatternClause.Subpatterns.Count: > 0 };
            if (!partial && type?.SpecialType == SpecialType.System_Object)
            {
                all = true;
            }
            else if (type is not null
                && type.TypeKind != TypeKind.Error
                && (allowOpen || !SymbolExtensions.HasOpenType(type)))
            {
                (partial ? partialTypes : types).Add(ErrorTypeInfo.From(type, model.Compilation));
            }
            else
            {
                unclassified = true;
            }
        }
    }

    private static ExpressionSyntax Outermost(ExpressionSyntax expression)
    {
        while (expression.Parent is ParenthesizedExpressionSyntax parentheses)
        {
            expression = parentheses;
        }
        return expression;
    }

    private sealed record Handler(
        ExpressionSyntax Source,
        LambdaExpressionSyntax Lambda,
        IParameterSymbol Parameter,
        ITypeSymbol Value,
        IAssemblySymbol Framework,
        string Name)
    {
        public bool Map => Name == "MapError";
    }
}
