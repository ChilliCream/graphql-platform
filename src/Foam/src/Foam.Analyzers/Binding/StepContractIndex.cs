using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Resolves local step identities and projects the candidates visible to each plan.
/// </summary>
internal sealed class StepContractIndex
{
    private readonly Dictionary<StepIdentityInfo, StepContract>? _index;
    private readonly EquatableArray<StepContract> _contracts;
    private readonly bool _hasGenericSteps;

    public StepContractIndex(EquatableArray<StepContract> contracts, CancellationToken cancellationToken)
    {
        _contracts = contracts;
        if (contracts.Count > 4)
        {
            _index = [with(contracts.Count)];
        }
        foreach (var contract in contracts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _index?[contract.Identity] = contract;
            _hasGenericSteps |= contract.Arity != 0;
        }
    }

    public (EquatableArray<StepContract> Contracts, EquatableArray<string> Namespaces) GetCandidates(
        CallDependencies dependencies,
        ImmutableHashSet<string> factoryNamespaces,
        StepContractIndex? completed)
    {
        ImmutableArray<StepContract>.Builder? matches = null;
        StepContract? first = null;
        foreach (var identity in dependencies.Targets)
        {
            if (!_hasGenericSteps && identity.Arity != 0)
            {
                continue;
            }
            var contract = completed?.FindContract(identity) ?? FindContract(identity);
            if (contract is null)
            {
                continue;
            }
            if (first is null)
            {
                first = contract;
            }
            else
            {
                (matches ??= CreateMatches(first)).Add(contract);
            }
        }
        var contracts =
            matches is not null ? new EquatableArray<StepContract>(matches.ToImmutable())
            : first is not null ? new(ImmutableArray.Create(first)) : default;

        ImmutableArray<string>.Builder? namespaces = null;
        foreach (var ns in dependencies.FactoryNamespaces)
        {
            if (factoryNamespaces.Contains(ns))
            {
                (namespaces ??= ImmutableArray.CreateBuilder<string>(dependencies.FactoryNamespaces.Count)).Add(ns);
            }
        }
        return (contracts, namespaces is null ? default : new(namespaces.DrainToImmutable()));
    }

    public StepContract? Resolve(CallOperationInfo call, DeclarationInfo owner, out bool ambiguous)
    {
        if (call.PrivateStep is { } privateStep)
        {
            ambiguous = false;
            return privateStep;
        }

        ambiguous = call.HasAmbiguousFactory;
        if (ambiguous)
        {
            return null;
        }
        if (call.Constructor is { } constructor)
        {
            return call.Imported ?? FindContract(constructor);
        }
        if (call.Extension is { } extension)
        {
            return extension.Target is { } target ? FindContract(target) : call.Imported;
        }
        if (call.Overload is { } overload)
        {
            ambiguous = overload.Tied.Count != 0;
            return overload.Selected is { } selected ? call.Imported ?? FindContract(selected) : null;
        }
        if (call.FactoryName is not { } name)
        {
            return null;
        }

        var match = call.Imported;
        StepContract? invalid = null;
        var multipleInvalid = false;
        if (call.FactoryReceiver is { } receiver)
        {
            match = Match(receiver, match, out ambiguous);
        }
        else
        {
            foreach (var import in owner.Body!.Imports)
            {
                match = Match(import.Receiver, match, out ambiguous);
                if (ambiguous)
                {
                    break;
                }
            }
        }
        return match ?? (!ambiguous && !multipleInvalid && call.BoundStepHelper is null ? invalid : null);

        StepContract? Match(FactoryReceiverInfo scope, StepContract? current, out bool multiple)
        {
            multiple = false;
            if (!scope.CanContainSourceFactory)
            {
                return current;
            }
            var min = call.FactoryArity ?? 0;
            var max = call.FactoryArity ?? (_hasGenericSteps ? StepIdentityInfo.MaximumArity : 0);
            for (var arity = min; arity <= max; arity++)
            {
                if (FindContract(new(scope.Namespace, name, arity)) is not { } candidate
                    || ReferenceEquals(candidate, current))
                {
                    continue;
                }
                if (candidate.IsInvalid)
                {
                    multipleInvalid |= invalid is not null && !ReferenceEquals(candidate, invalid);
                    invalid = candidate;
                    continue;
                }
                if (current is not null)
                {
                    multiple = true;
                    return null;
                }
                current = candidate;
            }
            return current;
        }
    }

    public EquatableArray<StepIdentityInfo> GetAmbiguousFactories(CallOperationInfo call, DeclarationInfo owner)
    {
        if (call.Overload is { } overload)
        {
            return new(DiagnosticChoices.Sort(overload.Tied, owner.Contract.Namespace));
        }
        var matches = call.AmbiguousFactories.ToList();
        if (call.Imported is { } imported)
        {
            matches.Add(imported.Identity);
        }
        if (call.FactoryName is { } name)
        {
            var scopes = call.FactoryReceiver is { } receiver
                ? new[] { receiver }
                : owner.Body!.Imports.Select(static item => item.Receiver);
            foreach (var scope in scopes.Where(static scope => scope.CanContainSourceFactory))
            {
                var min = call.FactoryArity ?? 0;
                var max = call.FactoryArity ?? StepIdentityInfo.MaximumArity;
                for (var arity = min; arity <= max; arity++)
                {
                    if (FindContract(new(scope.Namespace, name, arity)) is { IsInvalid: false } step)
                    {
                        matches.Add(step.Identity);
                    }
                }
            }
        }
        return new(DiagnosticChoices.Sort(matches, owner.Contract.Namespace));
    }

