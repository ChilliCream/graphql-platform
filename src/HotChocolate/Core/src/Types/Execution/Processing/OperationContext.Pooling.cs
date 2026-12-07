using System.Diagnostics;
using System.Runtime.CompilerServices;
using HotChocolate.Buffers;
using HotChocolate.Execution.DependencyInjection;
using HotChocolate.Execution.Instrumentation;
using HotChocolate.Execution.Options;
using HotChocolate.Execution.Processing.Tasks;
using HotChocolate.Fetching;
using HotChocolate.Resolvers;
using HotChocolate.Text.Json;
using HotChocolate.Types;
using HotChocolate.Utilities;
using static HotChocolate.Execution.ThrowHelper;

namespace HotChocolate.Execution.Processing;

internal sealed partial class OperationContext
{
    private readonly IFactory<ResolverTask> _resolverTaskFactory;
    private readonly IFactory<BatchResolverTask> _batchResolverTaskFactory;
    private readonly BranchTracker _branchTracker = new();
    private readonly WorkScheduler _workScheduler;
    private readonly DeferExecutionCoordinator _deferExecutionCoordinator = new();
    private readonly OperationResultBuilder _result = new();
    private WorkScheduler _currentWorkScheduler;
    private BranchTracker _currentBranchTracker;
    private DeferExecutionCoordinator _currentDeferExecutionCoordinator;
    private readonly AggregateServiceScopeInitializer _serviceScopeInitializer;
    private RequestContext _requestContext = null!;
    private Schema _schema = null!;
    private IErrorHandler _errorHandler = null!;
    private ResolverProvider _resolvers = null!;
    private IExecutionDiagnosticEvents _diagnosticEvents = null!;
    private IDictionary<string, object?> _contextData = null!;
    private CancellationToken _requestAborted;
    private Operation _operation = null!;
    private IVariableValueCollection _variables = null!;
    private IServiceProvider _services = null!;
    private Func<object?> _resolveQueryRootValue = null!;
    private IBatchDispatcher _batchDispatcher = null!;
    private InputParser _inputParser = null!;
    private MemoryArena? _memory;
    private int _branchId;
    private int _variableIndex;
    private int _outstandingTasks;
    private OperationContext? _taskRoot;
    private TaskCompletionSource? _idleSignal;
    private object? _rootValue;
    private bool _propagateNullValues;
    private bool _isInitialized;

    public OperationContext(
        IFactory<ResolverTask> resolverTaskFactory,
        IFactory<BatchResolverTask> batchResolverTaskFactory,
        ITypeConverter typeConverter,
        AggregateServiceScopeInitializer serviceScopeInitializer)
    {
        _resolverTaskFactory = resolverTaskFactory;
        _batchResolverTaskFactory = batchResolverTaskFactory;
        _workScheduler = new WorkScheduler(this);
        _currentWorkScheduler = _workScheduler;
        _currentBranchTracker = _branchTracker;
        _currentDeferExecutionCoordinator = _deferExecutionCoordinator;
        _serviceScopeInitializer = serviceScopeInitializer;
        Converter = typeConverter;
    }

    public bool IsInitialized => _isInitialized;

    public bool IsSharedScheduler => !ReferenceEquals(_workScheduler, _currentWorkScheduler);

    /// <summary>
    /// Gets whether tasks created from this context, or from a defer context derived from it,
    /// have not yet been returned to their pool.
    /// </summary>
    public bool HasOutstandingTasks => Volatile.Read(ref _outstandingTasks) > 0;

    /// <summary>
    /// Registers a task that was created from this context.
    /// </summary>
    public void TaskCreated()
    {
        Interlocked.Increment(ref _outstandingTasks);

        if (_taskRoot is { } root)
        {
            Interlocked.Increment(ref root._outstandingTasks);
        }
    }

    /// <summary>
    /// Releases a task that was registered with <see cref="TaskCreated"/>.
    /// </summary>
    public void TaskReturned()
    {
        var root = _taskRoot;

        if (Interlocked.Decrement(ref _outstandingTasks) == 0)
        {
            Volatile.Read(ref _idleSignal)?.TrySetResult();
        }

        if (root is not null)
        {
            Interlocked.Decrement(ref root._outstandingTasks);
        }
    }

