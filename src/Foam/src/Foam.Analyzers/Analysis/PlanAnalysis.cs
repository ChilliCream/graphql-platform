using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks a single body against already linked callee contracts.
/// </summary>
internal sealed partial class PlanAnalysis : PlanOperationVisitor<FlowSite, FlowResult>
{
    public const string GuardedStepValueRejection = "guarded step value";

    private readonly PlanAnalysisState _state;
    private readonly ConditionAnalysis _conditions;
    private readonly ResourceAnalysis _resources;
    private readonly RecoveryAnalysis _recovery;
    private readonly CallAnalysis _calls;
    private readonly PrivatePlanBodies? _privateBodies;
    private ForEachSourceBinding? _linkedTypes;
    private bool _hasInvalidRecovery;
    private bool _hasErrorNameConflict;

    public PlanAnalysis(
        BoundPlan plan,
        CancellationToken cancellationToken,
        RecursiveAnalysisContext? recursion = null,
        bool childCannotSucceed = false,
        ForEachSourceBinding? linkedTypes = null,
        PrivatePlanBodies? privateBodies = null)
    {
        _linkedTypes = linkedTypes;
        _privateBodies = privateBodies;
        _state = recursion is null
            ? new PlanAnalysisState(plan, cancellationToken)
            : new RecursivePlanAnalysisState(plan, cancellationToken, recursion, childCannotSucceed);
        _conditions = new(_state);
        _resources = new(_state, this);
        _recovery = new(_state, this);
        _calls = new(_state, this, _conditions, _resources, _recovery);
    }

    public PlanAnalysisInfo Analyze() => Analyze(out _);

    public PlanAnalysisInfo Analyze(out bool canSucceed)
    {
        var owner = _state.Plan.Owner;
        var contract = owner.Contract;
        var body = owner.Body!;
        var state = new FlowState(body.Writes);
        var inputs = BindInputs(contract, state);
        var result = Analyze(body.Root, state, new Region(null, contract.Requires, default));
        canSucceed = result.CanSucceed;
        var hasReservedError = ValidateBody(contract, body, state, result);

        var conditions = _conditions.CheckPostconditions(contract, inputs, state, result);
        _state.IncludeDiagnostics(conditions.Diagnostics);
        ReportUncheckedResults(contract, state, result);
        // A private body emits no error contract. Only its containing operation can expose these errors.
        var hasUnnameableErrors =
            contract.PrivateOwnerArity is null && ReportUnnameableErrors(contract, result, body.Location)
            || _hasErrorNameConflict;
        var hasRejectedPlan =
            _recovery.HasNonExhaustiveErrorSwitch
            || _hasInvalidRecovery
            || hasUnnameableErrors
            || _state.Diagnostics.Any(PrivateMethodDiagnostics.RejectsPlan);
        var tree =
            hasRejectedPlan || hasReservedError ? null : PlanBuilder.Build(PlanNormalizer.Normalize(result.Node));
        var linked = CompleteContract(contract, body, state, result, conditions) with
        {
            HasRejectedPlan = hasRejectedPlan
        };
        if (hasUnnameableErrors || hasReservedError)
        {
            linked = linked with
            {
                IsInvalid = true,
                Errors = default,
                ErrorTypes = default,
                HandledChildErrors = default
            };
        }

        MessageContractValidator.Validate(
            owner.Shape,
            linked,
            body.Location,
            _state.Diagnostics,
            result.UnknownErrorCall);
        if (contract.PrivateOwnerArity is null)
        {
            ValueErrorCollision.Validate(
                linked,
                owner.Shape.ValueWithoutNullable,
                body.ValueLocation,
                _state.Diagnostics);
        }
        var shape = owner.Shape;
        SortedSet<string>? aliases = null;
        foreach (var error in linked.Errors)
        {
            GeneratedAliasMap.Collect(error, ref aliases);
        }
        foreach (var handled in linked.HandledChildErrors)
        {
            GeneratedAliasMap.Collect(handled.Name, ref aliases);
        }
        foreach (var service in linked.Services)
        {
            GeneratedAliasMap.Collect(service, ref aliases);
        }
        ReadAliases(linked.Ensures);
        ReadAliases(linked.Resources);
        ReadAliases(linked.Supplies);
        if (aliases is not null)
        {
            aliases.UnionWith(shape.ExternAliases);
            shape = shape with { ExternAliases = new(aliases) };
        }
        var output = new RecordGenerationInfo(shape, linked, tree)
        {
            Authored = body.Authored,
            CountedAnswers = new(_state.CountedAnswers),
            SelectedSteps = _state.SelectedSteps is { } selections ? new(selections) : default
        };
        return new(output, new(_state.Diagnostics))
        {
            CheckedPrivateBodies = _checkedPrivateBodies is null ? default : new(_checkedPrivateBodies),
            PrivateAnswers = _privateAnswers is null ? default : new(_privateAnswers)
        };

        void ReadAliases(EquatableArray<string> types)
        {
            foreach (var type in types)
            {
                GeneratedAliasMap.Collect(type, ref aliases);
            }
        }
    }

    internal HashSet<string>? AnalyzeWrapperErrors()
    {
        var owner = _state.Plan.Owner;
        var contract = owner.Contract;
        var body = owner.Body!;
        var state = new FlowState(body.Writes);
        BindInputs(contract, state);
        var result = Analyze(body.Root, state, new Region(null, contract.Requires, default));
        ValidateBody(contract, body, state, result);
        return
            !result.CanSucceed
            && _state.Diagnostics.Count == 0
            && !result.HasOpenErrorContract
            && !result.HasUnknownCalleeErrors
            ? result.Errors
            : null;
    }

