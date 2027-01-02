using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// The normalized syntax shared by LINQ, operators and fluent calls.
/// </summary>
internal abstract record PlanOperationInfo(LocationInfo Location)
{
    public abstract PlanOperationKind Kind { get; }

    public PlanSyntaxInfo? Syntax { get; init; }

    public ExpressionOperandsInfo? ExpressionOperands { get; init; }

    public bool HasParenthesizedSuppression { get; init; }

    // The written operand to replace when a wrapper receives a child through Ok(step).
    public TextSpan? TransparentResultSpan { get; init; }

    public virtual EquatableArray<PlanOperationInfo> Children => default;

    public abstract TResult Accept<TArg, TResult>(PlanOperationVisitor<TArg, TResult> visitor, TArg argument);

    // The facts that flow analysis adds. They stay at their defaults on an operation that the inspector creates.
    // Analysis alone reads StaticValueType and Target, and the plan that it returns does not have them.

    /// <summary>
    /// The kind that analysis gave the node. A wrapper call is a <see cref="PlanOperationKind.Wrapper"/> here.
    /// </summary>
    public PlanOperationKind FlowKind { get; init; }

    public string? FlowName { get; init; }

    /// <summary>
    /// The analyzed operations that this node runs, which are not always the operands that it was written with.
    /// </summary>
    public EquatableArray<PlanOperationInfo> FlowChildren { get; init; }

    public EquatableArray<string> SourceErrors { get; init; }

    public int ChildInputIndex { get; init; } = -1;

    public bool HasOpenErrors { get; init; }

    public string? ValueType { get; init; }

    public FlowTypeInfo? StaticValueType { get; init; }

    public StepContract? Target { get; init; }

    /// <summary>
    /// The position of the node in the analyzed tree: "0" for the root, then the parent and the index of the child.
    /// </summary>
    public string Address { get; init; } = "";

    /// <summary>
    /// The span of the expression in the authored method, relative to the method. It is unset on a node that no
    /// operation of an authored method produced.
    /// </summary>
    public TextSpan? Site { get; init; }

    public EquatableArray<string> LocalNames { get; init; }

    /// <summary>
    /// Where the method declares each of the <see cref="LocalNames"/>, relative to the method.
    /// </summary>
    public EquatableArray<int> LocalDeclarations { get; init; }

    public PlanCallInfo? Call { get; init; }

    public EquatableArray<PlanNodeTypedExpressionInfo> BoundArgumentTypes { get; init; }

    // The facts that the plan has instead of the ones that only analysis reads.

    public LocationInfo? MappedLocation { get; init; }

    public FlowTypeInfo? OpenValueType { get; init; }

    public EquatableArray<string> DeclaredErrors { get; init; }

    /// <summary>
    /// Sets everything that the stages after analysis read from any node. What is not copied here does not reach the
    /// plan, so an edit that changes only such a fact does not generate the step again.
    /// </summary>
    public AnalyzedNodeInfo Analyzed
    {
        init
        {
            var node = value.Node;
            Syntax = node.Syntax is { Locals.Count: > 0 } syntax ? syntax with { Locals = default } : node.Syntax;
            ExpressionOperands = node.ExpressionOperands;
            HasParenthesizedSuppression = node.HasParenthesizedSuppression;
            TransparentResultSpan = node.TransparentResultSpan;
            FlowKind = node.FlowKind;
            FlowName = node.FlowName;
            FlowChildren = value.Children;
            SourceErrors = node.SourceErrors;
            ChildInputIndex = node.ChildInputIndex;
            HasOpenErrors = node.HasOpenErrors;
            ValueType = node.ValueType;
            Address = value.Address;
            Site = node.Site;
            LocalNames = node.LocalNames;
            LocalDeclarations = node.LocalDeclarations;
            Call = node.Call;
            BoundArgumentTypes = node.BoundArgumentTypes;
            MappedLocation = node.Location.Mapped;
            OpenValueType = node.StaticValueType is { ContainsTypeParameter: true } open ? open : null;
            DeclaredErrors =
                node.Target?.Errors
                ?? (
                    node switch
                    {
                        FailOperationInfo { FlowKind: PlanOperationKind.Fail, Type: { } type } => new([type]),
                        ResultCallOperationInfo result => new(result.Errors.Select(static error => error.Name)),
                        _ => default
                    });
        }
    }

    // The facts of the semantic read, set on a node by the read that follows linking.

    /// <summary>
    /// What the semantic read found out about the step that the call names. It is unset on a node that is no call.
    /// </summary>
    public PlanNodeCallTargetInfo? CallTarget { get; init; }

    /// <summary>
    /// The type that the semantic read supplied for the node, and why it could not.
    /// </summary>
    public ComputedPlanTypeInfo? ComputedType { get; init; }

    public PlanForm? Form => Syntax?.Form;

    public TextSpan? BranchBody => Syntax?.BranchBody;

    public string? RangeVariable => Syntax?.RangeVariable;

    public bool HasSuppressedSelect => Syntax?.HasSuppressedSelect == true;

    public bool NamesPart => Syntax?.NamesPart == true;

    public string? Rejection => Syntax?.Form == PlanForm.DynamicallyBuiltStep ? "dynamically built step" : null;

    public bool IsMethodGroup => this is CallOperationInfo { IsFactoryMethodGroup: true };

    /// <summary>
    /// The type that the operation names itself, as the item of a loop or the error of a failure.
    /// </summary>
    public virtual string? OperationType => null;

    /// <summary>
    /// The operand that lowering copies for this operation: the handler of a whole-error MapError, the resource of
    /// Provide, the condition of When, the value of a let or select clause or the source of a loop.
    /// </summary>
    public OperandInfo? CopiedOperand
        => this switch
        {
            RecoveryOperationInfo recovery => recovery.HandlerOperand,
            ProvideOperationInfo provide => provide.ResourceOperand,
            WhenOperationInfo conditional => conditional.ConditionOperand,
            ProjectionOperationInfo projection => projection.ValueOperand,
            ForEachOperationInfo loop => loop.SourceOperand,
            _ => null
        };
}