    /// <summary>
    /// Waits until all tasks created from this context have been returned to their pool.
    /// Only one caller may wait at a time.
    /// </summary>
    public ValueTask WaitForOutstandingTasksAsync()
    {
        if (!HasOutstandingTasks)
        {
            return ValueTask.CompletedTask;
        }

        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _idleSignal, signal);

        if (!HasOutstandingTasks)
        {
            signal.TrySetResult();
        }

        return new ValueTask(signal.Task);
    }

    public void Initialize(
        RequestContext requestContext,
        IServiceProvider scopedServices,
        IBatchDispatcher batchDispatcher,
        Operation operation,
        IVariableValueCollection variables,
        object? rootValue,
        Func<object?> resolveQueryRootValue,
        int variableIndex = -1,
        CancellationToken requestAbortedOverride = default,
        MemoryArena? memoryArena = null)
    {
        _result.Reset();
        _requestContext = requestContext;
        _schema = Unsafe.As<Schema>(requestContext.Schema);
        _memory = memoryArena
            ?? requestContext.Memory
            ?? throw new InvalidOperationException(
                "The operation context requires a memory arena, but none was supplied or attached to the request.");
        _errorHandler = _schema.Services.GetRequiredService<IErrorHandler>();
        _resolvers = scopedServices.GetRequiredService<ResolverProvider>();
        _diagnosticEvents = _schema.Services.GetRequiredService<IExecutionDiagnosticEvents>();
        _contextData = requestContext.ContextData;
        _requestAborted = requestAbortedOverride.CanBeCanceled
            ? requestAbortedOverride
            : requestContext.RequestAborted;
        _operation = operation;
        _variables = variables;
        _services = scopedServices;
        _inputParser = scopedServices.GetRequiredService<InputParser>();
        _rootValue = rootValue;
        _resolveQueryRootValue = resolveQueryRootValue;
        _batchDispatcher = batchDispatcher;
        _variableIndex = variableIndex;

        var executorOptions = _schema.Services.GetRequiredService<IRequestExecutorOptionsAccessor>();
        var errorHandlingMode =
            executorOptions.AllowErrorHandlingModeOverride
                && _requestContext.Request.ErrorHandlingMode is { } requestedMode
                    ? requestedMode
                    : executorOptions.DefaultErrorHandlingMode;
        _propagateNullValues = errorHandlingMode is Language.ErrorHandlingMode.Propagate;

        InitializeExecutionState(initializeWorkScheduler: true);
    }

    /// <summary>
    /// Initializes this context for a further variable set of the operation that
    /// <paramref name="first"/> executes. Both contexts belong to the same request.
    /// </summary>
    public void InitializeFrom(
        OperationContext first,
        IVariableValueCollection variables,
        int variableIndex)
    {
        Debug.Assert(first._isInitialized);

        _result.Reset();
        _requestContext = first._requestContext;
        _schema = first._schema;
        _memory = first._memory;
        _errorHandler = first._errorHandler;
        _resolvers = first._resolvers;
        _diagnosticEvents = first._diagnosticEvents;
        _contextData = first._contextData;
        _requestAborted = first._requestAborted;
        _operation = first._operation;
        _variables = variables;
        _services = first._services;
        _inputParser = first._inputParser;
        _rootValue = first._rootValue;
        _resolveQueryRootValue = first._resolveQueryRootValue;
        _batchDispatcher = first._batchDispatcher;
        _variableIndex = variableIndex;
        _propagateNullValues = first._propagateNullValues;

        // a context that delivers a single complete result runs on the scheduler of the first
        // context and does not use its own.
        InitializeExecutionState(initializeWorkScheduler: _operation.HasIncrementalParts);
    }

    private void InitializeExecutionState(bool initializeWorkScheduler)
    {
        IncludeConditionFlags = _operation.CreateIncludeConditionFlags(_variables);
        DeferConditionFlags = _operation.CreateDeferConditionFlags(_variables);
        _result.Data = new ResultDocument(_memory!, _operation, IncludeConditionFlags);
        _result.RequestIndex = _requestContext.RequestIndex;
        _result.VariableIndex = _variableIndex;

        _currentBranchTracker = _branchTracker;
        _currentWorkScheduler = _workScheduler;
        _currentDeferExecutionCoordinator = _deferExecutionCoordinator;
        _isInitialized = true;

        // once the operation context is marked as initialized we can initialize sub components.
        _branchId = _currentBranchTracker.CreateNewBranchId();

        if (initializeWorkScheduler)
        {
            _workScheduler.Initialize(_requestContext, _batchDispatcher);
        }

        _deferExecutionCoordinator.Initialize(_currentBranchTracker, _branchId);
    }

    public void InitializeDeferContext(
        OperationContext context,
        SelectionSet selectionSet,
        Path selectionPath,
        int executionBranchId,
        DeferUsage deferUsage)
    {
        _result.Reset();
        _requestContext = context._requestContext;
        _schema = context._schema;
        _errorHandler = context._errorHandler;
        _resolvers = context._resolvers;
        _diagnosticEvents = context._diagnosticEvents;
        _contextData = context.ContextData;
        _requestAborted = context._requestAborted;
        _operation = context._operation;
        _variables = context._variables;
        _services = context._services;
        _inputParser = context._inputParser;
        _rootValue = context._rootValue;
        _resolveQueryRootValue = context._resolveQueryRootValue;
        _batchDispatcher = context._batchDispatcher;
        _memory = context._memory;
        _currentBranchTracker = context._currentBranchTracker;
        _currentWorkScheduler = context._currentWorkScheduler;
        _currentDeferExecutionCoordinator = context._currentDeferExecutionCoordinator;
        _taskRoot = context._taskRoot ?? context;
        _propagateNullValues = context._propagateNullValues;
        _branchId = executionBranchId;
        _isInitialized = true;

        IncludeConditionFlags = context.IncludeConditionFlags;
        DeferConditionFlags = context.DeferConditionFlags;

        _result.Data = new ResultDocument(
            context._memory!,
            context.Operation,
            selectionSet,
            selectionPath,
            context.IncludeConditionFlags,
            context.DeferConditionFlags,
            deferUsage);
        _result.RequestIndex = _requestContext.RequestIndex;
        _result.VariableIndex = context._variableIndex;
    }

    public void InitializeWorkSchedulerFrom(OperationContext context)
    {
        Debug.Assert(_isInitialized);

        // a context that delivers a single complete result does not use its own scheduler
        // while it runs on the scheduler of another context.
        if (!_operation.HasIncrementalParts
            && _workScheduler.IsInitialized
            && !ReferenceEquals(_workScheduler, context._currentWorkScheduler))
        {
            _workScheduler.Clear();
        }

        _currentBranchTracker = context._currentBranchTracker;
        _currentWorkScheduler = context._currentWorkScheduler;
        _branchId = _currentBranchTracker.CreateNewBranchId();
        _deferExecutionCoordinator.Initialize(_currentBranchTracker, _branchId);
    }

    public void Clean()
    {
        if (_isInitialized)
        {
            _branchTracker.Reset();
            _workScheduler.Clear();
            _deferExecutionCoordinator.Reset();

            _currentBranchTracker = _branchTracker;
            _currentWorkScheduler = _workScheduler;

            _requestContext = null!;
            _schema = null!;
            _errorHandler = null!;
            _resolvers = null!;
            _diagnosticEvents = null!;
            _contextData = null!;
            _operation = null!;
            _variables = null!;
            _services = null!;
            _rootValue = null;
            _resolveQueryRootValue = null!;
            _batchDispatcher = null!;
            _memory = null;
            _branchId = int.MinValue;
            _taskRoot = null;
            _idleSignal = null;
            _propagateNullValues = false;
            _isInitialized = false;
            IncludeConditionFlags = default;
            DeferConditionFlags = default;
            _result.Reset();
        }
    }

    public void ResetScheduler()
    {
        if (_isInitialized)
        {
            _currentWorkScheduler = _workScheduler;
            _currentBranchTracker = _branchTracker;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AssertInitialized()
    {
        if (!_isInitialized)
        {
            throw Object_Not_Initialized();
        }
    }
}
