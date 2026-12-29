using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers;

/// <summary>
/// Resolves framework types on demand in the compilation that owns their symbols.
/// </summary>
internal sealed class KnownTypeSymbols
{
    private const string FoamAssemblyName = "Foam";
    private const string TestingAssemblyName = "Foam.Testing";
    private const string MochaAbstractionsAssemblyName = "Mocha.Mediator.Abstractions";
    private const string MochaAssemblyName = "Mocha.Mediator";

    private static readonly ConditionalWeakTable<Compilation, KnownTypeSymbols> s_cache = new();
    private readonly object _gate = new();
    private readonly Compilation _compilation;
    private readonly Dictionary<(IAssemblySymbol Assembly, string Name), INamedTypeSymbol?> _assemblyTypes = [];

    private ResolvedType? _stepMarker;
    private ResolvedType? _generatedCodeAttribute;
    private ResolvedType? _stepListAttribute;
    private ResolvedType? _callLog;
    private ResolvedType? _serviceCollection;
    private ResolvedType? _compilationStep;
    private ResolvedType? _endpointExtensions;
    private ResolvedType? _stepEndpointExtensions;
    private ResolvedType? _asParametersAttribute;
    private ResolvedType? _compilationUnit;
    private ResolvedType? _func;
    private ResolvedType? _replacementCallback;
    private ResolvedType? _asyncDisposable;
    private ResolvedType? _task;
    private ResolvedType? _valueTask;
    private ResolvedType? _mediatorHost;
    private ResolvedType? _query;
    private ResolvedType? _command;
    private ResolvedType? _commandResponse;

    private ResolvedTypes? _stepAttribute;
    private ResolvedTypes? _stepContractAttribute;
    private ResolvedTypes? _stepFactoryAttribute;
    private ResolvedTypes? _scopedAttribute;
    private ResolvedTypes? _requiresAttribute;
    private ResolvedTypes? _requiresNameAttribute;
    private ResolvedTypes? _ensuresAttribute;
    private ResolvedTypes? _provesAttribute;
    private ResolvedTypes? _provesNameAttribute;
    private ResolvedTypes? _ensuringAttributes;
    private ResolvedTypes? _runnable;
    private ResolvedTypes? _step;
    private ResolvedTypes? _stepReplacement;
    private ResolvedTypes? _result;
    private ResolvedTypes? _plan;
    private ResolvedTypes? _flow;
    private ResolvedTypes? _unit;
    private ResolvedTypes? _stepExtensions;
    private ResolvedTypes? _stepContext;
    private ResolvedTypes? _failure;
    private ResolvedTypes? _stepRuntime;
    private ResolvedTypes? _sender;
    private ResolvedTypes? _queryHandler;
    private ResolvedTypes? _commandHandler;
    private ResolvedTypes? _commandResponseHandler;
    private ImmutableArray<AttributeData> _mediatorModuleAttributes;
    private readonly Lazy<HotChocolateTypeSymbols?> _hotChocolate;

    private KnownTypeSymbols(Compilation compilation)
    {
        _compilation = compilation;
        _hotChocolate = new(() => HotChocolateTypeSymbols.Create(compilation));
    }

    /// <summary>
    /// Gets the types of Hot Chocolate, or null when its source generator writes no GraphQL types for the compilation.
    /// </summary>
    public HotChocolateTypeSymbols? HotChocolate => _hotChocolate.Value;