    private FlowValue[] BindInputs(StepContract contract, FlowState state)
    {
        var body = _state.Plan.Owner.Body!;
        foreach (var captured in body.CapturedInputs)
        {
            state.AddInput(captured.Name, new FlowValue(captured.Type, valueType: captured.StaticType));
        }
        var inputs = new FlowValue[contract.Inputs.Count];
        for (var i = 0; i < inputs.Length; i++)
        {
            var input = contract.Inputs[i];
            if (input.ChildValue is { } childValue)
            {
                _state.ChildResult = new FlowValue(childValue, valueType: input.ChildResultType)
                {
                    HasDeclaredType = true
                };
            }
            inputs[i] = new FlowValue(input.Type, input.IsChild, input.StaticType);
            if (body.ParameterOffsets.Count != 0)
            {
                state.AddParameter(new(input.Name, body.ParameterOffsets[i]), inputs[i]);
            }
            else
            {
                state.AddInput(input.Name, inputs[i]);
                if (!state.IsWrittenInput(input.Name, inputs[i]))
                {
                    state.Establish(inputs[i], input.Requires);
                }
            }
        }
        return inputs;
    }

    private bool ValidateBody(StepContract contract, PlanBodyInfo body, FlowState state, FlowResult result)
    {
        var site = body.Location;
        contract = contract with { HandledChildErrors = result.HandledChildErrors };
        var hasOpenErrors =
            result.HasOpenErrorContract || (result.MessageErrorSource & MessageErrorSource.UnknownCall) != 0;
        var hasReservedError =
            body.ErrorNameTaken && (result.Errors.Count > 0 || hasOpenErrors || contract.HasFailureCase);
        if (hasReservedError)
        {
            _state.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.ReservedStepMember, site)
                    .Step(contract.DisplayName)
                    .What(string.Format(PlanAnalysis_ValidateBody_What, contract.Name))
                    .Found(PlanAnalysis_ValidateBody_Found)
                    .Guide(PlanAnalysis_ValidateBody_Guide)
                    .PlanRejection("reserved error name", contract.DisplayName)
                    .Build());
        }
        if (contract.HasChild
            && state.ChildCalls != ChildCallCount.Unknown
            && (state.ChildCalls != ChildCallCount.Once || !result.HasOpenErrors && !contract.HandlesAllChildErrors))
        {
            var child = contract.Inputs.First(static input => input.IsChild).Name;
            var diagnostic = FoamDiagnosticBuilder
                .Create(Errors.IncorrectChildExecution, site.ToLocation())
                .What(string.Format(PlanAnalysis_ValidateBody_WhatChildExecution, contract.Name, child))
                .Step(contract.DisplayName)
                .Input(child);
            if (_state.RecoversMoreThanChild)
            {
                diagnostic
                    .Found(string.Format(PlanAnalysis_ValidateBody_FoundRecoveryBeyondChild, child, child))
                    .Guide(string.Format(PlanAnalysis_ValidateBody_GuideRecoveryBeyondChild, child, contract.Name));
            }
            else
            {
                diagnostic
                    .Guide(string.Format(PlanAnalysis_ValidateBody_GuideChildCallCount, child))
                    .Avoid(PlanAnalysis_ValidateBody_Avoid);
                if (result.CanSucceed && state.ChildCalls == ChildCallCount.None)
                {
                    diagnostic.Found(PlanAnalysis_ValidateBody_FoundChildNotCalled);
                }
            }
            _state.Diagnostics.Add(diagnostic.Build());
        }
        return hasReservedError;
    }

    private bool ReportUnnameableErrors(StepContract contract, FlowResult result, LocationInfo exportSite)
    {
        var rejected = false;
        foreach (var group in result.HandledChildErrors.GroupBy(static error => error.Name, StringComparer.Ordinal))
        {
            var first = group.First();
            if (group.Any(error => !first.HasSameType(error)))
            {
                _state.Diagnostics.Add(
                    TypeNameDiagnostic.ErrorNameCollision(exportSite, contract.DisplayName, first.Name));
                rejected = true;
            }
            else if (group.Any(static error => error.CannotExportHandledType))
            {
                _state.Diagnostics.Add(
                    TypeNameDiagnostic
                        .Build(
                            exportSite.ToLocation(),
                            contract.DisplayName,
                            TypeNameDiagnostic.Inaccessible,
                            first.Name)
                        .Build());
                rejected = true;
            }
        }

        if (result.ErrorTypes is { } types)
        {
            foreach (var name in result.Errors.OrderBy(static name => name, StringComparer.Ordinal))
            {
                if (types.TryGetValue(name, out var type) && type.InaccessibleSite is { } site)
                {
                    _state.Diagnostics.Add(
                        TypeNameDiagnostic
                            .Build(site.ToLocation(), contract.DisplayName, TypeNameDiagnostic.Inaccessible, name)
                            .Build());
                    rejected = true;
                }
            }
        }
        return rejected;
    }

    private StepContract CompleteContract(
        StepContract contract,
        PlanBodyInfo body,
        FlowState state,
        FlowResult result,
        ConditionAnalysis.PostconditionResult conditions)
    {
        var hasEscapingUnknownCall = (result.MessageErrorSource & MessageErrorSource.UnknownCall) != 0;
        var privateConditions = ReadPrivateConditions(contract, conditions, out var inaccessible);
        var owner = CSharpIdentifier.GetQualifiedName(contract.Namespace, contract.Name);
        foreach (var condition in privateConditions)
        {
            if (!PrivateConditionScopes.Contains(condition.Scope, owner))
            {
                (inaccessible ??= [with(StringComparer.Ordinal)]).Add(condition.Fact);
            }
        }

        return contract with
        {
            HasUnreliableErrors =
                _state.HasUnreliableErrors
                || body.Root
                    is UnknownOperationInfo { HasFailingPattern: true }
                        or UnknownOperationInfo { FailingFrom: not null },
            IsSynchronous =
                _state is not RecursivePlanAnalysisState
                && !contract.HasChild
                && body.Authored is not null
                && CanRunSynchronously(result.Node),
            Inputs = inaccessible is null
                ? new(conditions.Inputs)
                : new(
                    conditions.Inputs.Select(input =>
                        input with { Ensures = new(input.Ensures.Where(fact => !inaccessible.Contains(fact))) }
                    )),
            PrivateConditions = privateConditions,
            Errors = PlanAnalysisState.Sorted(result.Errors),
            ErrorTypes = result.ErrorTypes is { } types
                ? new(
                    types
                        .Values.Where(type => result.Errors.Contains(type.Name))
                        .OrderBy(static type => type.Name, StringComparer.Ordinal))
                : default,
            HasUnknownCalleeErrors = result.HasUnknownCalleeErrors || hasEscapingUnknownCall,
            HasOpenErrorContract = result.HasOpenErrorContract || hasEscapingUnknownCall,
            MessageErrorSource = result.MessageErrorSource,
            HasUnknownResultFacts = result.Value.HasUnknownFacts,
            Ensures =
                inaccessible is null || inaccessible.Count == 0 || conditions.Returns.Count == 0
                    ? conditions.Returns
                    : new(conditions.Returns.Where(fact => !inaccessible.Contains(fact))),
            Resources = new(_state.Resources),
            Services = _state.Services is null ? default : new(_state.Services),
            OptionalResources = _state.OptionalResources is null ? default : new(_state.OptionalResources),
            HasUnknownServices = _state.HasUnknownServices,
            Supplies = _state.Supplied is null
                ? default
                : PlanAnalysisState.Sorted(_state.Supplied.Where(fact => inaccessible?.Contains(fact) != true)),
            PreservesChildValue = result.Value.Identity == _state.ChildResult,
            ReturnsSuccessfulChildValue =
                _state.ChildResult is not null
                && state.ResultChecks.Any(static check => check.Fact is null)
                && state.ResultChecks.All(check => check.Fact is not null || check.Names(result.Value)),
            HandledChildErrors = result.HandledChildErrors,
            RecoversChild = _state.RecoversChild
        };
    }

    private EquatableArray<(string Fact, string Scope)> ReadPrivateConditions(
        StepContract owner,
        ConditionAnalysis.PostconditionResult postconditions,
        out HashSet<string>? importedConditions)
    {
        importedConditions = null;
        HashSet<(string Fact, string Scope)>? conditions = null;
        foreach (var proof in _state.AnswerProofs)
        {
            foreach (var scope in proof.PrivateScopes)
            {
                Include((proof.Fact, scope));
            }
        }
        foreach (var condition in _state.ClosedPrivateConditions ?? [])
        {
            Include(condition);
        }
        var calls = _privateCalls is null ? _state.Plan.Calls : _state.Plan.Calls.Concat(_privateCalls);
        foreach (var call in calls)
        {
            if (call.Contract is not { } contract)
            {
                continue;
            }

            foreach (var condition in contract.CallerPrivateConditions)
            {
                Include(condition);
            }
            foreach (var condition in contract.PrivateConditions)
            {
                if (Include(condition) && contract.IsReferenced)
                {
                    (importedConditions ??= [with(StringComparer.Ordinal)]).Add(condition.Fact);
                }
            }
        }
        return conditions is null
            ? owner.PrivateConditions
            : new(
                conditions
                    .OrderBy(static entry => entry.Fact, StringComparer.Ordinal)
                    .ThenBy(static entry => entry.Scope, StringComparer.Ordinal));

        bool Include((string Fact, string Scope) condition)
        {
            if (!postconditions.Returns.Contains(condition.Fact)
                && !postconditions.Inputs.Any(input => input.Ensures.Contains(condition.Fact))
                && _state.Supplied?.Contains(condition.Fact) != true)
            {
                return false;
            }
            (conditions ??= [.. owner.PrivateConditions]).Add(condition);
            return true;
        }
    }

    private bool CanRunSynchronously(PlanOperationInfo node)
    {
        switch (node.FlowKind)
        {
            case Call
                when node.FlowChildren.Count == 0
                    && node
                        is CallOperationInfo
                    {
                        CallIndex: >= 0,
                        Target: { Arity: 0, HasAuthoredStepInterface: false } target
                    } call:
                if (_state.Plan.GetBinding(call).Imported)
                {
                    return false;
                }
                return target.IsSynchronous;
            case Bind or Do or From or Where or Sequence or ForEach or Validate:
                foreach (var child in node.FlowChildren)
                {
                    if (!CanRunSynchronously(child))
                    {
                        return false;
                    }
                }
                return node.FlowChildren.Count > 0;
            case Select or Let or Ok or Fail or ResultCall:
                return true;
            default:
                return false;
        }
    }

    internal FlowResult Analyze(PlanOperationInfo operation, FlowState state, Region region)
    {
        if (_linkedTypes is not null
            && operation is ForEachOperationInfo { LinkedSource: { } source } loop
            && _linkedTypes.ReadItem(source, state) is { } item)
        {
            operation = loop with
            {
                ItemType = item.Name ?? loop.ItemType,
                ItemStaticType = item.Type,
                HasDeclaredItemType = item.IsDeclared
            };
        }

        var result = AnalyzeCore(operation, state, region);
        result.SuccessEnd ??= operation.Location;
        var target = operation is CallOperationInfo call
            ? OpenConditions.Close(call, _state.Plan.GetBinding(call), state, out _)
            : null;
        if (target?.PrivateOwnerArity is not null && _privateBodies is not null)
        {
            target = target with { Errors = new(result.Errors.OrderBy(static error => error, StringComparer.Ordinal)) };
        }
        return RecordSite(operation, result, target);
    }

    internal FlowResult AnalyzeContinuation(
        PlanOperationInfo operation,
        FlowState state,
        Region region,
        FlowResult source)
    {
        if (source.CanSucceed || _state.IsUnreachableContinuation)
        {
            return Analyze(operation, state, region);
        }

        // Keep the syntax and binding diagnostics for lowering. Flow checks on a continuation
        // that cannot run must not use provisional contracts or require unreachable facts.
        var firstDiagnostic = _state.Diagnostics.Count;
        _state.IsUnreachableContinuation = true;
        try
        {
            var result = Analyze(operation, state, region);
            if (_state is RecursivePlanAnalysisState)
            {
                for (var i = _state.Diagnostics.Count - 1; i >= firstDiagnostic; i--)
                {
                    var id = _state.Diagnostics[i].DescriptorId;
                    if (!Errors.IsPlanBindingError(id) && id != Errors.UnknownErrorType.Id)
                    {
                        _state.Diagnostics.RemoveAt(i);
                    }
                }
            }
            return result;
        }
        finally
        {
            _state.IsUnreachableContinuation = false;
        }
    }

    private FlowResult AnalyzeCore(PlanOperationInfo operation, FlowState state, Region region)
    {
        _state.CancellationToken.ThrowIfCancellationRequested();
        return operation.Accept(this, new(state, region));
    }

    private FlowResult AnalyzeFail(FailOperationInfo fail)
    {
        var failure = FlowResult.Leaf(Fail, fail.Type);
        if (fail.Syntax?.Form == PlanForm.MappedErrorThrow)
        {
            failure.CanSucceed = false;
            return failure;
        }
        var isMapped = fail.Syntax?.Form is PlanForm.MappedError or PlanForm.ConvertedMappedErrorArm;
        var canUnwrapFailure = isMapped && fail.ErrorType?.CanContainBoxedFailure == true;
        if (isMapped && (fail.Type is null || canUnwrapFailure))
        {
            RecoveryAnalysis.OpenMappedContract(failure);
        }
        if (fail.Type is null && !isMapped)
        {
            _state.Diagnostics.Add(
                ErrorTypeDiagnostic
                    .At(
                        fail.Location.ToLocation(),
                        _state.Plan.Owner.Contract.DisplayName,
                        fail.Source ?? PlanAnalysis_AnalyzeFail_ErrorExpression,
                        fail.ObservedErrorType,
                        null)
                    .Build());
        }
        else if (fail.Type is { } name)
        {
            failure.Errors.Add(name);
            if (fail.ErrorType is { } type)
            {
                failure.AddErrorType(type.AtExposure(_state.ContainingStep.Shape.Visibility, fail.Location));
            }
        }
        _recovery.IncludeAliasedFailures(failure, fail.MappedSourceBinding, canUnwrapFailure ? null : fail.ErrorType);
        failure.CanSucceed = false;
        return failure;
    }

    internal static FlowValue? ReadValue(ValueExpressionInfo? expression, ValueReference? variable, FlowState state)
    {
        if (expression is null)
        {
            return state.Lookup(variable);
        }

        if (expression.TupleItems.Count != 0 && state.HasResultChecks)
        {
            return new FlowValue(expression.Type?.DisplayName, valueType: expression.Type)
            {
                HasDeclaredType = expression.Type is { HasIncompleteIdentity: false },
                ResultTupleItems = expression
                    .TupleItems.Select(item => ReadValue(item, null, state) ?? new(null))
                    .ToArray()
            };
        }
        var original = state.Lookup(expression.Binding);
        if (expression.Type is not { } type)
        {
            return expression.ExcludesNull ? original?.WithoutNull() : original;
        }
        if (original is null)
        {
            return new FlowValue(type.DisplayName, valueType: type) { HasDeclaredType = !type.HasIncompleteIdentity };
        }

        // An upcast or a downcast is a reference conversion, so both keep the value. A cast from dynamic can run
        // a conversion that a type declares.
        var preservesIdentity =
            expression.PreservesIdentity
            ?? original.StaticType is { } source
                && (source.CanPassTo(type) || !source.IsDynamic && type.CanPassTo(source));
        return original.WithType(type, preservesIdentity);
    }

    private FlowResult AnalyzeForEach(ForEachOperationInfo operation, FlowState state, Region region)
    {
        var iteration = state.Fork();
        var item = new FlowValue(operation.ItemType, valueType: operation.ItemStaticType)
        {
            HasDeclaredType = operation.HasDeclaredItemType,
            CertainType = operation.ItemStaticType?.DisplayName
        };
        var source = state.HasResultChecks ? state.Lookup(operation.SourceBinding) : null;
        if (source is not null)
        {
            if (source.ResultElement is { } element)
            {
                item.ResultElement = element.ResultElement;
                iteration.AliasResultChecks(element, item);
            }
            iteration.LinkIterationChecks(source, item);
        }
        iteration.Bind(operation, item);
        SortedSet<string>? resources = null;
        var body = operation.IsParallel
            ? _resources.AnalyzeConcurrentBranch(operation.Children[0], iteration, region, out resources)
            : Analyze(operation.Children[0], iteration, region);
        if (operation.IsParallel)
        {
            CheckParallelLoop(operation, body.Node, resources);
        }
        if (iteration.ChildCalls != state.ChildCalls)
        {
            state.InvalidateChildCalls();
        }

        var result = new FlowResult(
            new FlowValue(ReadType(body.Value.Type))
            {
                HasDeclaredType = body.Value.HasDeclaredType,
                CertainType = ReadType(body.Value.CertainType)
            },
            FlowOperationInfo.Create(operation.Kind, operation.Binding, new([body.Node])));
        result.Include(body);
        var entry = state.ResultCheckIdentities();
        if (source is not null)
        {
            state.DropCompletedIterationChecks(source, body.CanSucceed ? iteration : null);
        }
        if (body.CanSucceed)
        {
            foreach (var check in iteration.ResultChecks)
            {
                if (entry?.Contains(check.Identity) == true)
                {
                    continue;
                }

                // The new list represents only the checks introduced by this loop.
                if (operation.Syntax?.Form != PlanForm.ForEachUnit
                    && check.NamesResult(body.Value))
                {
                    result.Value.ResultElement ??= new FlowValue(body.Value.Type);
                    state.RequireResult(check.Alias(body.Value, result.Value.ResultElement));
                }
                else
                {
                    state.RequireResult(check);
                }
            }
        }
        return result;

        string? ReadType(string? value)
            => operation.Syntax?.Form == PlanForm.ForEachUnit
                ? ForEachTypes.Unit
                : ForEachTypes.Result(
                    operation.BodyType
                        ?? value
                        ?? (!body.CanSucceed && body.Value.Type is null ? ForEachTypes.Unit : null),
                    operation.Syntax?.Form == PlanForm.ForEachArray);
    }

    private void CheckParallelLoop(ForEachOperationInfo loop, PlanOperationInfo body, SortedSet<string>? resources)
    {
        var call = $"ParallelForEach({loop.SourceText}, ...)";
        if (CanRunSynchronously(body))
        {
            var step = _state.Plan.Owner.Contract.DisplayName;
            _state.Diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.ParallelForEachWithoutAsynchronousWork, loop.Location)
                    .What(string.Format(PlanAnalysis_CheckParallelLoop_What, call, step))
                    .Found(
                        string.Format(
                            PlanAnalysis_CheckParallelLoop_Found,
                            _state.AuthoredText(loop.Children[0].Location)))
                    .Guide(PlanAnalysis_CheckParallelLoop_Guide)
                    .Step(step)
                    .Build());
        }
        // Items that never suspend do not overlap, so only an asynchronous body can share a resource.
        else if (resources is not null)
        {
            _resources.ReportSharedResources(loop, call, resources);
        }
    }

    private FlowResult AnalyzeWhen(WhenOperationInfo operation, FlowState state, Region region)
    {
        var skipped = state.Fork();
        skipped.PathStart = operation.Location;
        var conditional = state.Fork();
        conditional.PathStart = operation.Children[0].Location;
        var nullTests = ReadNullTests(operation.NullTests, operation.UnresolvedOperands, state);
        ApplyNullTests(skipped, nullTests, 1);
        ApplyNullTests(conditional, nullTests, 0);
        var work = Analyze(operation.Children[0], conditional, region);
        state.Intersect(conditional);
        if (skipped.HasResultChecks || state.HasResultChecks)
        {
            if (work.CanSucceed)
            {
                skipped.MarkSkippedWhen(operation.Location, conditional);
            }
            state.ClearResultChecks();
            state.IncludeResultChecks(skipped);
        }
        if (work.CanSucceed)
        {
            state.IncludeResultChecks(conditional, conditional.PathStart);
        }
        var skip = FlowResult.Leaf(When);
        skip.SuccessEnd = operation.Location;
        state.RecordPaths([(skipped, skip), (conditional, work)], skip.Value);
        work.CanSucceed = true;
        work.Value = new(ForEachTypes.Unit) { CertainType = ForEachTypes.Unit };
        work.Node = FlowOperationInfo.Create(When, null, new([work.Node]));
        return work;
    }

    private FlowResult AnalyzeIfNull(IfNullOperationInfo operation, FlowState state, Region region)
    {
        var source = Analyze(operation.Children[0], state, region);
        var failure = AnalyzeContinuation(operation.Children[1], state, region, source);
        if (source.CanSucceed)
        {
            source.Include(failure);
        }
        source.Value = source.Value.WithoutNull();
        source.Node = FlowOperationInfo.Create(IfNull, null, new([source.Node, failure.Node]));
        return source;
    }

    private FlowResult AnalyzeSequence(SequenceOperationInfo operation, FlowState state, Region region)
    {
        using var scope = state.EnterScope();
        var result = FlowResult.Leaf(Sequence);
        var nodes = new List<PlanOperationInfo>(operation.Children.Count);
        foreach (var child in operation.Children)
        {
            var part = AnalyzeContinuation(child, state, region, result);
            if (result.CanSucceed)
            {
                result.Include(part);
                result.CanSucceed = part.CanSucceed;
                result.Value = part.Value;
                result.SuccessEnd = part.SuccessEnd;
            }
            nodes.Add(part.Node);
        }
        result.Node = FlowOperationInfo.Create(Sequence, null, new(nodes));
        return result;
    }

    private FlowResult AnalyzeBind(ContinuationOperationInfo operation, FlowState state, Region region)
    {
        var source = Analyze(operation.Children[0], state, region);
        using var scope = state.EnterScope();
        if (operation.IsTupleBinding && operation.Syntax is { } syntax)
        {
            BindTuple(state, source.Value, syntax);
        }
        else
        {
            state.Bind(operation, source.Value);
        }
        var next = AnalyzeContinuation(operation.Children[1], state, region, source);
        if (source.CanSucceed)
        {
            source.Include(next);
            source.CanSucceed = next.CanSucceed;
            source.SuccessEnd = next.SuccessEnd;
        }
        if (operation.Kind == Bind)
        {
            source.Value = next.Value;
        }
        source.Node = FlowOperationInfo.Create(operation.Kind, operation.Binding, new([source.Node, next.Node]));
        return source;
    }

    private FlowResult AnalyzeRecovery(RecoveryOperationInfo operation, FlowState state, Region region)
    {
        var flow = _recovery.Analyze(operation, state, region);
        if (operation is { Handler.Name: "OrElse", Binding: not null }
            && flow.Node.FlowChildren is { Count: 2 } children)
        {
            ValidateResult(children[1], children[0]);
        }
        // The answer after OrElse is not the one that the leaf gave. This also holds where the handler cannot run, so
        // that a proof does not come and go with the errors of the leaf.
        if (operation.Handler.Name == "OrElse" && flow.Value.HasAnswerProofs)
        {
            var previous = flow.Value;
            flow.Value = previous.Replace();
            state.AliasResultChecks(previous, flow.Value);
        }
        return flow;
    }

    private void ValidateResult(PlanOperationInfo node, PlanOperationInfo source)
    {
        if (node.FlowKind == Choice)
        {
            foreach (var child in node.FlowChildren)
            {
                ValidateResult(child, source);
            }
            return;
        }
        if (node.Syntax?.Form == PlanForm.Pattern)
        {
            ValidateResult(node.FlowChildren[node.FlowChildren.Count - 1], source);
            return;
        }
        if (node is FlowOperationInfo)
        {
            return;
        }

        var unsupported = node as UnknownOperationInfo;
        var bareError = unsupported?.DescriptorId == Errors.ErrorFromOrElse.Id;
        var expected = source.StaticValueType;
        if (!bareError
            && (
                expected is not { HasIncompleteIdentity: false, ContainsTypeParameter: false }
                || node.StaticValueType is not { HasIncompleteIdentity: false, ContainsTypeParameter: false } actual
                || actual.IsSameType(expected)))
        {
            return;
        }

        _hasInvalidRecovery = true;
        var value =
            expected?.AuthoredName
            ?? source.ValueType?.Replace("global::", "")
            ?? PlanAnalysis_ValidateResult_SourceResultType;
        _state.Diagnostics.Add(
            HandlerRules
                .InvalidOrElse(
                    node.Location.ToLocation(),
                    bareError ? unsupported!.Arguments[0] : _state.AuthoredText(node.Location) ?? node.Kind.ToString(),
                    _state.Plan.Owner.Contract.DisplayName,
                    value)
                .Build());
    }

    private FlowResult AnalyzeBranches(ChoiceOperationInfo operation, FlowState state, Region region)
    {
        foreach (var variable in operation.ConditionVariables)
        {
            var value = ReadProjectedValue(variable, state);
            state.BindConditionVariable(variable.Syntax!.Locals[0], value);
            if (state.HasResultChecks
                && variable.ResultCheckSubject is { } subject
                && state.Lookup(subject) is { StaticType: { IsReferenceType: true, IsDynamic: false } } original)
            {
                state.AliasResultChecks(original, value, includeChild: false);
            }
        }

        using var scope = state.EnterScope();
        if (operation.Binding is not null)
        {
            var selector = ReadValue(operation.Projection, operation.Name, state) ?? new FlowValue(null);
            state.Bind(operation, selector);
        }
        var branches = new List<(FlowState, FlowResult)>(operation.Children.Count);
        var possible = _recovery.GetFailure(operation.FailureBinding);
        var sourceFailures = possible;
        var proofs = ReadAnswerProofs(operation, state);
        var nullTests = ReadNullTests(operation.NullTests, operation.UnresolvedOperands, state);
        for (var i = 0; i < operation.Children.Count; i++)
        {
            var child = operation.Children[i];
            var branch = state.Fork();
            branch.PathStart = child.Location;
            ApplyNullTests(branch, nullTests, i);

            foreach (var (test, proof) in proofs)
            {
                if (test.Branch == (i == 0))
                {
                    if (proof.ResultOnly)
                    {
                        branch.EstablishResultCheck(proof.Subject, new([proof.Fact]));
                    }
                    else
                    {
                        branch.Establish(proof.Subject, new([proof.Fact]));
                    }
                    CountAnswer(test.Source, proof);
                }
            }
            if (operation.FailureBinding is not { } binding || possible is null)
            {
                branches.Add((branch, Analyze(child, branch, region)));
                continue;
            }

            var pattern = operation.ErrorPatterns[i];
            var matches = possible with
            {
                Errors = possible.Errors.Where(error => error.Type is null || pattern.CanMatch(error.Type)).ToArray()
            };
            branches.Add((branch, _recovery.AnalyzeHandler(child, branch, region, binding, matches)));
            possible = possible with
            {
                Errors = possible
                    .Errors.Where(error =>
                        error.Type is null ? !pattern.CoversAll || pattern.HasGuard : !pattern.Covers(error.Type)
                    )
                    .ToArray()
            };
        }
        if (possible is not null && operation.NonExhaustiveErrorSwitch is { } site)
        {
            _recovery.ReportNonExhaustiveSwitch(site, possible);
            if (sourceFailures is
                {
                    HasOpenErrors: false,
                    HasUnknownErrors: false,
                    HasOpenErrorContract: false,
                    MessageErrorSource: MessageErrorSource.None
                })
            {
                foreach (var error in sourceFailures.Errors)
                {
                    if (error.Type is { } type
                        && !operation.ErrorPatterns.Any(pattern => pattern.CanMatchDeclaredCase(type)))
                    {
                        _hasInvalidRecovery = true;
                        _state.Diagnostics.Add(
                            HandlerRules
                                .IncompleteSwitch(
                                    site.ToLocation(),
                                    _state.Plan.Owner.Contract.DisplayName,
                                    sourceFailures.Handler,
                                    _state.AuthoredText(sourceFailures.Source) ?? PlanAnalysis_AnalyzeBranches_Source,
                                    error.Name.Replace("global::", ""))
                                .Build());
                    }
                }
            }
        }
        var joined = Join(Choice, name: null, state, branches);
        if (possible is not null
            && (possible.MessageErrorSource & MessageErrorSource.UnknownCall) != 0
            && !operation.ErrorPatterns.Any(static pattern => pattern.CoversAll && !pattern.HasGuard))
        {
            // Typed and guarded arms alone cannot close an unknown source contract.
            joined.MessageErrorSource |= MessageErrorSource.UnknownCall;
            joined.UnknownErrorCall ??= possible.UnknownErrorCall;
        }
        return joined;
    }

    private List<(AnswerTestInfo Test, AnswerProof Proof)> ReadAnswerProofs(
        ChoiceOperationInfo operation,
        FlowState state)
    {
        var proofs = new List<(AnswerTestInfo Test, AnswerProof Proof)>();
        // Both branches can test the same call, which is bound once.
        foreach (var tests in operation.Tests.GroupBy(static test => (test.Name, test.Call)))
        {
            var (name, call) = tests.Key;
            foreach (var proof in (call is { } span ? ReadAnswer(span, state) : state.Lookup(name)?.AnswerProofs) ?? [])
            {
                proofs.AddRange(tests.Where(test => test.Answer == proof.When).Select(test => (test, proof)));
            }
        }
        return proofs.Count == 0 || HasBooleanOperands(operation.UnresolvedOperands, state) ? proofs : [];
    }

    private List<(NullTestInfo Test, FlowValue Value)>? ReadNullTests(
        EquatableArray<NullTestInfo> tests,
        EquatableArray<TextSpan> unresolvedOperands,
        FlowState state)
    {
        if (!state.HasResultChecks || tests.Count == 0 || !HasBooleanOperands(unresolvedOperands, state))
        {
            return null;
        }

        List<(NullTestInfo, FlowValue)>? known = null;
        foreach (var test in tests)
        {
            if (state.Lookup(test.Variable) is { StaticType.IsDynamic: false } value
                && (test.Comparison is not { } comparison || _linkedTypes?.IsNullComparison(comparison, state) == true)
                && (
                    test.TypeMatch is not { } match
                    || _linkedTypes?.CoversNonNullValues(match.Subject, match.Type, state) == true))
            {
                (known ??= []).Add((test, value));
            }
        }
        return known;
    }

    private static void ApplyNullTests(FlowState state, List<(NullTestInfo Test, FlowValue Value)>? tests, int branch)
    {
        if (tests is null)
        {
            return;
        }

        foreach (var (test, value) in tests)
        {
            if (test.AppliesTo(branch))
            {
                state.ExemptNullResult(value);
            }
        }
    }

    private bool HasBooleanOperands(EquatableArray<TextSpan> operands, FlowState state)
        => operands.All(operand =>
            _linkedTypes?.ReadValue(operand, state).Type is { IsBuiltInValue: true, Name: "global::System.Boolean" }
        );

    private List<AnswerProof>? ReadAnswer(TextSpan call, FlowState state)
    {
        List<AnswerProof>? proofs = null;
        foreach (var closed in _state.Plan.Owner.Body!.ClosedAnswers)
        {
            if (closed.Authored.Call == call && state.Lookup(closed.Subject) is { } subject)
            {
                var authored = _state.Plan.Owner.Body.Authored!.Method.Substring(call.Start, call.Length);
                (proofs ??= []).Add(
                    new(subject, closed.Fact, When: true, authored)
                    {
                        MethodCall = closed.Authored,
                        PrivateScopes = closed.PrivateScopes
                    });
            }
        }
        proofs ??= _linkedTypes?.ReadAnswer(call, state);
        if (proofs is not null)
        {
            if (_privateBodies is not null)
            {
                var owner = _state.Plan.Owner.Contract.Identity;
                for (var i = 0; i < proofs.Count; i++)
                {
                    proofs[i] = proofs[i] with { MethodOwner = owner };
                }
            }
            _state.AnswerProofs.AddRange(proofs);
        }
        return proofs;
    }

    internal static FlowResult Join(
        PlanOperationKind kind,
        string? name,
        FlowState state,
        List<(FlowState State, FlowResult Result)> branches)
    {
        var combined = FlowResult.Leaf(kind, name);
        var nodes = new List<PlanOperationInfo>(branches.Count);
        combined.CanSucceed = false;
        HashSet<string>? common = null;
        var differentValues = false;
        foreach (var (path, part) in branches)
        {
            nodes.Add(part.Node);
            combined.Include(part);
            if (!part.CanSucceed)
            {
                continue;
            }

            var facts = part.Value.HasUnknownFacts ? (EquatableArray<string>?)null : path.Facts(part.Value);
            if (!combined.CanSucceed)
            {
                combined.CanSucceed = true;
                combined.Value = part.Value;
                common = facts is { } established ? new(established, StringComparer.Ordinal) : null;
                state.Adopt(path);
            }
            else
            {
                differentValues |= combined.Value.Identity != part.Value.Identity;
                if (facts is { } established)
                {
                    if (common is null)
                    {
                        common = new(established, StringComparer.Ordinal);
                    }
                    else
                    {
                        common.IntersectWith(established);
                    }
                }
                state.Intersect(path);
            }
        }
        if (differentValues)
        {
            // The first branch names the type. It is certain only when C# guesses the type of no branch.
            var isCertain = branches.All(static branch =>
                !branch.Result.CanSucceed || branch.Result.Value.CertainType is not null
            );
            combined.Value = new FlowValue(combined.Value.Type, valueType: isCertain ? combined.Value.StaticType : null)
            {
                HasUnknownFacts = common is null,
                HasDeclaredType = branches.All(static branch =>
                    !branch.Result.CanSucceed || branch.Result.Value.HasDeclaredType
                ),
                CertainType = isCertain ? combined.Value.CertainType : null
            };
            if (common is not null)
            {
                state.Establish(combined.Value, new(common));
            }
        }

        state.ClearResultChecks();
        foreach (var (path, part) in branches)
        {
            if (part.CanSucceed)
            {
                state.IncludeResultChecks(path, path.PathStart, part.Value, combined.Value);
            }
        }
        state.RecordPaths(branches, combined.Value);
        combined.Node = FlowOperationInfo.Create(kind, name, new(nodes));
        return combined;
    }

    private FlowResult AnalyzeUnsupported(UnknownOperationInfo operation)
    {
        var step = _state.Plan.Owner.Contract.DisplayName;
        if (operation.HasFailingPattern || operation.FailingFrom is not null)
        {
            return _state.Reject(
                FailingPattern.Reject(
                    operation.Location.ToLocation(),
                    step,
                    operation.Arguments[0],
                    operation.FailingFrom));
        }
        if (operation.DescriptorId == Errors.UnrecognizedPlanConstruct.Id)
        {
            if (operation.ConditionNameCollision is { } collision)
            {
                return _state.Reject(TypeNameDiagnostic.BuildCollision(operation.Location, step, collision));
            }
            return operation.MissingMapErrorSwitchType
                ? _state.Reject(
                    FoamDiagnosticBuilder
                        .Create(Errors.UnrecognizedPlanConstruct, operation.Location)
                        .Step(step)
                        .What(string.Format(PlanAnalysis_AnalyzeUnsupported_What, step, operation.Arguments[0]))
                        .Found(PlanAnalysis_AnalyzeUnsupported_Found)
                        .Guide(PlanAnalysis_AnalyzeUnsupported_Guide))
                : _state.UnsupportedExpression(
                    operation,
                    operation.Arguments[0],
                    operation.Arguments[1],
                    operation.HandwrittenConstructorRejection);
        }
        if (operation.DescriptorId == Errors.ErrorFromOrElse.Id)
        {
            // The recovery node has the linked source type needed for the diagnostic.
            return FlowResult.Leaf(Unknown);
        }

        var args = operation.Arguments;
        if (operation.DescriptorId == Errors.TypeCannotBeNamed.Id)
        {
            return _state.Reject(TypeNameDiagnostic.Build(operation.Location.ToLocation(), step, args[0], args[1]));
        }
        var rule = Errors.GetDescriptor(operation.DescriptorId);
        if (rule == Errors.NestingLimit
            && _state.Plan.Owner.Contract.Identity is { PrivateOwnerArity: not null } identity
            && !(_privateNestingLimits ??= []).Add(identity))
        {
            return FlowResult.Leaf(Unknown);
        }
        var diagnostic = FoamDiagnosticBuilder.Create(rule, operation.Location).Step(step);
        return _state.Reject(
            rule.Id switch
            {
                "FOAM213" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatDynamicComposition, step, args[0]))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundDynamicComposition, args[0]))
                    .Guide(
                        string.Format(
                            PlanAnalysis_AnalyzeUnsupported_GuideDynamicComposition,
                            _state.Plan.Owner.Contract.Value))
                    .Avoid(PlanAnalysis_AnalyzeUnsupported_AvoidDynamicComposition),
                "FOAM215" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatObjectInitializer, step, args[0]))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundObjectInitializer, args[1], args[2]))
                    .Guide(PlanAnalysis_AnalyzeUnsupported_GuideObjectInitializer)
                    .Avoid(PlanAnalysis_AnalyzeUnsupported_AvoidObjectInitializer),
                "FOAM216" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatWrongConstructor, args[0], step))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundWrongConstructor, args[1], args[2]))
                    .Guide(string.Format(PlanAnalysis_AnalyzeUnsupported_GuideWrongConstructor, args[2])),
                "FOAM218" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatNestingLimit, step))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundNestingLimit, args[0], args[1]))
                    .Guide(PlanAnalysis_AnalyzeUnsupported_GuideNestingLimit),
                "FOAM219" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatUnsupportedQueryClause, step, args[0]))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundUnsupportedQueryClause, args[1]))
                    .Guide(PlanAnalysis_AnalyzeUnsupported_GuideUnsupportedQueryClause),
                "FOAM221" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatWrongFlowOverload, args[0], step))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundWrongFlowOverload, args[1]))
                    .FixWithMessage(
                        args[3],
                        string.Format(PlanAnalysis_AnalyzeUnsupported_FixWrongFlowOverload, args[2])),
                "FOAM229" => diagnostic
                    .Input("failure")
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatIfNullFailure, step, args[0]))
                    .Found(PlanAnalysis_AnalyzeUnsupported_FoundIfNullFailure)
                    .Guide(PlanAnalysis_AnalyzeUnsupported_GuideIfNullFailure),
                "FOAM401" or "FOAM205" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatGuardedStepValue, args[0], step, args[1]))
                    .Found(PlanAnalysis_AnalyzeUnsupported_FoundGuardedStepValue)
                    .Guide(args[2])
                    .PlanRejection(GuardedStepValueRejection, step),
                "FOAM306" => diagnostic
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatDirectErrorUse, args[0], step, args[1]))
                    .Guide(string.Format(PlanAnalysis_AnalyzeUnsupported_GuideDirectErrorUse, args[1])),
                "FOAM510" => diagnostic
                    .Input(args[0])
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatResourceCallback, step, args[0]))
                    .Found(string.Format(PlanAnalysis_AnalyzeUnsupported_FoundResourceCallback, args[1]))
                    .Guide(PlanAnalysis_AnalyzeUnsupported_GuideResourceCallback),
                "FOAM511" => diagnostic
                    .Input("onCancellation")
                    .What(string.Format(PlanAnalysis_AnalyzeUnsupported_WhatCancellationHandler, step, args[0]))
                    .Found(PlanAnalysis_AnalyzeUnsupported_FoundCancellationHandler)
                    .Guide(PlanAnalysis_AnalyzeUnsupported_GuideCancellationHandler),
                _ => diagnostic.What(
                    string.Format(PlanAnalysis_AnalyzeUnsupported_What, step, operation.Kind.ToString()))
            });
    }
}
