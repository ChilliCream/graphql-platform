using Foam.Analyzers.Analysis;
using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Analysis.ValueExpressionInspector;
using static Foam.Analyzers.AnalyzerResources;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Normalizes the authoring forms before local generated factories exist in the compilation.
/// </summary>
internal sealed partial class PlanInspector(
    InspectionContext context,
    FactoryUsingResolver usingResolver,
    OverloadBinder overloads,
    PrivateCompositions? privateCompositions = null) : ISyntaxInspector
{
    private SemanticModel Model => context.SemanticModel;
    private KnownTypeSymbols Symbols => context.Symbols;
    private CancellationToken CancellationToken => context.CancellationToken;
    private INamedTypeSymbol Owner => context.Type;
    private readonly ImportedStepContracts _imports = ImportedStepContracts.For(context.SemanticModel.Compilation);
    private readonly FactoryNameResolver _factories = new(
        context.SemanticModel,
        context.Type,
        usingResolver,
        context.Symbols,
        context.CancellationToken);
    private ValueExpressionInspector _values;
    private ExtensionCallResolver? _extensions;
    private int _depth;
    private int _calls;
    private bool _hasUnresolvedForEach;
    private bool _hasUnresolvedValues;
    private bool _hasAnswerCalls;
    private bool _testsAnswers;
    private List<ClosedAnswerInfo>? _closedAnswers;
    private int _methodStart;

    public bool TryHandle(
        KnownTypeSymbols symbols,
        SyntaxNode node,
        SemanticModel model,
        CancellationToken cancellationToken,
        out SyntaxInfo? info)
    {
        if (node is not MethodDeclarationSyntax method)
        {
            info = null;
            return false;
        }

        _methodStart = method.SpanStart;
        _values = new(model, symbols, _methodStart, IsUncertain, cancellationToken, Owner, context.TypeArguments);
        _factories.ReadDirectives(method);
        var expression =
            method.ExpressionBody?.Expression
            ?? (
                method.Body is { Statements.Count: 1 } block && block.Statements[0] is ReturnStatementSyntax statement
                    ? statement.Expression
                    : null);
        // The emitter reports the unsupported body at its first statement.
        var root = expression is null ? new SequenceOperationInfo(At(method)) : Read(expression);
        var writes = expression is null ? default : ReadWrites(method, expression);
        info = new PlanBodyInfo(context.Site, _factories.BuildImports(), root, _calls)
        {
            Writes = writes,
            ClosedAnswers = _closedAnswers is null ? default : new(_closedAnswers),
            HasUnresolvedForEach = _hasUnresolvedForEach,
            HasUnresolvedValues = _hasUnresolvedValues,
            HasAnswerCalls = _hasAnswerCalls && (_testsAnswers || privateCompositions?.Count > 0)
        };
        return true;
    }

    private PlanOperationInfo Read(ExpressionSyntax expression) => Read(expression, orElseResult: false);

    private PlanOperationInfo Read(ExpressionSyntax expression, bool orElseResult)
    {
        CancellationToken.ThrowIfCancellationRequested();
        if (_depth >= 128)
        {
            return Unsupported(expression, Errors.NestingLimit.Id, "128", Source(expression));
        }
        _depth++;
        var result = ReadCore(SymbolExtensions.Unwrap(expression), orElseResult);
        _depth--;
        return result.TransparentResultSpan is null
            ? result
            : result with { TransparentResultSpan = new(expression.SpanStart - _methodStart, expression.Span.Length) };
    }

    private PlanOperationInfo ReadCore(ExpressionSyntax expression, bool orElseResult)
    {
        var site = At(expression);
        if ((orElseResult ? ReadReturnedError(expression) : FailureBinding(expression)) is { } failure)
        {
            return new FailureReadOperationInfo(site, failure);
        }

        // Keep the suppression when the authored reference is copied into the generated plan.
        if (expression is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
            && SymbolExtensions.Unwrap(suppression.Operand)
                is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax))
        {
            var operation = Read(suppression.Operand, orElseResult);
            return suppression.Operand is ParenthesizedExpressionSyntax
                ? operation with { HasParenthesizedSuppression = true }
                : operation;
        }

        if (RejectPrivateNullOperator(expression) is { } rejectedCall)
        {
            return rejectedCall;
        }
        if (Model.GetTypeInfo(expression, CancellationToken).Type is { } type)
        {
            if (type.TypeKind == TypeKind.Dynamic)
            {
                return Unsupported(expression, Errors.DynamicallyBuiltStep.Id, Source(expression)) with
                {
                    Syntax = new() { Form = PlanForm.DynamicallyBuiltStep }
                };
            }
            var storedRead =
                expression is IdentifierNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax
                || expression.IsKind(SyntaxKind.SuppressNullableWarningExpression);
            if (storedRead && ReadStoredStep(expression, type, resultOnly: false) is { } guarded)
            {
                return guarded;
            }
            if (orElseResult
                && expression is not (SwitchExpressionSyntax or ConditionalExpressionSyntax)
                && type.TypeKind != TypeKind.Error
                && !(expression is ObjectCreationExpressionSyntax && IsSourceStep(type))
                && !HandlerRules.IsOrElseResult(type, value: null, Symbols, Model.Compilation))
            {
                return Unsupported(expression, Errors.ErrorFromOrElse.Id, Source(expression));
            }
            if (storedRead)
            {
                var step = type.IsDefinition(Symbols.Step)
                    ? type as INamedTypeSymbol
                    : type.AllInterfaces.FirstOrDefault(candidate => candidate.IsDefinition(Symbols.Step));
                if (step is not null && !CanNameChild(expression))
                {
                    if (ContainsStepCreation(expression))
                    {
                        return Unsupported(expression);
                    }

                    return new HandwrittenCallOperationInfo(
                        site,
                        _values.FindReference(expression)?.Name,
                        GeneratedTypeNames.For(Model.Compilation).Format(step.TypeArguments[0]))
                    {
                        Syntax = new() { Form = PlanForm.Handwritten },
                        ExpressionOperands = ReadOperands(expression)
                    };
                }
            }
        }
        switch (expression)
        {
            case CastExpressionSyntax cast
                when Model.GetTypeInfo(cast.Type, CancellationToken).Type.IsDefinition(Symbols.Step):
                return Read(cast.Expression);
            case CastExpressionSyntax { Expression: InvocationExpressionSyntax fail } result
                when _failureParameters is { Count: > 0 }
                    && (
                        Model.GetTypeInfo(result.Type, CancellationToken).Type.IsDefinition(Symbols.Result)
                        || result.Type.ToString().StartsWith("Result<", StringComparison.Ordinal))
                    && SymbolExtensions.NameOf(fail.Expression) == "Error"
                    && _factories.IsFlowCall(fail):
                return Read(fail);
            case IdentifierNameSyntax:
            case MemberAccessExpressionSyntax:
                return new VariableOperationInfo(site, _values.FindReference(expression) ?? new(expression.ToString()))
                {
                    ExpressionOperands = ReadOperands(expression)
                };
            case ObjectCreationExpressionSyntax creation:
                return ReadConstructor(creation);
            case InvocationExpressionSyntax call:
                return ReadInvocation(call);
            case ConditionalExpressionSyntax conditional:
                return ReadConditional(conditional, orElseResult ? ReadOrElseResult : null);
            case SwitchExpressionSyntax match:
                return ReadSwitch(match, orElseResult ? ReadOrElseResult : null);
            case QueryExpressionSyntax query:
                return ReadQuery(query);
            default:
                return Unsupported(expression);
        }
    }

    private UnknownOperationInfo? ReadStoredStep(
        ExpressionSyntax expression,
        ITypeSymbol? type,
        bool resultOnly,
        bool inheritedOnly = false)
    {
        if (type is not INamedTypeSymbol concrete
            || _imports.ReadComposedRequirements(concrete, Owner, CancellationToken, inheritedOnly)
                is not { Conditions: { } conditions } requirements
            || resultOnly && !requirements.OnResult
            || !inheritedOnly
                && (IsLetVariable(expression) || CanNameChild(expression) || ContainsStepCreation(expression)))
        {
            return null;
        }

        var rule = requirements.ReportMissingInput ? Errors.MissingInputCondition : Errors.UnexecutedStep;
        var guide = (inheritedOnly, requirements.OnResult, requirements.HasLocalHandwrittenResult) switch
        {
            (_, _, true) => StepRequirement_LocalHandwrittenResultGuide,
            (true, true, false) => PlanAnalysis_AnalyzeUnsupported_GuideGuardedDerivedStepResult,
            (true, false, false) => PlanAnalysis_AnalyzeUnsupported_GuideGuardedDerivedStepValue,
            (false, true, false) => PlanAnalysis_AnalyzeUnsupported_GuideGuardedStepResult,
            _ => PlanAnalysis_AnalyzeUnsupported_GuideGuardedStepValue
        };
        return Unsupported(expression, rule.Id, Source(expression), conditions, guide);
    }

    private bool ContainsStepCreation(ExpressionSyntax expression)
        => expression
            .DescendantNodes()
            .Any(node =>
                node is (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or WithExpressionSyntax)
                && CreatesStep((ExpressionSyntax)node)
            );

    // A step stored by a let clause already reports FOAM205 where it is used as data.
    private bool IsLetVariable(ExpressionSyntax expression)
        => Model.GetSymbolInfo(UnwrapRead(expression), CancellationToken).Symbol is IRangeVariableSymbol variable
        && variable.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(CancellationToken) is LetClauseSyntax
        );

    private bool CanNameChild(ExpressionSyntax expression)
    {
        var symbol = Model.GetSymbolInfo(expression, CancellationToken).Symbol;
        if (symbol is ILocalSymbol)
        {
            return true;
        }
        if (symbol is IPropertySymbol property
            && Owner.InstanceConstructors.Any(constructor =>
                constructor.Parameters.Any(parameter =>
                    parameter.Name == property.Name && parameter.Type.IsDefinition(Symbols.Step)
                )
            ))
        {
            for (var type = Owner; type is not null; type = type.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(property.ContainingType, type))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private PlanOperationInfo ReadConditional(
        ConditionalExpressionSyntax conditional,
        Func<ExpressionSyntax, PlanOperationInfo>? read = null)
    {
        read ??= Read;
        var condition = SymbolExtensions.Unwrap(conditional.Condition);
        var syntax = new PlanSyntaxInfo { Form = PlanForm.Conditional };
        var operands = OperandInspector.ReadConditional(conditional, _methodStart);
        var (tests, nullTests, unresolvedOperands) = ReadTests(condition);
        if (!condition
                .DescendantNodesAndSelf(static node => node is not AnonymousFunctionExpressionSyntax)
                .Any(static node => node is SingleVariableDesignationSyntax))
        {
            return new ChoiceOperationInfo(
                At(conditional),
                new([read(conditional.WhenTrue), read(conditional.WhenFalse)]))
            {
                Tests = tests,
                NullTests = nullTests,
                UnresolvedOperands = unresolvedOperands,
                ConditionalOperands = operands,
                Syntax = syntax
            };
        }

        var bindings = ReadPatternTests(condition, null);
        var whenTrue = CompleteBranch(conditional.WhenTrue, TakenBy(conditional.WhenTrue), read);
        var whenFalse = CompleteBranch(conditional.WhenFalse, TakenBy(conditional.WhenFalse), read);
        return new ChoiceOperationInfo(At(conditional), new([whenTrue, whenFalse]))
        {
            Tests = tests,
            NullTests = nullTests,
            UnresolvedOperands = unresolvedOperands,
            ConditionalOperands = operands,
            ConditionVariables = bindings is null ? default : new(bindings.OfType<ProjectionOperationInfo>()),
            Syntax = syntax
        };

        // A branch takes the condition variables that it reads or writes, and those that anything after the
        // conditional does, because the rest of the composition runs inside the branch. The generated condition
        // reads them where it selects that branch, so the compiler checks their assignment as C# does here.
        // A written one is rejected as a write to a composed value. A name can also belong to another
        // variable of the condition, such as one that a query declares, so match the declarations.
        List<PlanOperationInfo>? TakenBy(ExpressionSyntax branch)
        {
            if (bindings is null)
            {
                return null;
            }

            var names = new HashSet<string>(
                bindings.OfType<ProjectionOperationInfo>().Select(static binding => binding.Binding!),
                StringComparer.Ordinal);
            var used = new HashSet<int>();
            foreach (
                var identifier in conditional
                    .FirstAncestorOrSelf<MethodDeclarationSyntax>()!
                    .DescendantNodes()
                    .OfType<IdentifierNameSyntax>())
            {
                if (names.Contains(identifier.Identifier.ValueText)
                    && (branch.Span.Contains(identifier.Span) || !conditional.Span.Contains(identifier.Span))
                    && VariableReferences.Find(Model, identifier, CancellationToken) is { IsRequired: true } reference)
                {
                    used.Add(reference.Declaration);
                }
            }
            var taken = bindings.Where(binding => used.Contains(binding.Location.Span.Start)).ToList();
            return taken.Count > 0 ? taken : null;
        }
    }

    private (
        EquatableArray<AnswerTestInfo> Tests,
        EquatableArray<NullTestInfo> NullTests,
        EquatableArray<TextSpan> UnresolvedOperands) ReadTests(ExpressionSyntax condition, bool includeAnswers = true)
    {
        List<AnswerTestInfo>? tests = null;
        List<NullTestInfo>? nullTests = null;
        AddTests(condition, branch: true, outcome: true);
        AddTests(condition, branch: false, outcome: false);
        _testsAnswers |= tests is not null;
        if ((tests is null && nullTests is null) || ReadUnresolvedOperands(condition) is not { } operands)
        {
            return default;
        }

        _hasUnresolvedValues |=
            nullTests?.Any(static test => test.Comparison is not null || test.TypeMatch is not null) == true;
        return (tests is null ? default : new(tests), nullTests is null ? default : new(nullTests), operands);

        // When 'a && b' is true, both are true. When 'a || b' is false, both are false. The other outcome does not
        // tell which operand decided it.
        void AddTests(ExpressionSyntax expression, bool branch, bool outcome)
        {
            switch (SymbolExtensions.Unwrap(expression))
            {
                case IdentifierNameSyntax name when includeAnswers && _values.FindReference(name) is { } reference:
                    (tests ??= []).Add(new(reference, RelativeSpan(name), branch, outcome));
                    break;
                case InvocationExpressionSyntax call when includeAnswers && ReadAnswerCall(call) is { } span:
                    (tests ??= []).Add(new(null, span, branch, outcome));
                    break;
                case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                    AddTests(not.Operand, branch, !outcome);
                    break;
                case BinaryExpressionSyntax both
                    when both.IsKind(outcome ? SyntaxKind.LogicalAndExpression : SyntaxKind.LogicalOrExpression):
                    AddTests(both.Left, branch, outcome);
                    AddTests(both.Right, branch, outcome);
                    break;
                case IsPatternExpressionSyntax match:
                    var (matchesNull, type) = SwitchArmInspector.ReadNullMatch(match.Pattern);
                    if (matchesNull == outcome)
                    {
                        AddNullTest(match.Expression, branch, type: type);
                    }
                    break;
                case BinaryExpressionSyntax match
                    when !outcome && match.IsKind(SyntaxKind.IsExpression) && match.Right is TypeSyntax testedType:
                    AddNullTest(match.Left, branch, type: testedType);
                    break;
                case BinaryExpressionSyntax comparison
                    when comparison.IsKind(outcome ? SyntaxKind.EqualsExpression : SyntaxKind.NotEqualsExpression):
                    if (IsNullLiteral(comparison.Right))
                    {
                        AddNullTest(comparison.Left, branch, comparison);
                    }
                    else if (IsNullLiteral(comparison.Left))
                    {
                        AddNullTest(comparison.Right, branch, comparison);
                    }
                    break;
            }
        }

        void AddNullTest(
            ExpressionSyntax expression,
            bool branch,
            BinaryExpressionSyntax? comparison = null,
            TypeSyntax? type = null)
        {
            if (ReadNullSubject(expression) is { } variable)
            {
                (nullTests ??= []).Add(
                    new(
                        variable,
                        branch ? 0 : 1,
                        comparison is null ? null : RelativeSpan(comparison),
                        type is null ? null : (RelativeSpan(expression), RelativeSpan(type))));
            }
        }

        static bool IsNullLiteral(ExpressionSyntax expression)
            => SymbolExtensions.Unwrap(expression).IsKind(SyntaxKind.NullLiteralExpression);
    }

    private ValueReference? ReadNullSubject(ExpressionSyntax expression)
        => _values.FindReference(expression) is { Declaration: not null } variable ? variable : null;

    private TextSpan RelativeSpan(SyntaxNode node) => new(node.SpanStart - _methodStart, node.Span.Length);

    // Reads the call of a method whose answer can prove a fact. C# binds a call that takes the value of a step only
    // after linking, so until then every such call counts.
    private TextSpan? ReadAnswerCall(ExpressionSyntax expression)
    {
        if (SymbolExtensions.Unwrap(expression) is not InvocationExpressionSyntax call)
        {
            return null;
        }

        var span = new TextSpan(call.SpanStart - _methodStart, call.Span.Length);
        var uncertain = AnswerProofInspector.IsUncertainCall(Model, call, CancellationToken, context.TypeArguments);
        if (context.TypeArguments is { } arguments)
        {
            var answerModel = uncertain ? overloads.GetModel(call) : Model;
            var substitution = answerModel is null
                ? null
                : arguments.Rebind(answerModel, call.SpanStart, CancellationToken);
            if (answerModel is not null
                && substitution is not null
                && OperationBinding.Read(answerModel, call, CancellationToken) is IInvocationOperation bound
                && ReadClosedAnswer(bound, answerModel, substitution))
            {
                _hasAnswerCalls = true;
                return span;
            }
        }

        var canProve =
            Model.GetSymbolInfo(call, CancellationToken).Symbol is IMethodSymbol method && !uncertain
                ? AnswerProofInspector.HasProof(method, Symbols, Model.Compilation, Owner)
                : ForEachSourceBinding.ReadsSlot(Model, call, CancellationToken);
        if (!canProve)
        {
            return null;
        }

        _hasUnresolvedValues = true;
        _hasAnswerCalls = true;
        return span;

        bool ReadClosedAnswer(IInvocationOperation bound, SemanticModel answerModel, MethodTypeArguments substitution)
        {
            var owner = answerModel.GetEnclosingSymbol(call.SpanStart, CancellationToken)!.ContainingType!;
            var symbols = KnownTypeSymbols.GetOrCreate(answerModel.Compilation);
            var closed = _closedAnswers ??= [];
            var first = closed.Count;
            foreach (
                var (syntax, fact, scopes, authored) in AnswerProofInspector.ReadCall(
                    bound,
                    symbols,
                    answerModel.Compilation,
                    owner,
                    substitution))
            {
                var value = syntax is ArgumentSyntax argument ? argument.Expression : syntax as ExpressionSyntax;
                while (value is not null && UnwrapRead(value) is CastExpressionSyntax cast)
                {
                    value = cast.Expression;
                }
                if (value is not null && _values.FindReference(value) is { } subject)
                {
                    var read = UnwrapRead(value).Span;
                    closed.Add(
                        new(new(span, new(read.Start - _methodStart, read.Length), authored), subject, fact, scopes));
                }
            }
            return closed.Count != first;
        }
    }

    // A type that declares '&' or '|', 'true' and a conversion from bool can take over '&&' and '||', and its 'true'
    // can mean anything. Returns null when an operand is not a bool, and otherwise the operands whose types only the
    // plan knows.
    private EquatableArray<TextSpan>? ReadUnresolvedOperands(ExpressionSyntax condition)
    {
        var operands = condition.DescendantNodesAndSelf(IsLogical).Where(static node => !IsLogical(node)).ToList();
        if (operands.Count == 1)
        {
            return default(EquatableArray<TextSpan>);
        }

        var unresolved = new List<TextSpan>();
        foreach (var operand in operands.Cast<ExpressionSyntax>())
        {
            var type = Model.GetTypeInfo(operand, CancellationToken).Type;
            if (IsUnbound(type) || IsUncertain(operand))
            {
                if (!ForEachSourceBinding.ReadsSlot(Model, operand, CancellationToken))
                {
                    return null;
                }

                unresolved.Add(new(operand.SpanStart - _methodStart, operand.Span.Length));
            }
            else if (type!.SpecialType != SpecialType.System_Boolean)
            {
                return null;
            }
        }

        _hasUnresolvedValues |= unresolved.Count > 0;
        return new(unresolved);

        static bool IsLogical(SyntaxNode node)
            => node.Kind()
                is SyntaxKind.ParenthesizedExpression
                    or SyntaxKind.LogicalNotExpression
                    or SyntaxKind.LogicalAndExpression
                    or SyntaxKind.LogicalOrExpression;
    }

    private List<PlanOperationInfo>? ReadPatternTests(ExpressionSyntax test, List<PlanOperationInfo>? bindings)
    {
        switch (SymbolExtensions.Unwrap(test))
        {
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression):
                return ReadPatternTests(binary.Right, ReadPatternTests(binary.Left, bindings));
            case IsPatternExpressionSyntax pattern:
                return BindPatterns(
                    pattern.Pattern,
                    pattern.Expression,
                    null,
                    ReadPatternTests(pattern.Expression, bindings)).Bindings;
            default:
                return BindPatterns(test, null, null, bindings).Bindings;
        }
    }

    private PlanOperationInfo ReadSwitch(
        SwitchExpressionSyntax match,
        Func<ExpressionSyntax, PlanOperationInfo>? read = null)
    {
        read ??= Read;
        var selector = Declare(match.SwitchKeyword, "$match", PlanRole.Selector);
        var failure = FailureBinding(match.GoverningExpression);
        var subject = failure is null ? ReadNullSubject(match.GoverningExpression) : null;
        var branches = new List<PlanOperationInfo>(match.Arms.Count);
        List<NullTestInfo>? nullTests = null;
        var hasSelectorBinding = false;
        foreach (var arm in match.Arms)
        {
            if (subject is { } variable)
            {
                var (matchesNull, type) = SwitchArmInspector.ReadNullMatch(arm.Pattern);
                var nextBranch = branches.Count + 1;
                var following = matchesNull == false && arm.WhenClause is null && nextBranch < match.Arms.Count;
                if (matchesNull == true || following)
                {
                    (nullTests ??= []).Add(
                        new(
                            variable,
                            following ? nextBranch : branches.Count,
                            TypeMatch: type is null
                                ? null
                                : (RelativeSpan(match.GoverningExpression), RelativeSpan(type)),
                            IncludesFollowingBranches: following));
                    _hasUnresolvedValues |= type is not null;
                }
            }

            var aliases = failure is null
                ? []
                : HandlerRules.ReadErrorAliases(arm.Pattern, Model, CancellationToken).ToArray();
            foreach (var designation in aliases)
            {
                (_failureAliases ??= []).Add(
                    (
                        designation.Identifier.ValueText,
                        Model.GetDeclaredSymbol(designation, CancellationToken),
                        failure!,
                        designation.Parent is not VarPatternSyntax));
            }

            try
            {
                // A typed alias keeps the pattern bindings: the arm may read the error's data.
                if (aliases is { Length: 1 }
                    && aliases[0] is { Parent: VarPatternSyntax } alias)
                {
                    var unsupported = arm.DescendantNodes()
                        .OfType<IdentifierNameSyntax>()
                        .FirstOrDefault(identifier =>
                            identifier.Identifier.ValueText == alias.Identifier.ValueText
                            && FailureBinding(identifier) == failure
                            && !IsFailurePosition(identifier)
                        );
                    branches.Add(
                        unsupported is null
                            ? CompleteBranch(
                                arm.Expression,
                                arm.WhenClause is { } clause ? ReadPatternTests(clause.Condition, null) : null,
                                read)
                            : Unsupported(
                                unsupported,
                                Errors.DirectErrorValue.Id,
                                Source(unsupported),
                                alias.Identifier.ValueText));
                    continue;
                }

                var (bindings, sharesSelector) = BindPatterns(
                    arm.Pattern,
                    match.GoverningExpression,
                    selector.Reference,
                    null);
                hasSelectorBinding |= sharesSelector;
                if (arm.WhenClause is { } guard)
                {
                    bindings = ReadPatternTests(guard.Condition, bindings);
                }

                branches.Add(CompleteBranch(arm.Expression, bindings, read));
            }
            finally
            {
                _failureAliases?.RemoveRange(_failureAliases.Count - aliases.Length, aliases.Length);
            }
        }

        var patterns = failure is null
            ? default
            : new EquatableArray<ErrorPatternInfo>(match.Arms.Select(ReadErrorPattern));
        var operands = OperandInspector.ReadSwitch(match, failure is not null, _methodStart);
        return new ChoiceOperationInfo(
            At(match),
            new(branches),
            Name: hasSelectorBinding ? _values.FindReference(match.GoverningExpression) : null,
            Binding: hasSelectorBinding ? selector.Name : null,
            Projection: hasSelectorBinding
                ? _values.Read(match.GoverningExpression, mode: TypeRead.InferBinding)
                : null)
        {
            FailureBinding = failure,
            ErrorPatterns = patterns,
            NullTests = nullTests is null ? default : new(nullTests),
            SwitchOperands = operands with
            {
                Tests = SwitchArmInspector.Read(match, operands, _methodStart, Model, CancellationToken)
            },
            NonExhaustiveErrorSwitch =
                failure is not null && !IsExhaustiveErrorSwitch(match, patterns)
                    ? LocationInfo.At(match.SwitchKeyword.GetLocation())
                    : null,
            Syntax = new()
            {
                Form = failure is null ? PlanForm.Switch : PlanForm.ErrorSwitch,
                Locals = hasSelectorBinding ? new([selector]) : default
            }
        };
    }

    private PlanOperationInfo ReadConstructor(ObjectCreationExpressionSyntax creation)
    {
        var created = Model.GetTypeInfo(creation, CancellationToken).Type;
        if (ReadStoredStep(creation, created, resultOnly: false, inheritedOnly: true) is { } guarded)
        {
            return guarded;
        }

        if (created is INamedTypeSymbol type
            && !type.HasAttribute(Symbols.StepAttribute)
            && type.AllInterfaces.FirstOrDefault(item => item.IsDefinition(Symbols.Step)) is { } step)
        {
            var hasContract = type.HasAttribute(Symbols.StepContractAttribute);
            if (hasContract
                && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, Model.Compilation.Assembly))
            {
                (string Reason, string? Factory)? rejection = null;
                if (creation.Initializer is null
                    && overloads.BindOther(creation, CancellationToken) is IMethodSymbol selected
                    && type.InstanceConstructors.FirstOrDefault(candidate =>
                        StepConstructorInspector.IsSameConstructor(candidate, selected)
                    )
                        is { } constructor
                    && _imports.ReadHandwrittenConstructor(
                        constructor,
                        Owner,
                        creation,
                        CancellationToken,
                        out rejection)
                        is { } imported)
                {
                    overloads.MarkRecoveredCall(creation);
                    return ReadCall(
                        creation,
                        type.GetStepIdentity().DisplayName,
                        creation.ArgumentList?.Arguments ?? default,
                        new() { Constructor = imported.Identity, ImportedConstructor = imported });
                }

                return _imports.FindInaccessibleError(type) is { } error
                    ? Unsupported(
                        creation,
                        Errors.TypeCannotBeNamed.Id,
                        TypeNameDiagnostic.Inaccessible,
                        GeneratedTypeNames.For(Model.Compilation).Format(error))
                    : Unsupported(creation) with { HandwrittenConstructorRejection = rejection };
            }

            if (ContainsStepCreation(creation))
            {
                return Unsupported(creation);
            }

            if (hasContract)
            {
                var owner = Owner.GetStepIdentity().DisplayName;
                context.Diagnostics.Add(
                    FoamDiagnosticBuilder
                        .Create(Errors.HandwrittenContractNotUsed, creation.GetLocation())
                        .Step(owner)
                        .BuildWithOptionalFixArgument(type.Name, owner));
            }

            return new HandwrittenCallOperationInfo(
                At(creation),
                type.Name,
                GeneratedTypeNames.For(Model.Compilation).Format(step.TypeArguments[0]))
            {
                Syntax = new() { Form = PlanForm.Handwritten },
                ExpressionOperands = ReadOperands(creation)
            };
        }
        if (StepConstructorInspector.Inspect(
                creation,
                Owner,
                Model,
                Symbols,
                overloads,
                CancellationToken,
                out var actual)
            is not { } binding)
        {
            if (Model.GetTypeInfo(creation.Type, CancellationToken).Type is INamedTypeSymbol targetType
                && targetType.HasAttribute(Symbols.StepAttribute))
            {
                if (creation.Initializer is { } initializer)
                {
                    return Unsupported(
                        creation,
                        Errors.StepObjectInitializer.Id,
                        targetType.ToDisplayString(),
                        Source(initializer),
                        Source(creation));
                }
                var expected = SymbolEqualityComparer.Default.Equals(
                    targetType.ContainingAssembly,
                    Model.Compilation.Assembly)
                    ? StepConstructorInspector.FindSourceConstructor(targetType, CancellationToken)
                    : _imports.ReadPositionalConstructor(targetType, Owner)?.Constructor;
                if (expected is not null
                    && actual is not null
                    && !StepConstructorInspector.IsSameConstructor(expected, actual))
                {
                    return Unsupported(
                        creation,
                        Errors.NonPositionalConstructor.Id,
                        Source(creation),
                        actual.ToDisplayString(),
                        expected.ToDisplayString());
                }
            }
            return Unsupported(creation);
        }

        var constructed = context.Substitute(binding.Type);
        var target = constructed.GetStepIdentity();
        var importedConstructor = binding.Imported;
        if (importedConstructor is not null
            && !SymbolEqualityComparer.IncludeNullability.Equals(constructed, binding.Type))
        {
            if (_imports.ReadPositionalConstructor(constructed, Owner) is not { } match)
            {
                return Unsupported(creation);
            }
            importedConstructor = match.Contract;
        }
        var types = importedConstructor is null
            ? ConstructedCallTypeInspector.Read(Model.Compilation, Symbols, constructed, CancellationToken, Owner)
            : null;
        return ReadCall(
            creation,
            target.DisplayName,
            creation.ArgumentList?.Arguments ?? default,
            new()
            {
                ImportedConstructor = importedConstructor,
                Constructor = target,
                ConstructorTypes = types
            });
    }

    private (List<PlanOperationInfo>? Bindings, bool SharesSelector) BindPatterns(
        SyntaxNode test,
        ExpressionSyntax? matched,
        ValueReference? selector,
        List<PlanOperationInfo>? bindings)
    {
        var sharesSelector = false;
        foreach (
            var binding in test.DescendantNodesAndSelf(static node => node is not AnonymousFunctionExpressionSyntax)
                .OfType<SingleVariableDesignationSyntax>())
        {
            var wholeValue = NamesWholeValue(binding, test) ? matched : null;
            sharesSelector |= wholeValue is not null;
            (bindings ??= []).Add(
                LinkPattern(
                    new ProjectionOperationInfo(
                        Let,
                        At(binding),
                        Name: null,
                        Binding: binding.Identifier.ValueText,
                        Projection: _values.ReadPattern(binding, wholeValue, selector))
                    {
                        ResultCheckSubject = wholeValue is null ? ReadResultCheckSubject(binding) : null,
                        Syntax = new()
                        {
                            NamesPart = NamesPart(binding, test),
                            Locals = new([Declare(binding.Identifier, binding.Identifier.ValueText, PlanRole.Pattern)])
                        }
                    },
                    binding));
        }
        return (bindings, sharesSelector);
    }

    // A pattern variable takes its type from the matched value. One that names a whole variable has the type of that
    // variable, which the plan knows.
    private ProjectionOperationInfo LinkPattern(
        ProjectionOperationInfo projection,
        SingleVariableDesignationSyntax variable)
        => ForEachSourceBinding.FindMatch(variable) is { } match
        && (
            projection.Projection is null
            || projection.Projection.Type is null && _values.FindReference(match.Value) is null)
            ? LinkType(projection, match.Value, variable)
            : projection;

    // A designation under an empty property pattern names the result, also when the pattern is negated.
    private ValueReference? ReadResultCheckSubject(SingleVariableDesignationSyntax designation)
        => ForEachSourceBinding.FindMatch(designation) is { Value: var value, Pattern: var pattern }
        && SwitchArmInspector.ReadNullMatch(pattern) is (not null, null)
            ? ReadNullSubject(value)
            : null;

    // A designation names the whole matched value when it is the pattern itself, or when every pattern around
    // it is parenthesized or combined with 'and'.
    private static bool NamesWholeValue(SingleVariableDesignationSyntax designation, SyntaxNode test)
    {
        var node = designation.Parent;
        while (node != test)
        {
            if (node is null
                || node.Parent
                    is not (ParenthesizedPatternSyntax or BinaryPatternSyntax { RawKind: (int)SyntaxKind.AndPattern }))
            {
                return false;
            }
            node = node.Parent;
        }
        return true;
    }

    // Below 'not', a designation still names the whole value, although NamesWholeValue does not accept it.
    private static bool NamesPart(SingleVariableDesignationSyntax designation, SyntaxNode test)
        => designation
            .Ancestors()
            .TakeWhile(node => node != test.Parent)
            .Any(static node =>
                node is SubpatternSyntax or ListPatternSyntax or ParenthesizedVariableDesignationSyntax
            );

    private PlanOperationInfo CompleteBranch(
        ExpressionSyntax expression,
        List<PlanOperationInfo>? bindings,
        Func<ExpressionSyntax, PlanOperationInfo> read)
    {
        var branch = read(expression);
        if (bindings is null)
        {
            return branch;
        }
        var body = FindOperationSyntax(expression, branch);
        bindings.Add(branch);
        return new SequenceOperationInfo(At(expression), new(bindings))
        {
            Syntax = new()
            {
                Form = PlanForm.Pattern,
                HasSuppressedSelect = HasSuppressedSelect(expression),
                BranchBody = body is null ? null : new TextSpan(body.SpanStart - _methodStart, body.Span.Length)
            }
        };
    }

    // The operation read from an expression can stand for an inner one, for example the operand of a cast.
    // A rejected query body is no expression, and a missing one has none to find.
    private static ExpressionSyntax? FindOperationSyntax(ExpressionSyntax expression, PlanOperationInfo operation)
    {
        var span = operation.Location.Span;
        if (span.IsEmpty)
        {
            return null;
        }

        return expression.Span == span
            ? expression
            : expression
                .FindNode(span, getInnermostNodeForTie: true)
                .AncestorsAndSelf()
                .OfType<ExpressionSyntax>()
                .FirstOrDefault(node => node.Span == span);
    }

    private ProjectionOperationInfo ReadProjection(
        PlanOperationKind kind,
        ExpressionSyntax expression,
        TypeSyntax? target = null,
        SyntaxNode? site = null)
        => LinkType(
            new(
                kind,
                At(site ?? expression),
                _values.FindReference(expression),
                Binding: null,
                _values.Read(expression, target, kind == Ok ? TypeRead.OpenShape : TypeRead.Default)),
            expression);

    private PlanOperationInfo ReadLet(LetClauseSyntax let)
    {
        var binding = let.Identifier.ValueText;
        return LinkType(
            new(
                Let,
                At(let),
                _values.FindReference(let.Expression),
                binding,
                _values.Read(let.Expression, mode: TypeRead.InferBinding))
            {
                ValueOperand = OperandInspector.ReadProjection(let.Expression, _methodStart),
                AnswerCall = ReadAnswerCall(let.Expression),
                Syntax = new()
                {
                    RangeVariable = let.Identifier.Text,
                    Locals = new([Declare(let.Identifier, binding, PlanRole.Let)])
                }
            },
            let.Expression);
    }

    // Reports whether C# can give the value another type once the steps are generated.
    private bool IsUncertain(SyntaxNode value)
        => context.IsGuess(value) || UnboundValues.IsUncertain(Model, value, CancellationToken, isStepKnown: true);

    // A value such as a member of a step's result has no certain type before the plan is linked.
    private ProjectionOperationInfo LinkType(ProjectionOperationInfo projection, ExpressionSyntax expression)
        => projection is { Name: null, Projection: null } ? LinkType(projection, expression, expression) : projection;

    private ProjectionOperationInfo LinkType(
        ProjectionOperationInfo projection,
        ExpressionSyntax expression,
        SyntaxNode source)
    {
        if (!ForEachSourceBinding.ReadsSlot(Model, expression, CancellationToken))
        {
            return projection;
        }

        _hasUnresolvedValues = true;
        return projection with { LinkedSource = new(source.SpanStart - _methodStart, source.Span.Length) };
    }

    private PlanOperationInfo ReadInvocation(InvocationExpressionSyntax call)
    {
        if (ReadResultCall(call) is { } result)
        {
            return result;
        }

        var site = At(call);
        var args = call.ArgumentList.Arguments;
        var name = SymbolExtensions.NameOf(call.Expression);
        if (ReadPrivateCompositionCall(call) is { } composition)
        {
            return composition;
        }
        if (name == "ForEach" && ReadCollectionForEach(call) is { } collectionForEach)
        {
            return collectionForEach;
        }
        if (_factories.HasFactoryQualifier(call, out var factory, overloads))
        {
            if (factory is { CanContainSourceFactory: true }
                && call.Expression is MemberAccessExpressionSyntax memberAccess
                && (
                    UnboundValues.IsRecoveredGroupedCall(Model, memberAccess.Name, CancellationToken)
                    || Model.GetSymbolInfo(call, CancellationToken).Symbol is IMethodSymbol method
                        && !method.HasAttribute(Symbols.StepFactoryAttribute)))
            {
                context.AddGuess(call);
                overloads.MarkRecoveredCall(call);
            }

            return ReadCall(
                call,
                call.Expression.ToString(),
                args,
                new() { FactoryName = factory is null ? null : name, Factory = factory });
        }
        var isOperation = FactoryNameResolver.IsOperationName(name);
        var flowOperation = isOperation && _factories.IsFlowCall(call);
        if (flowOperation
            && call.Expression is SimpleNameSyntax simple
            && HasVisibleFactory(call, simple))
        {
            return ReadCall(
                call,
                call.Expression.ToString(),
                args,
                new()
                {
                    FactoryName = name,
                    HiddenOperation = name,
                    IsRejectedByHidingStep = IsRejectedByHidingStep(call, simple),
                    CanFallBackToFlow = CanFallBackToFlow(call, simple)
                });
        }
        if (flowOperation && ReadFlowCall(call, site, name) is { } flow)
        {
            return flow;
        }
        if (call.Expression is MemberAccessExpressionSyntax member
            && args.Count == 1
            && ReadFluentCall(call, site, name, member) is { } fluent)
        {
            return fluent;
        }

        if (call.Expression is MemberAccessExpressionSyntax extension
            && (
                extension.Expression
                    is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or AliasQualifiedNameSyntax)
                || Model.GetSymbolInfo(extension.Expression, CancellationToken).Symbol is { } receiver
                    && receiver is not (INamedTypeSymbol or INamespaceSymbol)))
        {
            return ReadCall(call, name, args, new() { Receiver = extension.Expression, FactoryName = name });
        }

        var factoryName = call.Expression is SimpleNameSyntax ? name : null;
        var bare = isOperation ? call.Expression as SimpleNameSyntax : null;
        var hiddenByMember = bare is not null && _factories.BindsToMember(bare);
        // A referenced factory is a real candidate next to Flow's, so IsFlowCall rejects the call earlier.
        var hiddenByStep = bare is not null && !hiddenByMember && HasVisibleFactory(call, bare);
        return ReadCall(
            call,
            call.Expression.ToString(),
            args,
            new()
            {
                FactoryName = factoryName,
                HiddenOperation = hiddenByMember || hiddenByStep ? name : null,
                IsHiddenByMember = hiddenByMember,
                CanStepBehindMemberTakeCall = hiddenByMember && CanStepBehindMemberTake(call, bare!),
                IsRejectedByHidingStep = hiddenByStep && IsRejectedByHidingStep(call, bare!),
                CanFallBackToFlow = hiddenByStep && CanFallBackToFlow(call, bare!)
            });
    }

    private bool TakesStep(InvocationExpressionSyntax call)
    {
        var argument = call.ArgumentList.Arguments[0];
        if (FindFactoryArity(call.Expression) == 1
            || argument.NameColon?.Name.Identifier.ValueText == "value")
        {
            return false;
        }

        var method = Model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol;
        return CompositionOperations.IsOkOfStep(method, Symbols)
            || !IsFixedOkValue(SymbolExtensions.Unwrap(argument.Expression))
                && CompositionOperations.IsOkOfStep(overloads.BindInvocation(call, CancellationToken), Symbols);
    }

    private bool IsFixedOkValue(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax
            && expression.Kind() is not (SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression))
        {
            return true;
        }

        if (expression is not (ObjectCreationExpressionSyntax or CastExpressionSyntax or DefaultExpressionSyntax)
            || Model.GetTypeInfo(expression, CancellationToken).Type
                is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } type
            || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return false;
        }

        var runnable = Symbols.Runnable;
        foreach (var contract in type.AllInterfaces)
        {
            if (contract.IsDefinition(runnable))
            {
                return false;
            }
        }

        // A typed operand can gain a runnable interface only from a generated step in its base chain.
        var steps = Symbols.StepAttribute;
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.HasAttribute(steps))
            {
                return false;
            }
        }
        return true;
    }

    private PlanOperationInfo? ReadFlowCall(InvocationExpressionSyntax call, LocationInfo site, string? name)
    {
        var args = call.ArgumentList.Arguments;
        switch (name)
        {
            case "Ok" when args.Count == 1 && TakesStep(call):
                return Read(args[0].Expression) with
                {
                    TransparentResultSpan = new(call.SpanStart - _methodStart, call.Span.Length)
                };
            case "Ok":
                var value =
                    args.Count == 1
                        ? ReadProjection(
                            Ok,
                            args[0].Expression,
                            target: FindTypeArgument(call.Expression, 0),
                            site: call)
                        : new ProjectionOperationInfo(Ok, site, Name: null, Binding: null, _values.ReadUnit());
                return value with { ExpressionOperands = OperandInspector.ReadOk(call, _methodStart) };
            case "Error":
                var explicitError = FindTypeArgument(call.Expression, 0);
                var payload = args.Count == 1 ? args[0].Expression : null;
                var type =
                    explicitError is null && payload is not null && context.IsGuess(payload)
                        ? null
                        : context.Substitute(SymbolExtensions.FindFailureType(Model, call, CancellationToken));
                var error = FindContractErrorName(type);
                return new FailOperationInfo(site, error)
                {
                    ErrorType =
                        error is not null && type is not null ? ErrorTypeInfo.From(type, Model.Compilation) : null,
                    Source = error is null ? Source(call) : null,
                    ObservedErrorType =
                        error is null && (SyntaxNode?)explicitError is { } tag
                            ? Model.GetTypeInfo(tag, CancellationToken).Type?.ToDisplayString()
                        : error is null && payload is not null ? context.ReadType(payload)?.ToDisplayString() : null,
                    ExpressionOperands = ReadOperands(call) with { IsInvocation = true }
                };
            case "Provide" when args.Count == 3:
                return ReadCancellationProvider(site, args);
            case "Provide" when args.Count == 2:
                return ReadProvider(call, site, args);
            case "Using" when args.Count is 2 or 3:
                return ReadUsing(call, site, args);
            case "ForEach" when args.Count == 2:
                return ReadForEach(call, site, args, isParallel: false);
            case "ParallelForEach" when args.Count is 2 or 3:
                return ReadForEach(call, site, args, isParallel: true);
            case "WhenAll" when args.Count is >= 2 and <= 4:
                return ReadWhenAll(call, site, args);
            case "Validate" when args.Count is >= 2 and <= 8:
                return ReadValidate(call, site, args);
            case "When" when args.Count == 2:
                var condition = SymbolExtensions.ArgumentFor(args, 0, "condition");
                var action = SymbolExtensions.ArgumentFor(args, 1, "action");
                var (_, nullTests, unresolvedOperands) = ReadTests(condition, includeAnswers: false);
                return new WhenOperationInfo(site, new([Read(action)]))
                {
                    Syntax = ResourceSyntax(
                        condition.SpanStart < action.SpanStart ? PlanForm.ResourceFirst : PlanForm.ChildFirst),
                    ConditionOperand = OperandInspector.ReadExpression(condition, _methodStart),
                    NullTests = nullTests,
                    UnresolvedOperands = unresolvedOperands
                };
        }
        return null;
    }

    private PlanOperationInfo ReadCancellationProvider(LocationInfo site, SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var handler = SymbolExtensions.ArgumentFor(args, 2, "onCancellation");
        if (SymbolExtensions.Unwrap(handler)
                is not ParenthesizedLambdaExpressionSyntax
                {
                    ParameterList.Parameters.Count: 0,
                    Body: InvocationExpressionSyntax failure
                }
            || SymbolExtensions.NameOf(failure.Expression) != "Error"
            || !_factories.IsFlowCall(failure))
        {
            return Unsupported(handler, Errors.UnsupportedCancellationHandler.Id, Source(handler));
        }
        var token = SymbolExtensions.ArgumentFor(args, 1, "resource");
        var child = SymbolExtensions.ArgumentFor(args, 0, "child");
        var tokenFirst = token.SpanStart < child.SpanStart;
        var protectedChild = Read(child);
        var translation = Read(failure);
        // Lowering copies the handler also when it is not read as a call, for example with a dynamic argument.
        if (translation.ExpressionOperands is null)
        {
            translation = translation with { ExpressionOperands = ReadOperands(failure) with { IsInvocation = true } };
        }
        return new ProvideOperationInfo(
            site,
            Name: null,
            Type: "global::System.Threading.CancellationToken",
            new([protectedChild, translation]))
        {
            Syntax = ResourceSyntax(tokenFirst ? PlanForm.ResourceFirst : PlanForm.ChildFirst),
            ResourceOperand = ReadResourceOperand(args)
        };
    }

    private PlanOperationInfo ReadProvider(
        InvocationExpressionSyntax call,
        LocationInfo site,
        SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var resource = SymbolExtensions.ArgumentFor(args, 1, "resource");
        var suppliedChild = SymbolExtensions.ArgumentFor(args, 0, "child");
        var resourceFirst = resource.SpanStart < suppliedChild.SpanStart;
        var type = FindResourceType(call, resource);
        if (type is not null && _imports.FindConditionNameCollision(type) is { } collision)
        {
            return Unsupported(call) with { ConditionNameCollision = collision.Message };
        }
        return new ProvideOperationInfo(
            site,
            _values.FindReference(resource),
            type is null ? null : GeneratedTypeNames.For(Model.Compilation).Format(type, runtime: true),
            new([Read(suppliedChild)]))
        {
            Syntax = ResourceSyntax(resourceFirst ? PlanForm.ResourceFirst : PlanForm.ChildFirst),
            Source = Source(call),
            ResourceOperand = ReadResourceOperand(args)
        };
    }

    // The argument the plan copies: the one named resource, else the second. ArgumentFor differs
    // from this only in a call C# rejects.
    private OperandInfo ReadResourceOperand(SeparatedSyntaxList<ArgumentSyntax> args)
        => OperandInspector.ReadExpression(
            args.FirstOrDefault(static argument =>
                argument.NameColon?.Name.Identifier.ValueText == "resource"
            )?.Expression
                ?? args[1].Expression,
            _methodStart);

    private PlanOperationInfo ReadUsing(
        InvocationExpressionSyntax call,
        LocationInfo site,
        SeparatedSyntaxList<ArgumentSyntax> args)
    {
        var bodyArgument = SymbolExtensions.ArgumentFor(args, 1, "body");
        if (ReadLambda(bodyArgument) is not { } body)
        {
            return (PlanOperationInfo?)RejectResultMethodGroup(bodyArgument, Errors.UnsupportedUsingCallback)
                ?? Unsupported(call, Errors.UnsupportedUsingCallback.Id, "body", Source(bodyArgument));
        }
        var acquire = Read(SymbolExtensions.ArgumentFor(args, 0, "acquire"));
        var binding = body.Input.Identifier.ValueText;
        if (args.Count == 2)
        {
            return new UsingOperationInfo(site, new([acquire, Read(body.Body)]), binding)
            {
                Syntax = new() { Locals = new([Declare(body.Input.Identifier, binding, PlanRole.Body, 1)]) }
            };
        }
        var releaseArgument = SymbolExtensions.ArgumentFor(args, 2, "release");
        if (ReadLambda(releaseArgument) is not { } release)
        {
            return (PlanOperationInfo?)RejectResultMethodGroup(releaseArgument, Errors.UnsupportedUsingCallback)
                ?? Unsupported(call, Errors.UnsupportedUsingCallback.Id, "release", Source(releaseArgument));
        }
        return new UsingOperationInfo(
            site,
            new([acquire, Read(body.Body), Read(release.Body)]),
            binding,
            release.Input.Identifier.ValueText)
        {
            Syntax = new()
            {
                Locals = new([
                    Declare(body.Input.Identifier, binding, PlanRole.Body, 1),
                    Declare(release.Input.Identifier, release.Input.Identifier.ValueText, PlanRole.Release, 2)
                ])
            }
        };
    }

    private PlanOperationInfo? ReadFluentCall(
        InvocationExpressionSyntax call,
        LocationInfo site,
        string? name,
        MemberAccessExpressionSyntax member)
    {
        var source = member.Expression;
        var arg = call.ArgumentList.Arguments[0].Expression;
        if (RejectPrivateProjectionGroup(call, source, arg, name) is { } rejectedGroup)
        {
            return rejectedGroup;
        }
        switch (name)
        {
            case "Then":
            case "Do":
                return ReadContinuation(name == "Then" ? Bind : Do, site, member, arg);
            case "OrElse":
                return ReadWholeRecovery(call, member, arg, map: false);
            case "MapError":
                return ReadWholeRecovery(call, member, arg, map: true);
            case "Map"
                when SymbolExtensions.Unwrap(arg) is SimpleNameSyntax or MemberAccessExpressionSyntax
                    && (
                        Model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol
                        ?? overloads.BindInvocation(call, CancellationToken))
                        is { } projection
                    && PlanPositionCheck.IsFrameworkOperation(projection, Symbols)
                    && RejectResultMethodGroup(arg, Errors.UnrecognizedPlanConstruct, projection: true) is { } rejected:
                return new ContinuationOperationInfo(Bind, site, new([Read(source), rejected]));
            case "Map"
                when SymbolExtensions.Unwrap(arg)
                    is AnonymousFunctionExpressionSyntax { AsyncKeyword.RawKind: not 0 } asyncProjection:
                return Unsupported(asyncProjection);
            case "Map"
                when SymbolExtensions.Unwrap(arg) is LambdaExpressionSyntax map && MapParameters(map) is { } parameters:
                var mapped = Read(source);
                if (mapped is UnknownOperationInfo
                    && parameters.Count == 1
                    && map.Body is ExpressionSyntax projected
                    && ForwardsInput(parameters[0], projected))
                {
                    return mapped;
                }
                var outputType =
                    FindTypeArgument(member.Name, parameters.Count)
                    ?? (SymbolExtensions.Unwrap(arg) as ParenthesizedLambdaExpressionSyntax)?.ReturnType;
                return new ContinuationOperationInfo(
                    Bind,
                    site,
                    new([
                        mapped,
                        map.Body is ExpressionSyntax expression
                            ? ReadProjection(Select, expression, target: outputType)
                            : new ProjectionOperationInfo(
                                Select,
                                At(map.Body),
                                Name: null,
                                Binding: null,
                                outputType is not null
                                && FlowTypeInspector.Read(
                                    Model.Compilation,
                                    Model.GetTypeInfo(outputType, CancellationToken).Type)
                                    is { } target
                                    ? new(null, target, false)
                                    : null)
                    ]),
                    parameters.Count == 1 ? parameters[0].Identifier.ValueText : null)
                {
                    IsTupleBinding = parameters.Count > 1,
                    Syntax = TupleOrSingleSyntax(parameters, PlanForm.Map),
                    AuthoredOperands = new(OperandInspector.ReadSource(source, _methodStart))
                    {
                        Body = OperandInspector.ReadProjection(map.Body, _methodStart),
                        ReturnType = ReadReturnType(map)
                    }
                };
            case "Map":
                return ReadMapMethodGroup(call, site, source, SymbolExtensions.Unwrap(arg));
            case "IfNull":
                return ReadIfNull(call, site, member, arg);
            case "Finally":
                return new FinallyOperationInfo(site, new([Read(source), Read(arg)]));
        }
        return null;
    }

    private PlanOperationInfo? ReadMapMethodGroup(
        InvocationExpressionSyntax call,
        LocationInfo site,
        ExpressionSyntax source,
        ExpressionSyntax group)
    {
        if (group is not (SimpleNameSyntax or MemberAccessExpressionSyntax))
        {
            return null;
        }

        var model = Model;
        var map = model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol;
        if (map is null && overloads.BindInvocation(call, CancellationToken) is { } rebound)
        {
            map = rebound;
            model = overloads.GetModel(call);
        }

        if (map is null
            || !map.ContainingType.IsDefinition(Symbols.StepExtensions)
            || model?.GetSymbolInfo(group, CancellationToken).Symbol
                is not IMethodSymbol { MethodKind: MethodKind.Ordinary } method
            || !method.IsStatic && group is MemberAccessExpressionSyntax { Expression: not ThisExpressionSyntax }
            || map.Parameters.Last().Type is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke } selector)
        {
            return null;
        }

        if (method.ReturnType.IsDefinition(Symbols.Result))
        {
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, group.GetLocation())
                .Step(Owner.GetStepIdentity().DisplayName)
                .What(string.Format(PlanInspector_MapMethodGroup_What, method.Name, method.ReturnType))
                .Guide(PlanInspector_MapMethodGroup_Guide)
                .Build();
            return new ContinuationOperationInfo(Bind, site, new([Read(source), RejectHelper(group, diagnostic)]));
        }

        var compilation = model.Compilation;
        var owner = model == Model ? Owner : model.GetDeclaredSymbol(context.Syntax, CancellationToken);
        var arguments = context.TypeArguments?.Rebind(model, group.SpanStart, CancellationToken);
        var returnType = invoke.ReturnType.WithNullableAnnotation(invoke.ReturnNullableAnnotation);
        returnType = arguments?.Apply(returnType) ?? returnType;
        var names = GeneratedTypeNames.For(compilation);
        if (names.Write(arguments?.Apply(selector) ?? selector, out _, out _) is not { } type
            || FlowTypeInspector.Read(compilation, returnType, owner) is not { } result)
        {
            return null;
        }

        var value = new ValueExpressionInfo(null, result with { DisplayName = names.Format(returnType) }, false);
        return new ContinuationOperationInfo(
            Bind,
            site,
            new([Read(source), new ProjectionOperationInfo(Select, At(group), null, null, value)]))
        {
            Syntax = new() { Form = PlanForm.Map },
            AuthoredOperands = new(OperandInspector.ReadSource(source, _methodStart))
            {
                Body = OperandInspector.ReadProjection(group, _methodStart),
                ProjectionDelegate = (type, invoke.Parameters.Length)
            }
        };
    }

    private PlanOperationInfo? ReadIfNull(
        InvocationExpressionSyntax call,
        LocationInfo site,
        MemberAccessExpressionSyntax member,
        ExpressionSyntax arg)
    {
        var binding = Model.GetSymbolInfo(call, CancellationToken);
        if (binding.Symbol is IMethodSymbol method && !method.ContainingType.IsDefinition(Symbols.StepExtensions)
            || !binding.CandidateSymbols.IsEmpty
                && binding.CandidateSymbols.All(candidate =>
                    !candidate.ContainingType.IsDefinition(Symbols.StepExtensions)
                ))
        {
            return null;
        }

        var source = member.Expression;
        if (SymbolExtensions.Unwrap(arg) is ParenthesizedLambdaExpressionSyntax lambda
            && lambda.AsyncKeyword.RawKind == 0
            && lambda.ParameterList.Parameters.Count == 0
            && lambda.ExpressionBody is { } body
            && SymbolExtensions.Unwrap(body) is InvocationExpressionSyntax failure
            && SymbolExtensions.NameOf(failure.Expression) == "Error"
            && _factories.IsFlowCall(failure))
        {
            return new IfNullOperationInfo(site, new([Read(source), Read(failure)]));
        }

        if (binding is { Symbol: null, CandidateSymbols.IsEmpty: true }
            && Symbols.CompilationStep is { } step)
        {
            // The source's concrete step type and wrapper extensions are available after factory generation.
            if (overloads.BindInvocation(call, CancellationToken) is { } target
                && !target.ContainingType.IsDefinition(Symbols.StepExtensions))
            {
                return Unsupported(call);
            }

            var operation = Read(source);
            _extensions ??= new(context, _factories, usingResolver, IsStableInferenceSource);
            if (_extensions.ReadStepValue(source, operation) is { } value)
            {
                var type = SyntaxFactory.ParseTypeName(step.Construct(value).TypeName());
                var invocation = call.WithExpression(member.WithExpression(SyntaxFactory.DefaultExpression(type)));
                if (Model
                        .GetSpeculativeSymbolInfo(call.SpanStart, invocation, SpeculativeBindingOption.BindAsExpression)
                        .Symbol
                        is IMethodSymbol selected
                    && !selected.ContainingType.IsDefinition(Symbols.StepExtensions))
                {
                    return null;
                }
            }
        }
        return Unsupported(arg, Errors.UnsupportedIfNullError.Id, Source(arg));
    }

    private PlanOperationInfo ReadContinuation(
        PlanOperationKind kind,
        LocationInfo site,
        MemberAccessExpressionSyntax member,
        ExpressionSyntax right)
    {
        var source = member.Expression;
        var first = Read(source);
        var expression = SymbolExtensions.Unwrap(right);
        var operands = new ContinuationOperandsInfo(OperandInspector.ReadSource(source, _methodStart))
        {
            ActionType = kind == Do ? ReadActionType(member, right) : null
        };
        if (ReadLambda(expression) is { } lambda)
        {
            if (first is UnknownOperationInfo && ForwardsInput(lambda.Input, lambda.Body))
            {
                return first;
            }

            return new ContinuationOperationInfo(
                kind,
                site,
                new([first, ReadLinkedCollectionForEach(source, first, lambda) ?? Read(lambda.Body)]),
                lambda.Input.Identifier.ValueText)
            {
                Syntax = ContinuationSyntax(lambda.Input, PlanForm.Lambda, PlanRole.Source),
                AuthoredOperands = operands with
                {
                    Body = OperandInspector.Read(lambda.Body, _methodStart),
                    ReturnType = ReadReturnType(expression)
                }
            };
        }

        if (expression is ParenthesizedLambdaExpressionSyntax
            {
                ParameterList.Parameters: { Count: >= 2 and <= 8 } parameters,
                Body: ExpressionSyntax body
            })
        {
            return new ContinuationOperationInfo(kind, site, new([first, Read(body)]))
            {
                IsTupleBinding = true,
                Syntax = TupleOrSingleSyntax(parameters, PlanForm.Lambda),
                AuthoredOperands = operands with
                {
                    Body = OperandInspector.Read(body, _methodStart),
                    ReturnType = ReadReturnType(expression)
                }
            };
        }

        if (expression is SimpleNameSyntax or MemberAccessExpressionSyntax)
        {
            var type = Model.GetTypeInfo(expression, CancellationToken).Type;
            var guarded = ReadStoredStep(expression, type, resultOnly: true);
            if (guarded is not null
                || _values.FindReference(expression) is not null && type.IsDefinition(Symbols.Step))
            {
                return new ContinuationOperationInfo(kind, site, new([first, guarded ?? Read(expression)]))
                {
                    AuthoredOperands = operands
                };
            }
            if (ReadPrivateCompositionGroup(kind, site, expression, first, operands) is { } composition)
            {
                return composition;
            }
            var name = SymbolExtensions.NameOf(expression);
            var qualified = _factories.HasFactoryQualifier(expression, out var receiver);
            var canBindFactory = qualified ? receiver is not null : expression is SimpleNameSyntax;
            var arity = FindFactoryArity(expression);
            var (imported, ambiguous, _, inaccessibleError, overload) = canBindFactory
                ? ReadFactory(expression, receiver, name, arity, readChildValue: null)
                : default;
            var otherTarget = overload is null && ambiguous.Count == 0 ? ReadOtherTarget(expression, imported) : null;
            var helper = ReadBoundStepHelper(expression);
            // A method group of a wrapper is rewritten around its child like a call.
            var factoryOperands = OperandInspector.ReadCall(expression, _methodStart);
            var input = Declare(expression.GetFirstToken(), "$input", PlanRole.Source, 1);
            var argument = new CallArgumentInfo(At(expression), null, input.Reference, null)
            {
                Operand = factoryOperands.Expression
            };
            var factory = new CallOperationInfo(At(expression), expression.ToString(), new([argument]), _calls++)
            {
                ExpressionOperands = factoryOperands,
                Imported = imported,
                FactoryName = canBindFactory ? name : null,
                FactoryReceiver = receiver,
                FactoryArity = arity,
                ConstructedTypes = canBindFactory
                    ? ReadConstructedFactoryTypes(expression, receiver, name, arity, readChildValue: null)
                    : default,
                IsFactoryMethodGroup = true,
                BoundStepHelper = helper?.Name,
                HelperResultType = helper?.ReturnType.ToDisplayString(),
                IsPrivateHelperOnOwner = IsPrivateHelperOnOwner(helper),
                HasAuthoredBindingError =
                    expression is MemberAccessExpressionSyntax access
                    && FactoryNameResolver.CanBindToGroupedType(Model, access, Symbols, CancellationToken)
                    && overloads.ReportsTypeUsedAsValue(access, CancellationToken),
                AmbiguousFactories = ambiguous,
                Overload = otherTarget is null ? overload : OverloadInfo.Other,
                BindingDiagnostic =
                    otherTarget
                    ?? (inaccessibleError is null ? null : InaccessibleErrorDiagnostic(expression, inaccessibleError))
            };
            return new ContinuationOperationInfo(kind, site, new([first, factory]), input.Name)
            {
                Syntax = new() { Form = PlanForm.MethodGroup, Locals = new([input]) },
                AuthoredOperands = operands
            };
        }

        return new ContinuationOperationInfo(kind, site, new([first, Read(expression)]))
        {
            AuthoredOperands = operands
        };
    }

    // Forwarding an unreadable input adds no independent work to check.
    private static bool ForwardsInput(ParameterSyntax input, ExpressionSyntax body)
        => SymbolExtensions.Unwrap(body) is IdentifierNameSyntax name
        && name.Identifier.ValueText == input.Identifier.ValueText;

    private static string? ReadReturnType(ExpressionSyntax lambda)
        => (SymbolExtensions.Unwrap(lambda) as ParenthesizedLambdaExpressionSyntax)?.ReturnType?.ToString();

    // The authored overload can select a different IStep<T> implemented by the same record.
    private static string? ReadActionType(MemberAccessExpressionSyntax member, ExpressionSyntax argument)
    {
        if (member.Name is GenericNameSyntax { TypeArgumentList.Arguments.Count: 2 } generic)
        {
            return generic.TypeArgumentList.Arguments[1].ToString();
        }

        if (argument is CastExpressionSyntax cast
            && (cast.Type is QualifiedNameSyntax qualified ? qualified.Right : cast.Type)
                is GenericNameSyntax { Identifier.ValueText: "IStep", TypeArgumentList.Arguments.Count: 1 } step)
        {
            return step.TypeArgumentList.Arguments[0].ToString();
        }

        return null;
    }

    private static string RecoveryErrorParameter(ExpressionSyntax fallback)
    {
        var scope = (SyntaxNode?)fallback.FirstAncestorOrSelf<MethodDeclarationSyntax>() ?? fallback;
        var names = new HashSet<string>(
            scope
                .DescendantTokens()
                .Where(static token => token.IsKind(SyntaxKind.IdentifierToken))
                .Select(static token => token.ValueText),
            StringComparer.Ordinal);
        var name = "error";
        for (var suffix = 1; names.Contains(name); suffix++)
        {
            name = "error" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return name;
    }

    private string? FindContractErrorName(ITypeSymbol? type) => FindContractErrorName(type, Model.Compilation, Owner);

    private string? FindContractErrorName(ITypeSymbol? type, Compilation compilation, INamedTypeSymbol owner)
    {
        if (type is null
            || !SymbolExtensions.IsConcreteErrorType(type) && !IsTemplateError(type))
        {
            return null;
        }

        var names = GeneratedTypeNames.For(compilation);
        return
            ImportedStepContracts.For(compilation).CanNameErrorType(type, owner)
            || names.WriteAlias(type, out _) is not null
            ? names.Format(type, runtime: true)
            : null;
    }

    private bool IsTemplateError(ITypeSymbol type)
        => context.IsPrivateTemplate
        && SymbolExtensions.HasOpenType(type, TypeParameterKind.Method)
        && !SymbolExtensions.HasTypePart(type, static part => part.TypeKind == TypeKind.Error);

    private PlanOperationInfo ReadCall(
        ExpressionSyntax call,
        string name,
        SeparatedSyntaxList<ArgumentSyntax> args,
        CallTarget binding)
    {
        var receiver = binding.Receiver;
        var factoryName = binding.FactoryName;
        var factory = binding.Factory;
        var constructor = binding.Constructor;
        var constructorTypes = binding.ConstructorTypes;
        var target = call is InvocationExpressionSyntax invocation ? invocation.Expression : call;
        var arity = FindFactoryArity(target);
        var arguments = new List<CallArgumentInfo>(args.Count + (receiver is null ? 0 : 1));
        ExtensionBindingInfo? extensionBinding = null;
        DiagnosticInfo? unknownWrapper = null;
        var imported = binding.ImportedConstructor;
        EquatableArray<StepIdentityInfo> ambiguous = default;
        if (receiver is not null)
        {
            var source = Read(receiver);
            arguments.Add(new(At(receiver), null, _values.FindReference(receiver), source));
            _extensions ??= new(context, _factories, usingResolver, IsStableInferenceSource);
            (extensionBinding, imported, ambiguous) = _extensions.Resolve((InvocationExpressionSyntax)call, source);
            if (extensionBinding is null
                && ambiguous.Count == 0
                && target is MemberAccessExpressionSyntax chained
                && Model.GetSymbolInfo(call, CancellationToken) is { Symbol: null, CandidateSymbols.IsEmpty: true })
            {
                unknownWrapper = UnknownStepSuggestions
                    .For(Model.Compilation, Symbols, CancellationToken)
                    .SuggestWrapper(chained.Name, Owner, Symbols, CancellationToken);
            }
            extensionBinding ??= ExtensionBindingInfo.Unresolved;
        }
        var operands = OperandInspector.ReadCall(call, _methodStart);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var variable = _values.FindReference(arg.Expression);
            var possiblePlan =
                arg.Expression is LiteralExpressionSyntax ? null
                : variable is null ? Read(arg.Expression)
                : ReadStoredStep(
                    SymbolExtensions.Unwrap(arg.Expression),
                    Model.GetTypeInfo(arg.Expression, CancellationToken).Type,
                    resultOnly: true);
            // An argument before a child is copied into a separate capture, which needs its own type.
            var boundType =
                i + 1 < args.Count
                && possiblePlan is CallOperationInfo { FactoryName: not null, Imported: null }
                && Model.GetTypeInfo(arg.Expression, CancellationToken).Type is null or { TypeKind: TypeKind.Error }
                && args.Skip(i + 1).Any(CanBeChild)
                    ? overloads.ReadBoundArgumentType(call, arg.Expression, CancellationToken)
                    : null;
            arguments.Add(
                new(
                    At(arg.Expression),
                    arg.NameColon?.Name.Identifier.ValueText,
                    variable,
                    possiblePlan,
                    Value: _values.Read(arg.Expression, mode: TypeRead.OmitType))
                {
                    Source = Source(arg.Expression),
                    BoundType = boundType,
                    Operand = operands.Arguments[i]
                });
        }
        INamedTypeSymbol? inaccessibleError = null;
        OverloadInfo? overload = null;
        if (receiver is null && constructor is null && factoryName is not null)
        {
            ITypeSymbol? value;
            (imported, ambiguous, value, inaccessibleError, overload) = ReadFactory(
                call,
                factory,
                factoryName,
                arity,
                ReadChildValue);
            if (value is not null)
            {
                _extensions ??= new(context, _factories, usingResolver, IsStableInferenceSource);
                _extensions.RecordValue(call, value);
            }
        }
        if (imported is { HasChild: true }
            && factoryName is not null
            && arity is null
            && imported.Inputs.Any(static input => input.HasConditions)
            && !HasCertainChild(imported))
        {
            imported = imported.WithoutChildTypes();
        }
        // The diagnostic for a member with the name of an operation also names the operation.
        var otherTarget =
            overload is null && ambiguous.Count == 0 && !binding.IsHiddenByMember
                ? ReadOtherTarget(call, imported)
                : null;
        var constructed =
            constructorTypes is not null ? new EquatableArray<ConstructedCallInfo>([constructorTypes])
            : receiver is null && factoryName is not null && call is InvocationExpressionSyntax factoryCall
                ? ReadConstructedFactoryTypes(factoryCall, factory, factoryName, arity, ReadChildValue) : default;
        var method = Model.GetSymbolInfo(call, CancellationToken).Symbol as IMethodSymbol;
        var helper = ReadBoundStepHelper(call, method);
        return new CallOperationInfo(At(call), name, new(arguments), _calls++)
        {
            Imported = imported,
            Constructor = constructor,
            FactoryName = factoryName,
            FactoryReceiver = factory,
            Extension = extensionBinding,
            FactoryArity = arity,
            ConstructedTypes = constructed,
            HasAuthoredBindingError =
                method is null
                && receiver is null
                && factory is null
                && target is MemberAccessExpressionSyntax member
                && _factories.HasAmbiguousGroupQualifier(member),
            AmbiguousFactories = ambiguous,
            Overload = otherTarget is null ? overload : OverloadInfo.Other,
            HiddenOperation = binding.HiddenOperation,
            IsHiddenByMember = binding.IsHiddenByMember,
            CanStepBehindMemberTakeCall = binding.CanStepBehindMemberTakeCall,
            IsRejectedByHidingStep = binding.IsRejectedByHidingStep,
            CanFallBackToFlow = binding.CanFallBackToFlow,
            BindingDiagnostic =
                unknownWrapper
                ?? otherTarget
                ?? (
                    imported is null && ambiguous.Count == 0 && helper is null
                        ? ReadUnboundCallDiagnostic(call, method, extensionBinding, factory, inaccessibleError)
                        : null),
            BoundStepHelper =
                helper?.MethodKind == MethodKind.DelegateInvoke
                    ? SymbolExtensions.NameOf(target) ?? Source(target)
                    : helper?.Name,
            HelperResultType = helper?.ReturnType.ToDisplayString(),
            IsPrivateHelperOnOwner = IsPrivateHelperOnOwner(helper),
            Source = Source(call),
            ExpressionOperands = operands
        };

        bool CanBeChild(ArgumentSyntax argument)
            => SymbolExtensions.Unwrap(argument.Expression) is not LiteralExpressionSyntax
            && (
                Model.GetTypeInfo(argument.Expression, CancellationToken).Type
                    is not { TypeKind: not (TypeKind.Error or TypeKind.Dynamic) } type
                || ReadValue(type) is not null
                || HasSourceStepBase(type));

        bool HasSourceStepBase(ITypeSymbol? type)
            => type is not null && (IsSourceStep(type) || HasSourceStepBase(type.BaseType));

        ITypeSymbol? ReadChildValue(int index)
        {
            if (arguments[index].Computation is not { } child)
            {
                return null;
            }

            _extensions ??= new(context, _factories, usingResolver, IsStableInferenceSource);
            return _extensions.ReadStepValue(args[index].Expression, child);
        }

        bool HasCertainChild(StepContract wrapper)
        {
            if (receiver is not null)
            {
                return _extensions!.HasCertainValue(receiver);
            }

            for (var i = 0; i < arguments.Count; i++)
            {
                if (wrapper.FindInput(arguments[i], i) is { IsChild: true }
                    && ReadChildValue(i) is not null)
                {
                    return _extensions!.HasCertainValue(args[i].Expression);
                }
            }
            return true;
        }
    }

    private bool IsPrivateHelperOnOwner(IMethodSymbol? method)
        => method is { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Private }
        && method.ContainingType.GetStepIdentity() == Owner.GetStepIdentity();

    private IMethodSymbol? ReadBoundStepHelper(ExpressionSyntax expression, IMethodSymbol? method = null)
    {
        if (expression is BaseObjectCreationExpressionSyntax)
        {
            return null;
        }
        var binding = Model.GetSymbolInfo(expression, CancellationToken);
        if ((method ?? binding.Symbol as IMethodSymbol) is { } authored)
        {
            return IsStepHelper(authored, Symbols) ? authored : null;
        }
        var target = expression is InvocationExpressionSyntax call ? call.Expression : expression;
        var inferredReceiver =
            target is MemberAccessExpressionSyntax member
            && _values.FindReference(member.Expression) is not null
            && Model.GetTypeInfo(member.Expression, CancellationToken).Type is null or { TypeKind: TypeKind.Error };
        if (!inferredReceiver
            && !binding
                .CandidateSymbols.Concat(Model.GetMemberGroup(target, CancellationToken))
                .OfType<IMethodSymbol>()
                .Any(candidate => IsStepHelper(candidate, Symbols))
            && (Model.GetTypeInfo(target, CancellationToken).Type as INamedTypeSymbol)?.DelegateInvokeMethod is null)
        {
            return null;
        }
        return
            overloads.BindMethod(expression, CancellationToken) is { } recovered
            && IsStepHelper(recovered, KnownTypeSymbols.GetOrCreate(overloads.CompilationWithFactories))
            ? recovered
            : null;

        static bool IsStepHelper(IMethodSymbol candidate, KnownTypeSymbols symbols)
            => !candidate.HasAttribute(symbols.StepFactoryAttribute)
            && !PlanPositionCheck.IsFrameworkOperation(candidate, symbols)
            && (
                candidate.ReturnType.IsDefinition(symbols.Step)
                || candidate.ReturnType.AllInterfaces.Any(item => item.IsDefinition(symbols.Step))
                || candidate.ReturnType.HasAttribute(symbols.StepAttribute));
    }

    private DiagnosticInfo? ReadUnboundCallDiagnostic(
        ExpressionSyntax call,
        IMethodSymbol? method,
        ExtensionBindingInfo? extension,
        FactoryReceiverInfo? factory,
        INamedTypeSymbol? inaccessibleError)
    {
        if (inaccessibleError is null
            && method is { ReturnType: INamedTypeSymbol returned }
            && method.HasAttribute(Symbols.StepFactoryAttribute))
        {
            var names = GeneratedTypeNames.For(Model.Compilation);
            // A constructed factory can bind in C# but have no nameable step contract.
            if (names.FindUnavailable(returned) is { IsAnonymousType: true } anonymous)
            {
                var site = call.DescendantNodes()
                    .OfType<AnonymousObjectCreationExpressionSyntax>()
                    .FirstOrDefault(creation =>
                        SymbolEqualityComparer.Default.Equals(
                            anonymous,
                            Model.GetTypeInfo(creation, CancellationToken).Type)
                    );
                return TypeNameDiagnostic
                    .Build(
                        (site ?? call).GetLocation(),
                        Owner.GetStepIdentity().DisplayName,
                        TypeNameDiagnostic.Anonymous,
                        null)
                    .Build();
            }

            inaccessibleError = _imports.FindInaccessibleError(returned);
        }
        if (inaccessibleError is not null)
        {
            return InaccessibleErrorDiagnostic(call, inaccessibleError);
        }

        return extension is null && call is InvocationExpressionSyntax invocation
            ? ReadUnknownStep(invocation, factory)
            : null;
    }

    private DiagnosticInfo InaccessibleErrorDiagnostic(ExpressionSyntax call, INamedTypeSymbol error)
        => TypeNameDiagnostic
            .Build(
                call.GetLocation(),
                Owner.GetStepIdentity().DisplayName,
                TypeNameDiagnostic.Inaccessible,
                GeneratedTypeNames.For(Model.Compilation).Format(error))
            .Build();

    private DiagnosticInfo? ReadUnknownStep(InvocationExpressionSyntax call, FactoryReceiverInfo? factory)
    {
        var name = call.Expression switch
        {
            SimpleNameSyntax simple => simple,
            MemberAccessExpressionSyntax member
                when factory is not null
                    || Model.GetSymbolInfo(member.Expression, CancellationToken).Symbol is INamespaceSymbol =>
                member.Name,
            _ => null
        };
        if (name is null
            || name.Identifier.IsMissing
            || call.ContainsDiagnostics
            || HasVisibleSourceFactory(name, factory)
            || HasCallableSymbol(Model.GetSymbolInfo(call, CancellationToken))
            || HasCallableSymbol(Model.GetSymbolInfo(name, CancellationToken)))
        {
            return null;
        }

        return UnknownStepSuggestions
            .For(Model.Compilation, Symbols, CancellationToken)
            .Build(name.Identifier, Owner, _factories.GetImportNamespaces(factory), call.Expression, CancellationToken);

        bool HasCallableSymbol(SymbolInfo binding)
            => binding.Symbol is { } symbol && !IsTopLevelStep(symbol)
            || binding.CandidateSymbols.Any(candidate => !IsTopLevelStep(candidate));

        bool IsTopLevelStep(ISymbol symbol)
            => symbol is INamedTypeSymbol { ContainingType: null } type
            && (type.HasAttribute(Symbols.StepAttribute) || type.HasAttribute(Symbols.StepContractAttribute));
    }

    private bool HasVisibleFactory(ExpressionSyntax call, SimpleNameSyntax name)
        => HasVisibleSourceFactory(name, factory: null)
        || ReadImportedFactory(call, null, name.Identifier.ValueText, FindFactoryArity(name))
            is { Contract: not null }
                or { Ambiguous.Count: > 0 };

    private bool HasVisibleSourceFactory(SimpleNameSyntax name, FactoryReceiverInfo? factory)
        => FindSourceSteps(name, factory).Any();

    private IEnumerable<INamedTypeSymbol> FindSourceSteps(SimpleNameSyntax name, FactoryReceiverInfo? factory)
        => FindSourceSteps(name.Identifier.ValueText, FindFactoryArity(name), factory);

    private IEnumerable<INamedTypeSymbol> FindSourceSteps(string name, int? arity, FactoryReceiverInfo? factory)
    {
        // A file-level and a global directive can import the same factories.
        foreach (var ns in _factories.GetFactoryNamespaces(factory).Distinct())
        {
            if (usingResolver.FindSourceScope(ns) is not INamedTypeSymbol scope)
            {
                continue;
            }
            foreach (var record in scope.FindSteps(Symbols.StepAttribute, name))
            {
                if ((arity is null || record.Arity == arity)
                    && record.GetFactoryAccessibility() != Accessibility.Private)
                {
                    yield return record;
                }
            }
        }
    }

    private (
        StepContract? Imported,
        EquatableArray<StepIdentityInfo> Ambiguous,
        ITypeSymbol? ChildWrapperValue,
        INamedTypeSymbol? InaccessibleError,
        OverloadInfo? Overload) ReadFactory(
        ExpressionSyntax expression,
        FactoryReceiverInfo? receiver,
        string name,
        int? arity,
        Func<int, ITypeSymbol?>? readChildValue)
    {
        var (imported, ambiguous, value, inaccessibleError) = ReadImportedFactory(
            expression,
            receiver,
            name,
            arity,
            readChildValue);
        var importedCount = imported is null && inaccessibleError is null ? 0 : 1;
        // Without a second candidate there is nothing to choose, and the call costs no binding.
        if (ambiguous.Count == 0
            && FindSourceSteps(name, arity, receiver).Take(2).Count() + importedCount < 2)
        {
            return (imported, ambiguous, value, inaccessibleError, null);
        }

        var (selected, tied) = overloads.Bind(expression, CancellationToken);
        if (selected is null)
        {
            return (imported, ambiguous, value, inaccessibleError, tied.Count == 0 ? null : new(null, tied));
        }

        var step = ((INamedTypeSymbol)selected.ReturnType).GetStepIdentity();
        ITypeSymbol? selectedValue = null;
        if (FindOtherValue(expression, selected, step) is { } conflict)
        {
            selectedValue = conflict.Helper is null ? ReadSelectedValue(expression, selected) : null;
            if (selectedValue is null)
            {
                return (null, default, null, null, conflict);
            }
            context.AddGuess(expression);
        }
        var overload = new OverloadInfo(step, default);
        if (overloads.IsLocal(selected))
        {
            return (null, default, selectedValue, null, overload);
        }
        (imported, _, value, inaccessibleError) = ReadImportedFactory(
            expression,
            receiver,
            name,
            arity,
            readChildValue,
            selected);
        return (imported, default, value ?? selectedValue, inaccessibleError, overload);
    }

    // C# finds a member of the composition before an imported factory, and an imported helper method can fit better.
    private DiagnosticInfo? ReadOtherTarget(ExpressionSyntax call, StepContract? imported)
    {
        var invocation = call as InvocationExpressionSyntax;
        if ((invocation?.Expression ?? call) is not SimpleNameSyntax name)
        {
            return null;
        }

        var info = Model.GetSymbolInfo(call, CancellationToken);
        // An unresolved imported factory rejects the plan before the binding analyzer can explain a hidden import.
        if (imported is { Identity.IsGrouped: true, HasUnresolvedFactoryType: true }
            && invocation is not null
            && info is { Symbol: null, CandidateReason: CandidateReason.OverloadResolutionFailure }
            && UnknownStepSuggestions
                .For(Model.Compilation, Symbols, CancellationToken)
                .FindImport(Model, invocation, Owner, CancellationToken, onlyHidden: true)
                is { } hiddenImport)
        {
            return hiddenImport
                .PlanRejection(ConditionAnalysis.HiddenStepRejection, Owner.GetStepIdentity().DisplayName)
                .Build();
        }

        // A delegate from a step whose factory is not generated yet has no type, so C# knows only its variable.
        var candidates = (info.Symbol ?? Model.GetSymbolInfo(name, CancellationToken).Symbol) is { } bound
            ? [bound]
            : info.CandidateSymbols;
        if (candidates.All(symbol => symbol is INamedTypeSymbol || symbol.HasAttribute(Symbols.StepFactoryAttribute)))
        {
            return null;
        }

        var source = imported is null ? FindSourceSteps(name, factory: null).FirstOrDefault() : null;
        if ((imported?.Identity ?? source?.GetStepIdentity()) is not { } step
            || overloads.BindOther(call, CancellationToken) is not { } other)
        {
            return null;
        }

        // A step with the name of a Foam operation has a diagnostic of its own. The generated code can call a method
        // that returns the step itself, and FOAM206 reports that call. A generic step stays here, because the method can
        // return it with other type arguments than the plan uses.
        if (other.ContainingType.IsDefinition(Symbols.Flow)
            || step.Arity == 0
                && other is IMethodSymbol { ReturnType: INamedTypeSymbol returned }
                && returned.GetStepIdentity() == step)
        {
            return null;
        }

        var owner = Owner.GetStepIdentity().DisplayName;
        var factory = DiagnosticChoices.Factory(step);
        var guide = invocation is not null
            ? string.Format(PlanInspector_ReadOtherTarget_Guide, factory + "(...)")
            : GuideMethodGroup(name, factory, source, imported);
        return FoamDiagnosticBuilder
            .Create(Errors.UnrecognizedPlanConstruct, call.GetLocation())
            .Step(owner)
            .What(string.Format(PlanInspector_ReadOtherTarget_What, owner, Source(call)))
            .Found(
                string.Format(
                    PlanInspector_ReadOtherTarget_Found,
                    other.ToDisplayString(),
                    DiagnosticChoices.Identity(step)))
            .Guide(guide)
            .PlanRejection(ConditionAnalysis.HiddenStepRejection, owner)
            .Build();
    }

    private string GuideMethodGroup(
        SimpleNameSyntax name,
        string factory,
        INamedTypeSymbol? source,
        StepContract? imported)
    {
        var input =
            imported is { Inputs.Count: 1 } ? imported.Inputs[0].Name
            : source is not null
            && StepConstructorInspector.FindSourceConstructor(source, CancellationToken)
                is { Parameters.Length: 1 } constructor
                ? constructor.Parameters[0].Name : null;
        if (input is null)
        {
            return PlanInspector_ReadOtherTarget_GuideRename;
        }

        var parameter = CSharpIdentifier.GetParameterName(input);
        var unescaped = parameter.TrimStart('@');
        for (
            var suffix = 1;
            Model
                .LookupSymbols(name.SpanStart, name: parameter.TrimStart('@'))
                .Any(static symbol => symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol);
            suffix++)
        {
            parameter = unescaped + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var typeArguments = name is GenericNameSyntax generic ? generic.TypeArgumentList.ToString() : "";
        return string.Format(
            PlanInspector_ReadOtherTarget_Guide,
            $"{parameter} => {factory}{typeArguments}({parameter})");
    }

    // Without the generated factories C# can bind the call to a referenced step or to a helper method. The types of the
    // expressions that use the value then belong to that method.
    private OverloadInfo? FindOtherValue(ExpressionSyntax expression, IMethodSymbol selected, StepIdentityInfo step)
    {
        var info = Model.GetSymbolInfo(expression, CancellationToken);
        var bound = info.Symbol as IMethodSymbol;
        if ((bound?.ReturnType ?? Model.GetTypeInfo(expression, CancellationToken).Type) is not INamedTypeSymbol other
            || other.GetStepIdentity() == step
            || ReadValue(other) is not { } value
            || value.TypeName() == ReadValue((INamedTypeSymbol)selected.ReturnType)?.TypeName())
        {
            return null;
        }

        // C# also gives the call a type when the arguments do not fit the only method it knows.
        bound ??= info.CandidateSymbols.FirstOrDefault() as IMethodSymbol;
        return bound?.HasAttribute(Symbols.StepFactoryAttribute) == false
            ? new(null, new([step])) { Helper = bound.ContainingType.ToDisplayString() + "." + bound.Name }
            : new(null, new([step, other.GetStepIdentity()]));
    }

    // The value type that the call has once the factories exist, as a type of this compilation. None when the composition
    // cannot name it, or when nothing says the types of a method group.
    private ITypeSymbol? ReadSelectedValue(ExpressionSyntax expression, IMethodSymbol selected)
    {
        if (expression is not InvocationExpressionSyntax && (selected.Arity != 0 || !overloads.IsLocal(selected))
            || ReadValue((INamedTypeSymbol)selected.ReturnType) is not { } value)
        {
            return null;
        }

        var type = Model
            .GetSpeculativeTypeInfo(
                expression.SpanStart,
                SyntaxFactory.ParseTypeName(value.TypeName()),
                SpeculativeBindingOption.BindAsTypeOrNamespace)
            .Type;
        return type is null || ValueExpressionInspector.IsUnbound(type) || ValueExpressionInspector.HasUnboundPart(type)
            ? null
            : type.WithNullableAnnotation(value.NullableAnnotation);
    }

    // A helper can return IStep<T> itself, which is not one of its own interfaces.
    private ITypeSymbol? ReadValue(ITypeSymbol type)
        => (
            type.IsDefinition(Symbols.Step)
                ? type as INamedTypeSymbol
                : type.AllInterfaces.FirstOrDefault(item => item.IsDefinition(Symbols.Step)))?.TypeArguments[0];

    private (
        StepContract? Contract,
        EquatableArray<StepIdentityInfo> Ambiguous,
        ITypeSymbol? ChildWrapperValue,
        INamedTypeSymbol? InaccessibleError) ReadImportedFactory(
        ExpressionSyntax expression,
        FactoryReceiverInfo? receiver,
        string name,
        int? arity,
        Func<int, ITypeSymbol?>? readChildValue = null,
        IMethodSymbol? chosen = null)
        => _imports.ReadFactory(
            context,
            expression,
            _factories.GetImportNamespaces(receiver),
            name,
            arity,
            readChildValue,
            chosen);

    private EquatableArray<ConstructedCallInfo> ReadConstructedFactoryTypes(
        ExpressionSyntax call,
        FactoryReceiverInfo? factory,
        string name,
        int? arity,
        Func<int, ITypeSymbol?>? readChildValue)
    {
        if (arity == 0)
        {
            return default;
        }
        List<ConstructedCallInfo>? types = null;
        foreach (var record in FindSourceSteps(name, arity, factory))
        {
            if (record.Arity != 0
                && StepConstructorInspector.FindSourceConstructor(record, CancellationToken) is { } constructor
                && ReadConstructedFactory(new(call, record, constructor) { ReadChildValue = readChildValue })
                    is { } concrete)
            {
                (types ??= []).Add(concrete);
            }
        }
        return types is null ? default : new(types);
    }

    private ConstructedCallInfo? ReadConstructedFactory(LocalExtensionInference.CallInput input)
    {
        // Only a condition needs the certain type of the child.
        var hasCondition = input.Constructor.Parameters.Any(parameter =>
            ConstructedCallTypeInspector.HasCondition(parameter, Symbols)
        );
        var proven = LocalExtensionInference.ReadConditionTypes(
            context,
            hasCondition ? input : input with { ReadChildValue = null },
            LocalExtensionInference.InferenceEvidence.ForFactory(
                IsStableInferenceSource,
                expression => _extensions!.HasCertainValue(expression)),
            selected: null);
        if (hasCondition
            && context.TypeArguments is not null
            && input.Call is InvocationExpressionSyntax invocation
            && overloads.Bind(invocation, CancellationToken).Selected is { } bound
            && overloads.IsLocal(bound)
            && bound.Arity == input.Record.Arity
            && bound.ReturnType is INamedTypeSymbol selected
            && selected.GetStepIdentity() == input.Record.GetStepIdentity()
            && MethodTypeArguments.RebindTypes(bound, overloads.CompilationWithFactories, Model, input.Call.SpanStart)
                is { IsDefault: false } types)
        {
            proven =
                ConstructedCallTypeInspector.Read(
                    Model.Compilation,
                    Symbols,
                    context.Substitute(input.Record.Construct(types, bound.TypeArgumentNullableAnnotations)),
                    CancellationToken,
                    Owner) ?? proven;
        }
        // The emitted step type trusts every argument type the input compilation has, so the result
        // type must too. Otherwise the plan names the step's own type parameter. A fluent call such
        // as Retry on a step that is not generated yet has an open type argument, which the plan
        // cannot name, so such a construction is not used.
        if (proven?.Result is null
            && LocalExtensionInference.TryConstruct(context, input, out var constructed)
            && constructed.TypeArguments.All(argument =>
                PlanNodeSemanticInspector.CanNameHere(Model, argument, input.Call.SpanStart)
                && !GuessedLoopTypes.Contains(Model, Symbols, input.Call, argument, CancellationToken)
            )
            && ConstructedCallTypeInspector.Read(
                Model.Compilation,
                Symbols,
                context.Substitute(constructed),
                CancellationToken,
                Owner)
                is { Result: { } result })
        {
            return (proven ?? new(constructed.GetStepIdentity(), default)) with { Result = result };
        }
        return proven;
    }

    private bool IsStableInferenceSource(ExpressionSyntax expression) => IsStableInferenceSource(expression, 8);

    private bool IsStableInferenceSource(ExpressionSyntax expression, int remaining)
    {
        if (remaining == 0)
        {
            return false;
        }
        expression = SymbolExtensions.Unwrap(expression);
        return expression switch
        {
            LiteralExpressionSyntax or CastExpressionSyntax or ObjectCreationExpressionSyntax => true,
            PostfixUnaryExpressionSyntax suppressed
                when suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression) => IsStableInferenceSource(
                suppressed.Operand,
                remaining - 1),
            IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } => Model
                .GetSymbolInfo(expression, CancellationToken)
                .Symbol switch
            {
                IFieldSymbol
                or IPropertySymbol
                or IParameterSymbol
                {
                    ContainingSymbol: IMethodSymbol { MethodKind: not MethodKind.AnonymousFunction }
                } => true,
                IParameterSymbol parameter => HasStableParameterType(parameter, remaining - 1),
                ILocalSymbol local => local
                    .DeclaringSyntaxReferences.FirstOrDefault()
                    ?.GetSyntax(CancellationToken) switch
                {
                    VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type.IsVar: false } }
                    or SingleVariableDesignationSyntax => true,
                    VariableDeclaratorSyntax { Initializer.Value: { } initializer } => IsStableInferenceSource(
                        initializer,
                        remaining - 1),
                    _ => false
                },
                _ => false
            },
            InvocationExpressionSyntax invocation
                when SymbolExtensions.NameOf(invocation.Expression) == "Ok" && _factories.IsFlowCall(invocation) =>
                invocation.ArgumentList.Arguments.Count == 0
                    || FindFactoryArity(invocation.Expression) is not null
                    || invocation.ArgumentList.Arguments.All(argument =>
                        IsStableInferenceSource(argument.Expression, remaining - 1)
                    ),
            _ => false
        };
    }

    private bool HasStableParameterType(IParameterSymbol parameter, int remaining)
    {
        if (parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(CancellationToken)
            is not ParameterSyntax syntax)
        {
            return false;
        }
        if (syntax.Type is not null)
        {
            return true;
        }

        var lambda = syntax.Parent is ParameterListSyntax list ? list.Parent : syntax.Parent;
        if (lambda?.Parent
                is not ArgumentSyntax
                {
                    Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }
                }
            || !CompositionOperationTable.Has(member.Name.Identifier.ValueText, CompositionOperationFlags.Projection)
            || !IsStableInferenceSource(member.Expression, remaining))
        {
            return false;
        }

        var methods = Model.GetMemberGroup(member, CancellationToken);
        return !methods.IsEmpty && methods.All(method => method.ContainingType.IsDefinition(Symbols.StepExtensions));
    }

    private static int? FindFactoryArity(ExpressionSyntax expression)
        => (expression is MemberAccessExpressionSyntax member ? member.Name : expression) is GenericNameSyntax generic
            ? generic.Arity
            : null;

    private static TypeSyntax? FindTypeArgument(ExpressionSyntax expression, int index)
        => (expression is MemberAccessExpressionSyntax member ? member.Name : expression) is GenericNameSyntax generic
        && index < generic.Arity
            ? generic.TypeArgumentList.Arguments[index]
            : null;

    private PlanOperationInfo ReadQuery(QueryExpressionSyntax query)
    {
        var nodes = new List<PlanOperationInfo> { ReadFromClause(query.FromClause) };
        foreach (var clause in query.Body.Clauses)
        {
            nodes.Add(
                clause switch
                {
                    FromClauseSyntax from => ReadFromClause(from),
                    LetClauseSyntax let => ReadLet(let),
                    WhereClauseSyntax where => new QueryClauseOperationInfo(
                        Where,
                        At(where),
                        new([Read(where.Condition)])),
                    _ => Unsupported(clause, Errors.UnsupportedQueryClause.Id, Source(clause), clause.Kind().ToString())
                });
        }
        if (query.Body is not { SelectOrGroup: SelectClauseSyntax select, Continuation: null })
        {
            var clause = (SyntaxNode?)query.Body.Continuation ?? query.Body.SelectOrGroup;
            return Unsupported(query.Body, Errors.UnsupportedQueryClause.Id, Source(clause), clause.Kind().ToString());
        }

        if (SelectsStep(select))
        {
            nodes.Add(
                ReadQuerySource(select, select.Expression) with { SelectedStep = select.SpanStart - _methodStart });
            return new SequenceOperationInfo(At(query), new(nodes)) { Syntax = new() { Form = PlanForm.Query } };
        }

        var selectsLastLet =
            select.Expression is IdentifierNameSyntax selected
            && query.Body.Clauses.LastOrDefault() is LetClauseSyntax last
            && selected.Identifier.ValueText == last.Identifier.ValueText;
        nodes.Add(
            ReadProjection(Select, select.Expression, site: select) with
            {
                ValueOperand = OperandInspector.ReadProjection(select.Expression, _methodStart),
                Syntax = selectsLastLet ? new() { Form = PlanForm.SelectsLastLet } : null
            });
        return new SequenceOperationInfo(At(query), new(nodes))
        {
            Syntax = new() { Form = PlanForm.Query, HasSuppressedSelect = HasSuppressedSelect(query) }
        };
    }

    private bool SelectsStep(SelectClauseSyntax select)
    {
        if (CompositionOperations.RunsSelectedStep(Model, select, Symbols, CancellationToken))
        {
            return true;
        }

        // A local factory can change the type of an entire query, including its range variables.
        // Bind against the same declaration surface used to resolve overloaded factories.
        var type = Model.GetTypeInfo(select.Expression, CancellationToken).Type;
        return (type is null or { TypeKind: TypeKind.Error } || CreatesStep(select.Expression))
            && overloads.RunsSelectedStep(select, CancellationToken);
    }

    private QueryClauseOperationInfo ReadQuerySource(
        SyntaxNode clause,
        ExpressionSyntax expression,
        string? binding = null)
        => new(From, At(clause), new([Read(expression)]), binding);

    private PlanOperationInfo ReadFromClause(FromClauseSyntax clause)
        => ReadQuerySource(clause, clause.Expression, clause.Identifier.ValueText) with
        {
            Syntax = new()
            {
                Form = clause.Type is not null ? PlanForm.Typed : null,
                RangeVariable = clause.Identifier.Text,
                Locals = new([Declare(clause.Identifier, clause.Identifier.ValueText, PlanRole.Range)])
            }
        };

    private ITypeSymbol? FindResourceType(InvocationExpressionSyntax call, ExpressionSyntax expression)
    {
        var method = call.Expression is MemberAccessExpressionSyntax access ? access.Name : call.Expression;
        if (method is GenericNameSyntax { TypeArgumentList.Arguments.Count: 2 } generic)
        {
            expression = generic.TypeArgumentList.Arguments[1];
        }
        var type = context.ReadType(expression);
        // During binding of a missing generated receiver, the compiler can
        // expose an unsubstituted type parameter. Let linking supply the type.
        return
            type is null or { TypeKind: TypeKind.Error or TypeKind.Dynamic }
            || type.IsAnonymousType
            || SymbolExtensions.HasOpenType(type) && !context.IsPrivateTemplate
            ? null
            : type;
    }

    private static (ParameterSyntax Input, ExpressionSyntax Body)? ReadLambda(ExpressionSyntax expression)
        => SymbolExtensions.Unwrap(expression) switch
        {
            SimpleLambdaExpressionSyntax { Body: ExpressionSyntax body } lambda => (lambda.Parameter, body),
            ParenthesizedLambdaExpressionSyntax
            {
                Body: ExpressionSyntax body,
                ParameterList.Parameters.Count: 1
            } lambda => (lambda.ParameterList.Parameters[0], body),
            _ => null
        };

    private EquatableArray<ValueWrite> ReadWrites(MethodDeclarationSyntax method, ExpressionSyntax expression)
    {
        var writes = new VariableWrites(Model, method, CancellationToken);
        HashSet<ValueWrite>? values = null;
        foreach (var node in expression.DescendantNodesAndSelf())
        {
            CancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case IdentifierNameSyntax name when VariableReferences.IsVariableName(name):
                case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }:
                    Add((ExpressionSyntax)node);
                    break;
                case SingleVariableDesignationSyntax variable when VariableUse.IsAssigned(variable):
                    (values ??= []).Add(
                        new(new(variable.Identifier.ValueText, variable.Identifier.SpanStart - _methodStart)));
                    break;
            }
        }
        return values is null
            ? default
            : new(
                values
                    .OrderBy(static write => write.Value.Name, StringComparer.Ordinal)
                    .ThenBy(static write => write.Value.Declaration)
                    .ThenBy(static write => write.Member, StringComparer.Ordinal));

        void Add(ExpressionSyntax variable)
        {
            // The search with the types of the plan reports a write that a guessed type hides here.
            if (VariableUse.Read(variable, Model, includeGuesses: false, CancellationToken) is not { } uses)
            {
                return;
            }

            var type = Model.GetTypeInfo(variable, CancellationToken).Type;
            if (IsUnbound(type) || context.IsGuess(variable))
            {
                type = null;
            }
            // Only an assignment can change a reference, also one through a reference to the variable.
            if (type is { IsReferenceType: true }
                && uses.All(static use => use.Path.Length > 0 && use.Member != VariableUse.Reference))
            {
                return;
            }

            var reference = variable is IdentifierNameSyntax name
                ? VariableReferences.Find(Model, name, CancellationToken)
                : null;
            var symbol = reference is null ? Model.GetSymbolInfo(variable, CancellationToken).Symbol : null;
            var text = variable is IdentifierNameSyntax identifier
                ? identifier.Identifier.ValueText
                : ((MemberAccessExpressionSyntax)variable).Name.Identifier.ValueText;
            var value =
                symbol is IFieldSymbol or IPropertySymbol || variable is MemberAccessExpressionSyntax
                    ? new ValueReference("this." + text)
                    : new(text, reference?.Declaration - _methodStart);
            foreach (var use in uses)
            {
                if (use.Path.Length == 0)
                {
                    (values ??= []).Add(new(value));
                }
                // A property gives a copy, and code that never runs uses no member.
                else if (symbol is not IPropertySymbol
                    && (use.IsAssignment || reference is not { IsRequired: false }))
                {
                    if (type is null)
                    {
                        (values ??= []).UnionWith(writes.Defer(value, use));
                    }
                    else if (writes.IsWrite(use, type))
                    {
                        (values ??= []).Add(new(value));
                    }
                }
            }
        }
    }

    // The operands of an expression lowering copies as it is.
    private ExpressionOperandsInfo ReadOperands(ExpressionSyntax expression)
        => new(OperandInspector.ReadExpression(expression, _methodStart));

    private static bool HasSuppressedSelect(ExpressionSyntax expression)
        => expression
            is QueryExpressionSyntax
        {
            Body.SelectOrGroup: SelectClauseSyntax { Expression: PostfixUnaryExpressionSyntax selected }
        }
        && selected.IsKind(SyntaxKind.SuppressNullableWarningExpression);

    private static PlanSyntaxInfo ResourceSyntax(PlanForm form) => new() { Form = form };

    private PlanSyntaxInfo ContinuationSyntax(ParameterSyntax parameter, PlanForm form, PlanRole role)
        => new()
        {
            Form = form,
            Locals = new([Declare(parameter.Identifier, parameter.Identifier.ValueText, role, 1)])
        };

    // VariableReferences reports a variable at the position of the token that declares it.
    private PlanLocalDeclarationInfo Declare(SyntaxToken token, string name, PlanRole role, int child = -1)
        => new(name, token.SpanStart - _methodStart, role, child)
        {
            ParameterType = token.Parent is ParameterSyntax parameter ? ReadParameterType(parameter) : null
        };

    private ParameterTypeInfo? ReadParameterType(ParameterSyntax parameter)
    {
        if (Model.GetDeclaredSymbol(parameter, CancellationToken) is not { Type: { TypeKind: not TypeKind.Error } type }
            || context.IsGuess(parameter))
        {
            return null;
        }

        type = context.Substitute(type)!;
        var flow = FlowTypeInspector.Read(Model.Compilation, type);
        var containsDynamic = SymbolExtensions.ContainsDynamic(type);
        return containsDynamic || flow is { ContainsObject: true }
            ? new(GeneratedTypeNames.For(Model.Compilation).Format(type), flow) { ContainsDynamic = containsDynamic }
            : null;
    }

    private static LocationInfo At(SyntaxNode node) => LocationInfo.AtPlanSite(node.GetLocation());

    public static PlanOperationInfo Reject(SyntaxNode failing)
        => failing is FromClauseSyntax from
            ? Unsupported(from.Expression) with { FailingFrom = (Source(from.Type!), from.Identifier.Text) }
            : Unsupported(failing) with { HasFailingPattern = true };

    private static UnknownOperationInfo Unsupported(SyntaxNode node)
        => Unsupported(node, Errors.UnrecognizedPlanConstruct.Id, Source(node), node.Kind().ToString());

    private static UnknownOperationInfo Unsupported(SyntaxNode node, string descriptorId, params string[] arguments)
        => new(At(node), descriptorId, new(arguments));

    private static string Source(SyntaxNode node) => DiagnosticSource.Quote(node);

    private readonly record struct CallTarget
    {
        public StepContract? ImportedConstructor { get; init; }
        public StepIdentityInfo? Constructor { get; init; }
        public ConstructedCallInfo? ConstructorTypes { get; init; }
        public ExpressionSyntax? Receiver { get; init; }
        public string? FactoryName { get; init; }
        public FactoryReceiverInfo? Factory { get; init; }
        public string? HiddenOperation { get; init; }
        public bool IsHiddenByMember { get; init; }
        public bool CanStepBehindMemberTakeCall { get; init; }
        public bool IsRejectedByHidingStep { get; init; }
        public bool CanFallBackToFlow { get; init; }
    }
}