    public ImmutableArray<INamedTypeSymbol> StepAttribute
        => Resolve(ref _stepAttribute, WellKnownTypes.StepAttribute, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> StepContractAttribute
        => Resolve(ref _stepContractAttribute, WellKnownTypes.StepContractAttribute, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> StepFactoryAttribute
        => Resolve(ref _stepFactoryAttribute, WellKnownTypes.StepFactoryAttribute, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> ScopedAttribute
        => Resolve(ref _scopedAttribute, WellKnownTypes.ScopedAttribute, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> RequiresAttribute
        => Resolve(ref _requiresAttribute, WellKnownTypes.RequiresAttribute, Lookup.Foam);

    /// <summary>
    /// Gets the form of <c>Requires</c> that names a type parameter of the step.
    /// </summary>
    public ImmutableArray<INamedTypeSymbol> RequiresNameAttribute
        => Resolve(ref _requiresNameAttribute, WellKnownTypes.RequiresNameAttribute, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> EnsuresAttribute
        => Resolve(ref _ensuresAttribute, WellKnownTypes.EnsuresAttribute, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> ProvesAttribute
        => Resolve(ref _provesAttribute, WellKnownTypes.ProvesAttribute, Lookup.Foam);

    /// <summary>
    /// Gets the form of <c>Proves</c> that names a type parameter of the step.
    /// </summary>
    public ImmutableArray<INamedTypeSymbol> ProvesNameAttribute
        => Resolve(ref _provesNameAttribute, WellKnownTypes.ProvesNameAttribute, Lookup.Foam);

    /// <summary>
    /// Gets the attributes whose type argument is a fact that holds for callers after success.
    /// </summary>
    public ImmutableArray<INamedTypeSymbol> EnsuringAttributes
        => (_ensuringAttributes ??= new ResolvedTypes(EnsuresAttribute.AddRange(ProvesAttribute))).Symbols;

    public ImmutableArray<INamedTypeSymbol> Runnable => Resolve(ref _runnable, WellKnownTypes.Runnable, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> Step => Resolve(ref _step, WellKnownTypes.Step, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> StepReplacement
        => Resolve(ref _stepReplacement, WellKnownTypes.StepReplacement, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> Result => Resolve(ref _result, WellKnownTypes.Result, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> Plan => Resolve(ref _plan, WellKnownTypes.Plan, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> Flow => Resolve(ref _flow, WellKnownTypes.Flow, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> Unit => Resolve(ref _unit, WellKnownTypes.Unit, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> StepExtensions
        => Resolve(ref _stepExtensions, WellKnownTypes.StepExtensions, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> StepContext
        => Resolve(ref _stepContext, WellKnownTypes.StepContext, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> Failure => Resolve(ref _failure, WellKnownTypes.Failure, Lookup.Foam);

    public ImmutableArray<INamedTypeSymbol> StepRuntime
        => Resolve(ref _stepRuntime, WellKnownTypes.StepRuntime, Lookup.Foam);

    public INamedTypeSymbol? GeneratedCodeAttribute
        => Resolve(ref _generatedCodeAttribute, WellKnownTypes.GeneratedCodeAttribute, Lookup.Compilation);

    public INamedTypeSymbol? StepMarker => Resolve(ref _stepMarker, WellKnownTypes.StepAttribute, Lookup.FoamMarker);

    public INamedTypeSymbol? StepListAttribute
        => Resolve(ref _stepListAttribute, WellKnownTypes.StepListAttribute, Lookup.FoamMarker);

    /// <summary>
    /// Gets whether the project references the package with the helpers for tests.
    /// </summary>
    public bool ReferencesTesting => Resolve(ref _callLog, WellKnownTypes.CallLog, Lookup.FoamTesting) is not null;

    public INamedTypeSymbol? ServiceCollection
        => Resolve(ref _serviceCollection, WellKnownTypes.ServiceCollection, Lookup.Compilation);

    public INamedTypeSymbol? CompilationStep => Resolve(ref _compilationStep, WellKnownTypes.Step, Lookup.Compilation);

    public INamedTypeSymbol? EndpointExtensions
        => Resolve(ref _endpointExtensions, WellKnownTypes.EndpointExtensions, Lookup.Compilation);

    public INamedTypeSymbol? StepEndpointExtensions
        => Resolve(ref _stepEndpointExtensions, WellKnownTypes.StepEndpointExtensions, Lookup.Compilation);

    public INamedTypeSymbol? AsParametersAttribute
        => Resolve(ref _asParametersAttribute, WellKnownTypes.AsParametersAttribute, Lookup.Compilation);

    public INamedTypeSymbol? CompilationUnit => Resolve(ref _compilationUnit, WellKnownTypes.Unit, Lookup.Compilation);

    public INamedTypeSymbol? Func => Resolve(ref _func, WellKnownTypes.Func, Lookup.Compilation);

    public INamedTypeSymbol? ReplacementCallback
        => Resolve(ref _replacementCallback, WellKnownTypes.ReplacementCallback, Lookup.CoreLibrary);

    public INamedTypeSymbol? AsyncDisposable
        => Resolve(ref _asyncDisposable, WellKnownTypes.AsyncDisposable, Lookup.Compilation);

    public INamedTypeSymbol? Task => Resolve(ref _task, WellKnownTypes.Task, Lookup.CoreLibrary);

    public INamedTypeSymbol? ValueTask => Resolve(ref _valueTask, WellKnownTypes.ValueTask, Lookup.CoreLibrary);

    public INamedTypeSymbol? MediatorHost
        => Resolve(ref _mediatorHost, WellKnownTypes.MediatorHost, Lookup.MochaMediator);

    public INamedTypeSymbol? Query => Resolve(ref _query, WellKnownTypes.Query, Lookup.MochaAbstractions);

    public INamedTypeSymbol? Command => Resolve(ref _command, WellKnownTypes.Command, Lookup.MochaAbstractions);

    public INamedTypeSymbol? CommandResponse
        => Resolve(ref _commandResponse, WellKnownTypes.CommandResponse, Lookup.MochaAbstractions);

    public ImmutableArray<INamedTypeSymbol> Sender => Resolve(ref _sender, WellKnownTypes.Sender, Lookup.MochaDispatch);

    public ImmutableArray<INamedTypeSymbol> QueryHandler
        => Resolve(ref _queryHandler, WellKnownTypes.QueryHandler, Lookup.MochaDispatch);

    public ImmutableArray<INamedTypeSymbol> CommandHandler
        => Resolve(ref _commandHandler, WellKnownTypes.CommandHandler, Lookup.MochaDispatch);

    public ImmutableArray<INamedTypeSymbol> CommandResponseHandler
        => Resolve(ref _commandResponseHandler, WellKnownTypes.CommandResponseHandler, Lookup.MochaDispatch);

    /// <summary>
    /// Gets the assembly attributes that name the generated Mocha module.
    /// </summary>
    public ImmutableArray<AttributeData> MediatorModuleAttributes
    {
        get
        {
            lock (_gate)
            {
                if (_mediatorModuleAttributes.IsDefault)
                {
                    // Module naming uses the simple attribute name, not its namespace or arity.
                    _mediatorModuleAttributes =
                    [
                        .. _compilation
                            .Assembly.GetAttributes()
                            .Where(static attribute =>
                                attribute.AttributeClass
                                    is {
                                        Name: WellKnownTypes.MediatorModuleAttributeName,
                                        ContainingAssembly.Name: MochaAbstractionsAssemblyName
                                    }
                            )
                    ];
                }
                return _mediatorModuleAttributes;
            }
        }
    }

    public bool IsStep(INamedTypeSymbol? type)
        => type is not null && SymbolEqualityComparer.Default.Equals(type, StepMarker);

    public INamedTypeSymbol? FindVisibleType(string metadataName) => _compilation.GetTypeByMetadataName(metadataName);

    public INamedTypeSymbol? FindSourceType(string metadataName)
        => _compilation.Assembly.GetTypeByMetadataName(metadataName);

    public ImmutableArray<INamedTypeSymbol> FindRunnableStepTypes()
    {
        var types = Step.ToBuilder();
        foreach (var step in Step)
        {
            if (FindAssemblyType(step.ContainingAssembly, WellKnownTypes.StepWithError) is { } withError)
            {
                types.Add(withError);
            }
            if (FindAssemblyType(step.ContainingAssembly, WellKnownTypes.TypedStep) is { } typed)
            {
                types.Add(typed);
            }
        }
        return types.ToImmutable();
    }

    public INamedTypeSymbol? FindStepIn(IAssemblySymbol assembly) => FindAssemblyType(assembly, WellKnownTypes.Step);

    public INamedTypeSymbol? FindStepExecutorIn(IAssemblySymbol assembly)
        => FindAssemblyType(assembly, WellKnownTypes.StepExecutor);

    public INamedTypeSymbol? FindFlowIn(IAssemblySymbol assembly) => FindAssemblyType(assembly, WellKnownTypes.Flow);

    public INamedTypeSymbol? FindValidationFailedIn(IAssemblySymbol? assembly)
        => FindAssemblyType(assembly, WellKnownTypes.ValidationFailed);

    private INamedTypeSymbol? Resolve(ref ResolvedType? field, string metadataName, Lookup scope)
    {
        if (Volatile.Read(ref field) is { } cached)
        {
            return cached.Symbol;
        }

        lock (_gate)
        {
            if (field is null)
            {
                var type =
                    scope == Lookup.CoreLibrary
                        ? FindAssemblyType(
                            _compilation.GetSpecialType(SpecialType.System_Object).ContainingAssembly,
                            metadataName)
                        : _compilation.GetTypeByMetadataName(metadataName);
                type = scope switch
                {
                    Lookup.FoamMarker when type?.ContainingAssembly.Name != FoamAssemblyName => null,
                    Lookup.FoamTesting when type?.ContainingAssembly.Name != TestingAssemblyName => null,
                    Lookup.MochaMediator when type?.ContainingAssembly.Name != MochaAssemblyName => null,
                    Lookup.MochaAbstractions when type?.ContainingAssembly.Name != MochaAbstractionsAssemblyName =>
                        null,
                    _ => type
                };
                Volatile.Write(ref field, new ResolvedType(type));
            }
            return field!.Symbol;
        }
    }

    private ImmutableArray<INamedTypeSymbol> Resolve(ref ResolvedTypes? field, string metadataName, Lookup scope)
    {
        if (Volatile.Read(ref field) is { } cached)
        {
            return cached.Symbols;
        }

        lock (_gate)
        {
            if (field is null)
            {
                // Assembly lookup keeps aliased contracts visible and ignores source lookalikes.
                var types = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
                var assemblyName = scope == Lookup.Foam ? FoamAssemblyName : MochaAbstractionsAssemblyName;
                if (scope == Lookup.Foam && _compilation.Assembly.Name == assemblyName)
                {
                    Add(_compilation.Assembly);
                }
                foreach (var assembly in _compilation.SourceModule.ReferencedAssemblySymbols)
                {
                    if (assembly.Name == assemblyName)
                    {
                        Add(assembly);
                    }
                }
                Volatile.Write(ref field, new ResolvedTypes(types.ToImmutable()));

                void Add(IAssemblySymbol assembly)
                {
                    if (FindAssemblyType(assembly, metadataName) is { } type
                        && (scope != Lookup.MochaDispatch || type.TypeKind == TypeKind.Interface))
                    {
                        types.Add(type);
                    }
                }
            }
            return field!.Symbols;
        }
    }

    private INamedTypeSymbol? FindAssemblyType(IAssemblySymbol? assembly, string metadataName)
    {
        if (assembly is null)
        {
            return null;
        }

        lock (_gate)
        {
            var key = (assembly, metadataName);
            if (!_assemblyTypes.TryGetValue(key, out var type))
            {
                type = assembly.GetTypeByMetadataName(metadataName);
                _assemblyTypes.Add(key, type);
            }
            return type;
        }
    }

    private sealed record ResolvedType(INamedTypeSymbol? Symbol);

    private sealed record ResolvedTypes(ImmutableArray<INamedTypeSymbol> Symbols);

    private enum Lookup
    {
        Compilation,
        CoreLibrary,
        FoamMarker,
        FoamTesting,
        Foam,
        MochaMediator,
        MochaAbstractions,
        MochaDispatch
    }

    public static KnownTypeSymbols GetOrCreate(Compilation compilation)
        => s_cache.GetValue(compilation, static current => new KnownTypeSymbols(current));
}
