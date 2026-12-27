using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks final operation, factory, answer, condition, value and per-site error bindings against the plan.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FactoryBindingAnalyzer : DiagnosticAnalyzer
{
    private const string QualifyTarget = "Qualify the intended target.";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [Errors.UnexpectedOperation, Errors.UnknownErrorType, Errors.UnknownStep];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.StepMarker is { } marker)
            {
                start.RegisterSyntaxNodeAction(
                    context => AnalyzeMethod(context, symbols, marker),
                    SyntaxKind.MethodDeclaration);
            }
        });
    }

    private static void AnalyzeMethod(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker)
    {
        if (StepExecution.FindMethod(context, marker) is not { } method)
        {
            return;
        }

        var syntax = (MethodDeclarationSyntax)context.Node;
        if (StepExecution.IsComposition(context, method, symbols))
        {
            CheckComposition(context, syntax, symbols, marker, method.ContainingType);
        }
        else if (StepExecution.FindLeafContract(method, symbols) is { } contract)
        {
            CheckLeafBindings(context, syntax, contract, symbols);
        }
    }

    private static void CheckLeafBindings(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        AttributeData contract,
        KnownTypeSymbols symbols)
    {
        var errors = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var expected = ErrorNames(
            contract.ConstructorArguments[0].Values.Select(static item => item.Value).OfType<ITypeSymbol>());
        var canCompare = true;
        foreach (var outcome in BoundLeafOutcomes.Read(context, contract, symbols))
        {
            switch (outcome.Kind)
            {
                case BoundLeafOutcomes.OutcomeKind.Valid:
                    if (outcome.Method is { Name: "Error" } method)
                    {
                        errors.Add(method.TypeArguments[0]);
                    }
                    break;
                case BoundLeafOutcomes.OutcomeKind.Foreign:
                    if (outcome is { Expression: InvocationExpressionSyntax call, Method: { } target })
                    {
                        ReportUnexpected(
                            context,
                            call.Expression.GetLocation(),
                            call.ToString(),
                            target.ToDisplayString(),
                            $"Foam.Flow.{target.Name}");
                    }
                    canCompare = false;
                    break;
                case BoundLeafOutcomes.OutcomeKind.NonConcreteError:
                    context.ReportDiagnostic(
                        ErrorTypeDiagnostic
                            .At(
                                outcome.Expression.GetLocation(),
                                StepName(context),
                                outcome.Expression.ToString(),
                                outcome.Method?.TypeArguments[0].ToDisplayString(),
                                expected)
                            .BuildDiagnostic());
                    canCompare = false;
                    break;
                default:
                    canCompare = false;
                    break;
            }
        }
        if (canCompare && !MatchesRuntimeErrors(errors, contract.ConstructorArguments[0]))
        {
            context.ReportDiagnostic(
                ErrorTypeDiagnostic
                    .At(
                        syntax.Identifier.GetLocation(),
                        StepName(context),
                        syntax.Identifier.Text,
                        ErrorNames(errors),
                        expected)
                    .Guide("Use an explicit concrete error type at the failure that changes the declared error set.")
                    .BuildDiagnostic());
        }
    }

    private static string ErrorNames(IEnumerable<ITypeSymbol> errors)
    {
        var names = string.Join(
            ", ",
            errors.Select(static item => item.ToDisplayString()).OrderBy(static item => item, StringComparer.Ordinal));
        return names.Length == 0 ? "none" : names;
    }

    private static string StepName(SyntaxNodeAnalysisContext context)
        => ((IMethodSymbol)context.ContainingSymbol!).ContainingType.TypeName();

    private static void ReportUnexpected(
        SyntaxNodeAnalysisContext context,
        Location location,
        string call,
        string actual,
        string expected)
        => ReportMismatch(context, location, call, $"C# selects '{actual}', not '{expected}'.", QualifyTarget);

    private static void ReportMismatch(
        SyntaxNodeAnalysisContext context,
        Location location,
        string call,
        string found,
        string guide)
        => context.ReportDiagnostic(
            FoamDiagnosticBuilder
                .Create(Errors.UnexpectedOperation, location)
                .Step(StepName(context))
                .What($"'{call}' in '{StepName(context)}' binds to the wrong operation.")
                .Found(found)
                .Guide(guide)
                .BuildDiagnostic());

    private static bool MatchesRuntimeErrors(HashSet<ITypeSymbol> errors, TypedConstant emittedErrors)
    {
        var emitted = emittedErrors.Values.Select(static tag => tag.Value).OfType<ITypeSymbol>();
        if (errors.SetEquals(emitted))
        {
            return true;
        }

        // Roslyn can distinguish different annotations on the same CLR tag.
        var tags = emitted.ToArray();
        return errors.All(error => tags.Any(tag => SymbolExtensions.HaveSameRuntimeErrorType(error, tag)))
            && tags.All(tag => errors.Any(error => SymbolExtensions.HaveSameRuntimeErrorType(tag, error)));
    }

    private static void CheckComposition(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol marker,
        INamedTypeSymbol owner)
    {
        var foam = marker.ContainingAssembly;
        var factories = new CompositionFactoryCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var errors = new CompositionErrorCheck(
            context.SemanticModel,
            syntax,
            owner,
            symbols,
            context.CancellationToken);
        var checks = new BindingChecks(marker, factories, errors, symbols);
        var diagnostics = new List<Diagnostic>();
        CheckValues(context, syntax, owner, factories);
        var changedConditions = CheckAnswers(context, syntax, symbols, owner, factories);
        CheckConditions(context, syntax, factories, changedConditions);
        foreach (var node in syntax.DescendantNodes())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case SelectClauseSyntax select:
                    CheckQueryMethod(
                        context,
                        select.SelectKeyword,
                        context.SemanticModel.GetSymbolInfo(select, context.CancellationToken),
                        foam,
                        symbols);
                    break;
                case QueryClauseSyntax clause:
                    var queryInfo = context.SemanticModel.GetQueryClauseInfo(clause, context.CancellationToken);
                    var keyword = clause.GetFirstToken();
                    CheckQueryMethod(context, keyword, queryInfo.OperationInfo, foam, symbols);
                    if (clause is FromClauseSyntax { Type: not null })
                    {
                        CheckQueryMethod(context, keyword, queryInfo.CastInfo, foam, symbols);
                    }
                    break;
                case InvocationExpressionSyntax call when !CheckFactory(context, call, factories):
                    CheckInvocation(context, call, checks, diagnostics);
                    break;
            }
        }
    }

    // The plan took the proof from the method that C# selected before the generated code existed. Returns the
    // conditions that it reports.
    private static HashSet<SyntaxNode> CheckAnswers(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        KnownTypeSymbols symbols,
        INamedTypeSymbol owner,
        CompositionFactoryCheck factories)
    {
        var counted = CountedAnswerInfo.Read(owner, factories.PlanTree).ToArray();
        var changed = new HashSet<SyntaxNode>();
        foreach (var test in counted.Select(static answer => answer.Test).Distinct())
        {
            if (Find(test) is { } answer
                && FindForeignOperator(context, answer) is var (condition, sign, type)
                && !factories.HasCompilerErrorBefore(condition)
                && !factories.HasChangedValueBefore(condition)
                && changed.Add(condition))
            {
                ReportMismatch(
                    context,
                    condition.GetLocation(),
                    condition.ToString(),
                    $"C# selects the '{sign}' of '{type?.ToDisplayString() ?? "an unknown type"}', but Foam read it as "
                        + "the one of 'bool' before the generated code existed. The condition can therefore ignore the "
                        + $"answer of '{answer}'.",
                    RecommendBool(context.Compilation, type));
            }
        }
        var values = new ValueExpressionInspector(
            context.SemanticModel,
            symbols,
            syntax.SpanStart,
            static _ => false,
            context.CancellationToken);
        foreach (
            var answers in counted
                .Select(static answer => answer.Call)
                .OfType<AnswerCallInfo>()
                .GroupBy(static call => call.Call))
        {
            if (Find(answers.Key) is not InvocationExpressionSyntax call)
            {
                continue;
            }

            var bound = context.SemanticModel.GetOperation(call, context.CancellationToken) as IInvocationOperation;
            var proofs =
                bound is null ? [] : AnswerProofInspector.ReadCall(bound, symbols, context.Compilation).ToArray();
            var lost = answers.FirstOrDefault(answer =>
                !proofs.Any(proof => proof.Fact == answer.Fact && IsSameValue(proof.Value, Find(answer.Value)))
            );
            if (lost is null
                || factories.HasCompilerErrorBefore(call)
                || factories.HasChangedValueBefore(call))
            {
                continue;
            }

            var selected = bound is null
                ? "no operation"
                : (bound.TargetMethod.ReducedFrom ?? bound.TargetMethod).ToDisplayString();
            var value = syntax.SyntaxTree.GetText(context.CancellationToken).ToString(Locate(lost.Value));
            ReportMismatch(
                context,
                call.Expression.GetLocation(),
                call.ToString(),
                $"C# selects '{selected}', whose answer does not prove '{PlanAnalysisState.DisplayType(lost.Fact)}' "
                    + $"on '{value}'. Before the generated code existed, C# selected another method.",
                "Cast the arguments to the input types of the method that declares 'Proves', or call it through its "
                    + "class.");
        }
        return changed;

        // The final method can prove the fact on another argument that passes the same variable.
        bool IsSameValue(SyntaxNode passed, SyntaxNode? value)
        {
            var expression = passed is ArgumentSyntax argument ? argument.Expression : passed as ExpressionSyntax;
            while (expression is not null
                && ValueExpressionInspector.UnwrapRead(expression) is CastExpressionSyntax cast)
            {
                expression = cast.Expression;
            }
            return expression is not null
                && value is ExpressionSyntax counted
                && values.FindReference(counted) is { } reference
                && values.FindReference(expression) == reference;
        }

        TextSpan Locate(TextSpan span) => new(syntax.SpanStart + span.Start, span.Length);

        // An editor can still have the plan of an older text.
        SyntaxNode? Find(TextSpan span)
            => syntax.Span.Contains(Locate(span)) ? syntax.FindNode(Locate(span), getInnermostNodeForTie: true) : null;
    }

    // Finds the first operator between an answer and its condition that is not the one of 'bool'. Another type can give
    // '&&', '||' and '!' any meaning.
    private static (ExpressionSyntax Condition, string Sign, ITypeSymbol? Type)? FindForeignOperator(
        SyntaxNodeAnalysisContext context,
        SyntaxNode answer)
    {
        for (var node = answer.Parent; ; node = node.Parent)
        {
            SyntaxToken sign;
            switch (node)
            {
                case ParenthesizedExpressionSyntax:
                    continue;
                case PrefixUnaryExpressionSyntax not when not.IsKind(SyntaxKind.LogicalNotExpression):
                    sign = not.OperatorToken;
                    break;
                case BinaryExpressionSyntax both
                    when both.IsKind(SyntaxKind.LogicalAndExpression) || both.IsKind(SyntaxKind.LogicalOrExpression):
                    sign = both.OperatorToken;
                    break;
                default:
                    return null;
            }

            var operation = context.SemanticModel.GetOperation(node, context.CancellationToken);
            var method = operation switch
            {
                IUnaryOperation unary => unary.OperatorMethod,
                IBinaryOperation binary => binary.OperatorMethod,
                _ => null
            };
            if (method is not null || operation?.Type?.SpecialType != SpecialType.System_Boolean)
            {
                // An extension block declares its operators for the type of its parameter.
                var type = method?.ContainingType is { ExtensionParameter.Type: { } extended }
                    ? extended
                    : method?.ContainingType ?? operation?.Type;
                return ((ExpressionSyntax)node, sign.Text, type);
            }
        }
    }

    private static void CheckConditions(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        CompositionFactoryCheck factories,
        HashSet<SyntaxNode> reported)
    {
        foreach (
            var (condition, type) in CompositionConditionCheck.FindRejected(
                context.SemanticModel,
                syntax,
                factories.PlanTree,
                context.CancellationToken))
        {
            if (!reported.Any(node => condition.Span.Contains(node.Span))
                && !factories.HasCompilerErrorBefore(condition)
                && !factories.HasChangedValueBefore(condition))
            {
                ReportMismatch(
                    context,
                    condition.GetLocation(),
                    condition.ToString(),
                    $"The condition has the type '{type.ToDisplayString()}', but Foam read it as 'bool' before the "
                        + "generated code existed.",
                    RecommendBool(context.Compilation, type));
            }
        }
    }

    // C# also tests a type that has only the operator true.
    private static string RecommendBool(Compilation compilation, ITypeSymbol? type)
        => type is null
        || compilation.ClassifyConversion(type, compilation.GetSpecialType(SpecialType.System_Boolean)).Exists
            ? "Cast the operands to 'bool'."
            : $"'{type.ToDisplayString()}' has no conversion to 'bool', so write '(x ? true : false)' for an operand "
                + "'x' of that type.";

    private static void CheckValues(
        SyntaxNodeAnalysisContext context,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        CompositionFactoryCheck factories)
    {
        foreach (
            var (value, type, planType) in CompositionValueCheck.FindChanged(
                context.SemanticModel,
                syntax,
                owner,
                factories.PlanTree,
                context.CancellationToken))
        {
            if (factories.HasCompilerErrorBefore(value))
            {
                continue;
            }

            if (type.IsRefLikeType)
            {
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.UnexpectedOperation, value.GetLocation())
                        .Step(StepName(context))
                        .What($"'{StepName(context)}' cannot compose the branch that reads '{value}'.")
                        .Found(
                            $"'{value}' has the type '{type.ToDisplayString()}'. Foam did not see this ref struct "
                                + "before the generated code existed, and a branch cannot take one.")
                        .Guide("Compute what the branch needs with 'Map' first, and cast the result to its type.")
                        .BuildDiagnostic());
                continue;
            }

            factories.AddChangedValue(value);
            var isVariable = value is SingleVariableDesignationSyntax;
            // C# annotates the type of a variable that 'var' declares, and a pattern cannot declare that annotation.
            var typeName = type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString();
            var planTypeName = planType.ToDisplayString();
            ReportMismatch(
                context,
                value.GetLocation(),
                value.ToString(),
                $"The {(isVariable ? "variable" : "value")} has the type '{typeName}', but Foam read it as "
                    + $"'{planTypeName}' before the generated code existed.",
                isVariable
                    ? RecommendVariableCast(type, typeName, planTypeName)
                    : RecommendValueCast(context.Compilation, type, planType));
        }
    }

    // A pattern cannot declare a variable as 'dynamic'.
    private static string RecommendVariableCast(ITypeSymbol type, string typeName, string planTypeName)
        => type.TypeKind == TypeKind.Dynamic
            ? $"Cast the value that the variable reads to '{planTypeName}'."
            : $"Cast the value that the variable reads to '{typeName}', or declare the variable as '{typeName}'.";

    private static string RecommendValueCast(Compilation compilation, ITypeSymbol type, ITypeSymbol planType)
    {
        // A plan cannot pass a 'dynamic' value on.
        if (type.TypeKind == TypeKind.Dynamic)
        {
            return $"Cast the value to '{planType.ToDisplayString()}'.";
        }

        var conversion = compilation.ClassifyConversion(type, planType);
        if (!conversion.Exists
            && planType.SpecialType == SpecialType.System_Boolean
            && IsTestable(type))
        {
            return RecommendBool(compilation, type);
        }

        // C# also allows a cast between reference types that fails at run time.
        return $"Cast the value to '{type.ToDisplayString()}', or "
            + (
                conversion.Exists && (conversion.IsImplicit || !conversion.IsReference)
                    ? $"to '{planType.ToDisplayString()}' to keep the type that Foam read."
                    : "cast the operand that changed.");

        static bool IsTestable(ITypeSymbol type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (!current.GetMembers(WellKnownMemberNames.TrueOperatorName).IsEmpty)
                {
                    return true;
                }
            }
            return false;
        }
    }

    private static void ReportErrorBindings(SyntaxNodeAnalysisContext context, List<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            context.ReportDiagnostic(diagnostic);
        }
        diagnostics.Clear();
    }

    private static bool CheckFactory(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        CompositionFactoryCheck factories)
    {
        if (!factories.HasMismatch(expression))
        {
            return false;
        }
        if (factories.HasChangedValueBefore(expression))
        {
            return true;
        }

        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        var actual = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken).Symbol;
        if (actual is null && factories.HasCompilerErrorBefore(expression))
        {
            // The C# error is enough, unless a step that fits is only out of sight.
            if (expression is InvocationExpressionSyntax rejected
                && UnknownStepSuggestions
                    .For(
                        context.Compilation,
                        KnownTypeSymbols.GetOrCreate(context.Compilation),
                        context.CancellationToken)
                    .FindImport(
                        context.SemanticModel,
                        rejected,
                        ((IMethodSymbol)context.ContainingSymbol!).ContainingType,
                        context.CancellationToken)
                    is { } diagnostic)
            {
                context.ReportDiagnostic(diagnostic);
            }
            return true;
        }

        var expected = factories.ExpectedTarget(expression);
        var actualName = actual?.ToDisplayString() ?? "no operation";
        var expectedName = expected?.ToDisplayString() ?? "the factory construction used in the plan";
        if (actual is not null
            && expected is not null
            && actualName == expectedName
            && FindExpectedFactory(context.Compilation, expected) is { } factory)
        {
            var format = SymbolDisplayFormat
                .FullyQualifiedFormat.WithMemberOptions(
                    SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters)
                .WithParameterOptions(
                    SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut);
            actualName = actual.ToDisplayString(format);
            var selected = actual is ITypeSymbol ? $"the type '{actualName}'" : $"'{actualName}'";
            ReportMismatch(
                context,
                target.GetLocation(),
                expression.ToString(),
                $"C# selects {selected}, not the Foam factory '{factory.ToDisplayString(format)}'.",
                QualifyTarget);
        }
        else if (expression is InvocationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } planned
            && actual is IMethodSymbol { ReducedFrom: null } other
            && expected is not null
            && other.Name == expected.Name
            && !SymbolEqualityComparer.Default.Equals(other.ReturnType.OriginalDefinition, expected.OriginalDefinition)
            && CompositionFactoryCheck.IsFactory(
                other,
                context.Compilation,
                KnownTypeSymbols.GetOrCreate(context.Compilation)))
        {
            ReportMismatch(
                context,
                target.GetLocation(),
                expression.ToString(),
                $"C# selects '{actualName}', not '{expectedName}'.",
                RecommendCast(planned, other, FindExpectedFactory(context.Compilation, expected)));
        }
        else
        {
            ReportUnexpected(context, target.GetLocation(), expression.ToString(), actualName, expectedName);
        }

        return true;
    }

    // Foam chose before it could see the type of an argument, so C# found another step that fits better.
    private static string RecommendCast(InvocationExpressionSyntax call, IMethodSymbol selected, IMethodSymbol? planned)
    {
        var changed = call
            .ArgumentList.Arguments.Where(
                (argument, index) =>
                    planned is not null
                    && !SymbolEqualityComparer.Default.Equals(
                        FindParameterType(selected, argument, index),
                        FindParameterType(planned, argument, index)))
            .ToArray();
        return changed.Length == 1
            ? $"Foam cannot see the type of '{changed[0].Expression}' while it generates code. "
                + "Cast the argument to its type."
            : "Foam cannot see the type of at least one argument while it generates code. "
                + "Cast the arguments to their types.";
    }

    private static ITypeSymbol? FindParameterType(IMethodSymbol method, ArgumentSyntax argument, int index)
        => argument.NameColon is { Name.Identifier.ValueText: var name }
            ? method.Parameters.FirstOrDefault(parameter => parameter.Name == name)?.Type
            : method.Parameters.ElementAtOrDefault(index)?.Type;

    private static IMethodSymbol? FindExpectedFactory(Compilation compilation, ITypeSymbol expected)
    {
        if (expected is not INamedTypeSymbol step)
        {
            return null;
        }

        // The witness records the result type. Name a factory only when that type identifies one.
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        IMethodSymbol? match = null;
        foreach (var container in step.ContainingNamespace.GetTypeMembers("Steps", 0))
        {
            foreach (var member in container.GetMembers(step.Name))
            {
                if (member is not IMethodSymbol method
                    || method.Arity != step.Arity
                    || !CompositionFactoryCheck.IsFactory(method, compilation, symbols))
                {
                    continue;
                }

                var candidate = method.Arity == 0 ? method : method.Construct(step.TypeArguments.ToArray());
                if (SymbolEqualityComparer.Default.Equals(candidate.ReturnType, step))
                {
                    if (match is not null)
                    {
                        return null;
                    }

                    match = candidate;
                }
            }
        }

        return match;
    }

    private static void CheckInvocation(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax call,
        BindingChecks checks,
        List<Diagnostic> diagnostics)
    {
        var (marker, factories, errors, symbols) = checks;
        var method = context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol as IMethodSymbol;
        errors.CheckInvocation(call, method, marker.ContainingAssembly, diagnostics);
        ReportErrorBindings(context, diagnostics);
        if (method is null
            || CompositionOperations.IsHiddenExecution(context, call, method, marker, symbols))
        {
            return;
        }
        var name = method.Name;
        if (CompositionOperations.IsUnexpectedInvocation(context, call, method, marker, symbols))
        {
            if (CompositionOperations.IsAssumption(method, symbols, context.CancellationToken))
            {
                var suffix =
                    call.Expression is MemberAccessExpressionSyntax access
                    && (!method.IsStatic || method.ReducedFrom is not null)
                        ? $".{access.Name}{call.ArgumentList}"
                        : call.ToString();
                context.ReportDiagnostic(
                    FoamDiagnosticBuilder
                        .Create(Errors.UnexpectedOperation, call.Expression.GetLocation())
                        .Step(StepName(context))
                        .What($"'{call}' in '{StepName(context)}' assumes a condition inside of a composition.")
                        .Found("'Assume' works only in a test, outside of a composition.")
                        .Guide($"Remove '{suffix}'.")
                        .BuildDiagnostic());
                return;
            }

            ReportUnexpected(
                context,
                call.Expression.GetLocation(),
                call.ToString(),
                method.ToDisplayString(),
                FindHiddenStep(context, call.Expression, symbols) ?? $"Foam operation {name}");
            return;
        }
        if (CompositionOperations.IsFactory(method, symbols) || !CompositionOperations.IsFramework(method, marker))
        {
            return;
        }
        var args = call.ArgumentList.Arguments;
        if (CompositionOperationTable.Has(name, CompositionOperationFlags.Continuation)
            && args.Count == 1)
        {
            CheckMethodGroup(context, args[0].Expression, factories, symbols);
        }
    }

    private static void CheckQueryMethod(
        SyntaxNodeAnalysisContext context,
        SyntaxToken keyword,
        SymbolInfo info,
        IAssemblySymbol foam,
        KnownTypeSymbols symbols)
    {
        if (info.Symbol is IMethodSymbol method
            && !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, foam)
            && (
                CompositionOperations.IsComputation(method.ReceiverType, symbols)
                || CompositionOperations.IsComputation(method.ReturnType, symbols)))
        {
            ReportUnexpected(
                context,
                keyword.GetLocation(),
                keyword.Parent?.ToString() ?? keyword.Text,
                method.ToDisplayString(),
                $"Foam query operation {method.Name}");
        }
    }

    private static void CheckMethodGroup(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax expression,
        CompositionFactoryCheck factories,
        KnownTypeSymbols symbols)
    {
        expression = SymbolExtensions.Unwrap(expression);
        if (expression is not (SimpleNameSyntax or MemberAccessExpressionSyntax)
            || CheckFactory(context, expression, factories))
        {
            return;
        }

        var method = context.SemanticModel.GetSymbolInfo(expression, context.CancellationToken).Symbol as IMethodSymbol;
        if (method is not null
            && !CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols)
            && CompositionOperations.IsComputation(method.ReturnType, symbols))
        {
            ReportUnexpected(
                context,
                expression.GetLocation(),
                expression.ToString(),
                method.ToDisplayString(),
                FindHiddenStep(context, expression, symbols) ?? $"the declared Foam factory for {method.Name}");
        }
    }

    // A rejected composition has no plan that names the step, but its factory is still imported under the written name.
    private static string? FindHiddenStep(
        SyntaxNodeAnalysisContext context,
        ExpressionSyntax target,
        KnownTypeSymbols symbols)
        => target is SimpleNameSyntax { Identifier.ValueText: var name }
            ? context
                .SemanticModel.GetImportScopes(target.SpanStart, context.CancellationToken)
                .SelectMany(static scope => scope.Imports)
                .Select(static import => import.NamespaceOrType)
                .OfType<INamedTypeSymbol>()
                .SelectMany(type => type.GetMembers(name))
                .OfType<IMethodSymbol>()
                .FirstOrDefault(method => CompositionFactoryCheck.IsFactory(method, context.Compilation, symbols))
                ?.ReturnType.ToDisplayString()
            : null;

    private readonly record struct BindingChecks(
        INamedTypeSymbol Marker,
        CompositionFactoryCheck Factories,
        CompositionErrorCheck Errors,
        KnownTypeSymbols Symbols);
}
