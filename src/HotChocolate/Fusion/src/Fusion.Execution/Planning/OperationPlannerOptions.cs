namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Configures the operation planner, including cost-formula tuning
/// and planning guardrails.
/// All guardrail properties default to <c>null</c> (disabled).
/// </summary>
public sealed class OperationPlannerOptions
{
    private bool _isReadOnly;

    internal bool UseDependencyDepth
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    internal bool ReduceLookupOrder
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    internal bool UseExactPruneBound
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    internal bool DeduplicateStates
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    internal bool CostKeptSteps
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    internal bool DisableKeptStepCoverBound
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    internal bool PruneOnPathCostOnly
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    }

    /// <summary>
    /// Gets the default (read-only) planner options.
    /// </summary>
    public static OperationPlannerOptions Default { get; } = CreateDefault();

    /// <summary>
    /// Gets or sets the weight applied per sequential execution depth level.
    /// Higher values bias planning toward shallower execution trees.
    /// </summary>
    public double DepthWeight
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = 15.0;

    /// <summary>
    /// Gets or sets the weight applied per operation step.
    /// Higher values bias planning toward fewer total operations.
    /// </summary>
    public double OperationWeight
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = 1.5;

    /// <summary>
    /// Gets or sets whether independent query operations for the same source schema and
    /// dependency depth are grouped into transport batches.
    /// </summary>
    public bool EnableRequestGrouping
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = true;

    /// <summary>
    /// Gets or sets whether <c>@defer</c> support is enabled in the planner.
    /// When disabled, the planner skips defer processing entirely.
    /// </summary>
    public bool EnableDefer
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = true;

    /// <summary>
    /// When enabled, nested <c>@defer</c> fragments without a label are inlined
    /// into their parent deferred group instead of producing a separate group.
    /// This reduces incremental delivery overhead at the cost of less granular streaming.
    /// </summary>
    public bool InlineUnlabeledDeferFragments
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = true;

    /// <summary>
    /// Gets or sets whether structurally identical lookups merge across target paths and dependency depths.
    /// </summary>
    public OperationMergePolicy MergePolicy
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = OperationMergePolicy.Aggressive;

    /// <summary>
    /// Gets or sets whether the planner keeps structurally identical lookups at different
    /// dependency depths apart when entity reuse could serve the deeper lookup from the
    /// shallower one. The deeper lookup then depends on the shallower lookup.
    /// </summary>
    public bool EnableEntityReuseSplitting
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = true;

    /// <summary>
    /// Gets or sets the weight applied for each operation beyond the fan-out penalty threshold.
    /// </summary>
    public double ExcessFanoutWeight
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = 3.0;

    /// <summary>
    /// Gets or sets the maximum number of operations allowed at one depth level before
    /// excess fan-out penalties are added.
    /// </summary>
    public int FanoutPenaltyThreshold
    {
        get;
        set
        {
            ExpectMutableOptions();
            field = value;
        }
    } = 8;

    /// <summary>
    /// Gets or sets the maximum allowed planning duration for a single operation.
    /// <c>null</c> by default (no time limit).
    /// </summary>
    public TimeSpan? MaxPlanningTime
    {
        get;
        set
        {
            ExpectMutableOptions();

            if (value is { } maxPlanningTime && maxPlanningTime <= TimeSpan.Zero)
            {
                throw new ArgumentException(
                    "The planner max planning time must be greater than zero.");
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of planner nodes that may be expanded.
    /// <c>null</c> by default (no node expansion limit).
    /// </summary>
    public int? MaxExpandedNodes
    {
        get;
        set
        {
            ExpectMutableOptions();

            if (value is < 1)
            {
                throw new ArgumentException(
                    "The planner max expanded nodes must be at least 1.");
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum planner queue size.
    /// <c>null</c> by default (no queue size limit).
    /// </summary>
    public int? MaxQueueSize
    {
        get;
        set
        {
            ExpectMutableOptions();

            if (value is < 1)
            {
                throw new ArgumentException(
                    "The planner max queue size must be at least 1.");
            }

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the maximum number of options that may be generated per planner work item.
    /// <c>null</c> by default (no per-work-item limit).
    /// </summary>
    public int? MaxGeneratedOptionsPerWorkItem
    {
        get;
        set
        {
            ExpectMutableOptions();

            if (value is < 1)
            {
                throw new ArgumentException(
                    "The planner max generated options per work item must be at least 1.");
            }

            field = value;
        }
    }

    internal void MakeReadOnly()
        => _isReadOnly = true;

    private void ExpectMutableOptions()
    {
        if (_isReadOnly)
        {
            throw new InvalidOperationException("The options are read-only.");
        }
    }

    private static OperationPlannerOptions CreateDefault()
    {
        var options = new OperationPlannerOptions();
        options.MakeReadOnly();
        return options;
    }
}