    public EquatableArray<DiagnosticInfo> SuggestRepairs(
        ImmutableArray<EquatableArray<DiagnosticInfo>> groups,
        EquatableArray<StepContract> declared,
        StepCallers callers,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<DiagnosticInfo>();
        var reported = new HashSet<Location>();
        foreach (var group in groups)
        {
            foreach (var issue in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SuggestRepair(issue, declared, callers, compilation, reported, cancellationToken) is { } diagnostic)
                {
                    diagnostics.Add(diagnostic);
                }
            }
        }
        return new(diagnostics);
    }

    private DiagnosticInfo? SuggestRepair(
        DiagnosticInfo diagnostic,
        EquatableArray<StepContract> declared,
        StepCallers callers,
        Compilation compilation,
        HashSet<Location> reported,
        CancellationToken cancellationToken)
    {
        if (diagnostic.Repair is not { } repair)
        {
            return diagnostic;
        }
        // A wrapper that calls the reported step would call itself if the step used it.
        var recursive = repair is ContractRepair.Scope { Caller: var caller }
            ? callers.Find(caller, cancellationToken)
            : [];
        var contracts = new Dictionary<StepIdentityInfo, StepContract>();
        var hasEstablisher = false;
        if (repair is ContractRepair.Condition { PrivateProofSteps.Count: > 0 } local)
        {
            hasEstablisher = true;
            foreach (var step in local.PrivateProofSteps)
            {
                if (!contracts.ContainsKey(step.Identity)
                    && step.Inputs.Any(input => Establishes(input, local, isPrivate: true)))
                {
                    contracts.Add(step.Identity, step);
                }
            }
        }
        var imported = ImportedStepContracts.For(compilation).GetRepairContracts(cancellationToken);
        foreach (var step in _contracts.Concat(imported.Global))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!hasEstablisher
                && repair is ContractRepair.Condition requirement
                && MayEstablish(step, requirement))
            {
                hasEstablisher = true;
            }
            if (!step.IsInvalid
                && repair switch
                {
                    ContractRepair.Condition condition => step.Inputs.Any(input => Establishes(input, condition)),
                    ContractRepair.Scope scope => !recursive.Contains(step.Identity)
                        && (step.ScopeType == scope.Fact || step.Supplies.Contains(scope.Fact)),
                    _ => false
                })
            {
                if (!contracts.ContainsKey(step.Identity))
                {
                    contracts.Add(step.Identity, step);
                }
            }
        }
        if (contracts.Count == 0)
        {
            return
                !hasEstablisher
                && repair is ContractRepair.Condition condition
                && OpenConditions.TypeParameterName(condition.Fact) is null
                && !HasEstablisher(declared, condition, cancellationToken)
                && !HasEstablisher(imported.AliasOnly, condition, cancellationToken)
                ? MissingConditionEstablisher(diagnostic, condition, compilation, reported, cancellationToken)
                : diagnostic;
        }
        if (repair is ContractRepair.Condition { IsOmitted: true })
        {
            return diagnostic;
        }
        var ordered = DiagnosticChoices.Sort(contracts.Keys, repair.Namespace);
        return DiagnosticChoices.WithRepair(
            diagnostic,
            repair,
            ordered.Select(identity => contracts[identity]).ToArray());
    }

    public static bool Establishes(StepInputInfo input, ContractRepair.Condition condition, bool isPrivate = false)
        => Establishes(input, condition.Fact, condition.Check.Type)
        || isPrivate
            && input.StaticType is { } target
            && condition.Check.Type.CanPassTo(target)
            && input.OpenEnsures.Any(name => OpenConditions.TypeParameterFact(name) == condition.Fact);

    private static bool Establishes(StepInputInfo input, string fact, FlowTypeInfo type)
        => input.Ensures.Contains(fact) && input.StaticType is { } target && type.CanPassTo(target);

    private static bool HasEstablisher(
        EquatableArray<StepContract> contracts,
        ContractRepair.Condition condition,
        CancellationToken cancellationToken)
    {
        foreach (var step in contracts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (MayEstablish(step, condition))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool MayEstablish(StepContract step, ContractRepair.Condition condition, bool isPrivate = false)
    {
        return (step.Ensures.Contains(condition.Fact) || MatchesOpenFact(step.OpenEnsures))
                && (
                    step.ResultType is not { } result
                    || result.CanPassTo(condition.Input.Type)
                    || MayCloseOver(condition.Input.Type, result)
                    || result.ReferenceTargets.Any(source => MayCloseOver(condition.Input.Type, source)))
            || step.Inputs.Any(MayEstablishOnInput);

        bool MatchesOpenFact(EquatableArray<string> names)
            => isPrivate
                ? names.Any(name => OpenConditions.TypeParameterFact(name) == condition.Fact)
                : names.Count != 0;

        bool MayEstablishOnInput(StepInputInfo input)
            => (
                input.Ensures.Contains(condition.Fact)
                || MatchesOpenFact(input.OpenEnsures)
                || input.AnswerProofs.Any(proof =>
                    proof.IsOpen
                        ? !isPrivate || OpenConditions.TypeParameterFact(proof.Fact) == condition.Fact
                        : proof.Fact == condition.Fact
                ))
            && input.StaticType is { } target
            && (
                condition.Input.Type.CanPassTo(target)
                || MayCloseOver(target, condition.Check.Type)
                || condition.Check.Type.ReferenceTargets.Any(source => MayCloseOver(target, source)));
    }

    // An open candidate is not proof that a check can be called, but it can prevent proving its absence.
    private static bool MayCloseOver(FlowTypeInfo open, FlowTypeInfo supplied)
        => open.IsTypeParameter
        || supplied.IsTypeParameter
        || open.Name == supplied.Name
            && Equals(open.Assembly, supplied.Assembly)
            && open.Arguments.Count == supplied.Arguments.Count
            && open.Arguments.Select((argument, i) => MayCloseOver(argument, supplied.Arguments[i]))
                .All(static matches => matches);

    private static DiagnosticInfo? MissingConditionEstablisher(
        DiagnosticInfo issue,
        ContractRepair.Condition condition,
        Compilation compilation,
        HashSet<Location> reported,
        CancellationToken cancellationToken)
    {
        var attribute = FindPrecondition(condition, compilation, cancellationToken);
        var precondition = attribute?.GetLocation();
        if (precondition is not null && !reported.Add(precondition))
        {
            return null;
        }

        var fact = PlanAnalysisState.DisplayType(condition.Fact);
        var type =
            condition.Input.Declaration is { Arity: 0 }
            && attribute?.Parent?.Parent is ParameterSyntax { Type: { } authoredType }
                ? authoredType.ToString()
                : PlanAnalysisState.DisplayType(condition.Input.Type.DisplayName);
        var input = condition.Input.Name;
        var call = condition.Input.Call;
        SortedSet<string>? aliases = null;
        GeneratedAliasMap.Collect(condition.Fact, ref aliases);
        var factReference = aliases is null ? fact : condition.Fact;
        var parameter = $"[Proves<{factReference}>] {type} {CSharpIdentifier.Escape(input)}";
        var check = "Check" + fact.Split('<')[0].Replace("@", "");
        var declaration = $"[Step] partial record {check}({parameter})";
        var builder = FoamDiagnosticBuilder
            .Create(Errors.MissingConditionEstablisher, precondition ?? issue.Location.ToLocation())
            .Step(issue.Properties.ToRoslyn(issue.DescriptorId)["foam.step"]!)
            .Input(input)
            .Fact(condition.Fact)
            .What(condition.What)
            .Found(string.Format(StepContractIndex_MissingConditionEstablisher_Found, type))
            .Guide(string.Format(StepContractIndex_MissingConditionEstablisher_Guide, parameter, declaration, call))
            .Avoid(StepContractIndex_MissingConditionEstablisher_Avoid);
        if (precondition is not null)
        {
            builder.At(issue.Location.ToLocation());
        }
        return builder.Build();
    }

    private static AttributeSyntax? FindPrecondition(
        ContractRepair.Condition condition,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (condition.Input.Declaration is not { } step)
        {
            return null;
        }
        var name = step.DisplayName.Replace("@", "");
        var metadataName = step.Arity == 0 ? name : name + "`" + step.Arity;
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        if (symbols.FindSourceType(metadataName) is not { } type)
        {
            return null;
        }
        return type.InstanceConstructors.SelectMany(static ctor => ctor.Parameters)
                .Where(parameter => parameter.Name == condition.Input.Name)
                .SelectMany(static parameter => parameter.GetAttributes())
                .FirstOrDefault(attribute =>
                    attribute.AttributeClass is { } attributeType
                    && attributeType.IsDefinition(symbols.RequiresAttribute)
                    && attributeType.TypeArguments[0].TypeName() == condition.Fact
                )
                ?.ApplicationSyntaxReference?.GetSyntax(cancellationToken) as AttributeSyntax;
    }

    private StepContract? FindContract(StepIdentityInfo identity)
    {
        if (_index is not null)
        {
            return _index.TryGetValue(identity, out var contract) ? contract : null;
        }
        for (var i = _contracts.Count - 1; i >= 0; i--)
        {
            if (_contracts[i].Identity == identity)
            {
                return _contracts[i];
            }
        }
        return null;
    }

    private static ImmutableArray<StepContract>.Builder CreateMatches(StepContract first)
    {
        var matches = ImmutableArray.CreateBuilder<StepContract>();
        matches.Add(first);
        return matches;
    }
}
