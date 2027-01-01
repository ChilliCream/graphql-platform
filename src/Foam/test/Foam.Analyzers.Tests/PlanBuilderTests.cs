using System.Reflection;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Every fact of an operation record either reaches the plan or is listed here as dropped. A dropped fact that a later
/// stage reads changes the output, and a kept fact that only analysis reads generates callers again.
/// </summary>
public sealed class PlanBuilderTests
{
    // The facts that the builder computes. Each has a test of its own below.
    private static readonly HashSet<string> s_computed =
    [
        "PlanOperationInfo.Address",
        "PlanOperationInfo.DeclaredErrors",
        "PlanOperationInfo.FlowChildren",
        "PlanOperationInfo.MappedLocation",
        "PlanOperationInfo.OpenValueType"
    ];

    private static readonly HashSet<string> s_dropped =
    [
        "CallOperationInfo.AmbiguousFactories",
        "CallOperationInfo.Arguments",
        "CallOperationInfo.BindingDiagnostic",
        "CallOperationInfo.BoundStepHelper",
        "CallOperationInfo.CallIndex",
        "CallOperationInfo.CanFallBackToFlow",
        "CallOperationInfo.CanStepBehindMemberTakeCall",
        "CallOperationInfo.ConstructedTypes",
        "CallOperationInfo.Constructor",
        "CallOperationInfo.Extension",
        "CallOperationInfo.FactoryArity",
        "CallOperationInfo.FactoryName",
        "CallOperationInfo.FactoryReceiver",
        "CallOperationInfo.HelperResultType",
        "CallOperationInfo.HiddenOperation",
        "CallOperationInfo.Imported",
        "CallOperationInfo.IsHiddenByMember",
        "CallOperationInfo.IsPrivateHelperOnOwner",
        "CallOperationInfo.IsRejectedByHidingStep",
        "CallOperationInfo.Name",
        "CallOperationInfo.Overload",
        // The linked call's StepIdentityInfo retains the private composition identity.
        "CallOperationInfo.PrivateComposition",
        "CallOperationInfo.PrivateConstruction",
        "CallOperationInfo.Source",
        "ChoiceOperationInfo.Binding",
        // Only flow analysis binds these. Lowering declares the variables of a condition from the pattern branches.
        "ChoiceOperationInfo.ConditionVariables",
        "ChoiceOperationInfo.ErrorPatterns",
        "ChoiceOperationInfo.Name",
        "ChoiceOperationInfo.NonExhaustiveErrorSwitch",
        "ChoiceOperationInfo.NullTests",
        "ChoiceOperationInfo.Operands",
        "ChoiceOperationInfo.Projection",
        // Flow analysis reads the tested answers, and the authored condition has the test for lowering.
        "ChoiceOperationInfo.Tests",
        "ChoiceOperationInfo.UnresolvedOperands",
        "ContinuationOperandsInfo.ReturnType",
        "ContinuationOperandsInfo.Source",
        "ContinuationOperationInfo.Binding",
        "ContinuationOperationInfo.IsTupleBinding",
        "ContinuationOperationInfo.Operands",
        "FailOperationInfo.ErrorType",
        "FailOperationInfo.MappedSourceBinding",
        "FailOperationInfo.ObservedErrorType",
        "FailOperationInfo.Source",
        "FailureReadOperationInfo.Binding",
        "FailureReadOperationInfo.MappedSourceBinding",
        "FinallyOperationInfo.Operands",
        "ForEachOperationInfo.Binding",
        "ForEachOperationInfo.BodyType",
        "ForEachOperationInfo.HasDeclaredItemType",
        "ForEachOperationInfo.ItemStaticType",
        "ForEachOperationInfo.LinkedSource",
        "ForEachOperationInfo.Operands",
        "ForEachOperationInfo.SourceBinding",
        "ForEachOperationInfo.SourceText",
        "HandwrittenCallOperationInfo.Name",
        "IfNullOperationInfo.Operands",
        "PlanOperationInfo.Location",
        "PlanOperationInfo.StaticValueType",
        "PlanOperationInfo.Target",
        "PlanSyntaxInfo.Locals",
        "ProjectionOperationInfo.AnswerCall",
        "ProjectionOperationInfo.Binding",
        "ProjectionOperationInfo.LinkedSource",
        "ProjectionOperationInfo.Name",
        "ProjectionOperationInfo.Projection",
        "ProjectionOperationInfo.ResultCheckSubject",
        "ProvideOperationInfo.Name",
        "ProvideOperationInfo.Operands",
        "ProvideOperationInfo.Source",
        "QueryClauseOperationInfo.Binding",
        "QueryClauseOperationInfo.Operands",
        // Flow analysis collects the offset as a record-level binding witness, not as a plan node fact.
        "QueryClauseOperationInfo.SelectedStep",
        "RecoveryOperationInfo.Binding",
        "RecoveryOperationInfo.ErrorParameter",
        "RecoveryOperationInfo.FallbackCode",
        "RecoveryOperationInfo.FallbackExpression",
        "RecoveryOperationInfo.Handler",
        "RecoveryOperationInfo.Operands",
        "RecoveryOperationInfo.Source",
        "RecoveryOperationInfo.SourceCode",
        "ResultCallOperationInfo.Errors",
        "ResultCallOperationInfo.HasOpenOutcomeErrors",
        "ResultCallOperationInfo.HasRejectedOutcome",
        "ResultCallOperationInfo.ItemStaticType",
        "SequenceOperationInfo.Operands",
        "UnknownOperationInfo.Arguments",
        "UnknownOperationInfo.ConditionNameCollision",
        "UnknownOperationInfo.DescriptorId",
        "UnknownOperationInfo.FailingFrom",
        "UnknownOperationInfo.HandwrittenConstructorRejection",
        "UnknownOperationInfo.HasFailingPattern",
        "UnknownOperationInfo.MissingMapErrorSwitchType",
        "UsingOperationInfo.Binding",
        "UsingOperationInfo.Operands",
        "UsingOperationInfo.ReleaseBinding",
        "ValidateOperationInfo.Branches",
        "ValidateOperationInfo.Type",
        "VariableOperationInfo.Name",
        "WhenAllOperationInfo.Branches",
        "WhenAllOperationInfo.Type",
        "WhenOperationInfo.NullTests",
        "WhenOperationInfo.Operands",
        "WhenOperationInfo.UnresolvedOperands",
        // The semantic read sets these on the plan. No node has them before.
        "ForEachOperationInfo.ComputedItemType",
        "PlanOperationInfo.CallTarget",
        "PlanOperationInfo.ComputedType"
    ];

    private static readonly Type[] s_records = typeof(PlanOperationInfo)
        .Assembly.GetTypes()
        .Where(static type => type.IsSubclassOf(typeof(PlanOperationInfo)) && !type.IsAbstract)
        .ToArray();

    public static TheoryData<string> Records() => [with(s_records.Select(static record => record.Name))];

    [Theory]
    [MemberData(nameof(Records))]
    public void Build_Should_KeepEveryFactThatIsNotListedAsDropped_When_ANodeHasAllFacts(string name)
    {
        // arrange
        var node = (PlanOperationInfo)CreateSample(s_records.Single(record => record.Name == name));

        // act
        var plan = PlanBuilder.Build(node);

        // assert
        var wrong = Compare(node, plan).Where(static fact => fact.IsKept == s_dropped.Contains(fact.Name));
        Assert.Empty(wrong);
    }

    [Fact]
    public void Build_Should_MeetEveryDroppedFact_When_EachRecordIsBuilt()
    {
        // arrange
        var nodes = s_records.Select(static record => (PlanOperationInfo)CreateSample(record));

        // act
        var met = nodes.SelectMany(static node => Compare(node, PlanBuilder.Build(node)));

        // assert
        Assert.Empty(s_dropped.Except(met.Select(static fact => fact.Name)));
    }

    [Fact]
    public void Build_Should_AddressEveryNode_When_TheTreeHasChildren()
    {
        // arrange
        var leaf = new VariableOperationInfo(default, new("value"));
        var root = new SequenceOperationInfo(default)
        {
            FlowChildren = new([leaf, new WhenOperationInfo(default, default) { FlowChildren = new([leaf]) }])
        };

        // act
        var plan = PlanBuilder.Build(root);

        // assert
        Assert.Equal("0", plan.Address);
        Assert.Equal(["0.0", "0.1"], plan.FlowChildren.Select(static child => child.Address));
        Assert.Equal("0.1.0", Assert.Single(plan.FlowChildren[1].FlowChildren).Address);
    }

    [Fact]
    public void Build_Should_KeepTheMappedLocation_When_TheLocationIsDropped()
    {
        // arrange
        var node = new VariableOperationInfo(CreateLocation(), new("value"));

        // act
        var plan = PlanBuilder.Build(node);

        // assert
        Assert.NotNull(plan.MappedLocation);
        Assert.Equal(node.Location.Mapped, plan.MappedLocation);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Build_Should_KeepTheValueType_When_ItNamesATypeParameter(bool isOpen)
    {
        // arrange
        var type = (FlowTypeInfo)CreateSample(typeof(FlowTypeInfo)) with { ContainsTypeParameter = isOpen };
        var node = new VariableOperationInfo(default, new("value")) { StaticValueType = type };

        // act
        var plan = PlanBuilder.Build(node);

        // assert
        Assert.Same(isOpen ? type : null, plan.OpenValueType);
    }

    [Fact]
    public void Build_Should_KeepTheErrorsOfTheCallee_When_ItsContractIsDropped()
    {
        // arrange
        var target = (StepContract)CreateSample(typeof(StepContract)) with { Errors = new(["Missing", "Denied"]) };
        var node = new CallOperationInfo(default, "Read", default, 0) { Target = target };

        // act
        var plan = PlanBuilder.Build(node);

        // assert
        Assert.Equal(["Missing", "Denied"], plan.DeclaredErrors);
    }

    [Theory]
    [InlineData(PlanOperationKind.Fail, new[] { "Missing" })]
    [InlineData(PlanOperationKind.Unknown, new string[0])]
    public void Build_Should_KeepTheErrorOfAFailure_When_AnalysisAcceptedIt(object kind, string[] expected)
    {
        // arrange
        var node = new FailOperationInfo(default, "Missing") { FlowKind = (PlanOperationKind)kind };

        // act
        var plan = PlanBuilder.Build(node);

        // assert
        Assert.Equal(expected, plan.DeclaredErrors);
    }

    private static IEnumerable<(string Name, bool IsKept)> Compare(object node, object plan)
    {
        foreach (var fact in ReadFacts(node.GetType()))
        {
            var name = $"{fact.DeclaringType!.Name}.{fact.Name}";
            if (s_computed.Contains(name))
            {
                continue;
            }

            var recorded = fact.GetValue(node);
            var kept = fact.GetValue(plan);
            if (!s_dropped.Contains(name)
                && recorded is not null
                && kept is not null
                && IsModel(recorded.GetType()))
            {
                foreach (var nested in Compare(recorded, kept))
                {
                    yield return nested;
                }
                continue;
            }

            yield return (name, Equals(recorded, kept));
        }
    }

    private static IEnumerable<PropertyInfo> ReadFacts(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static property => property is { CanRead: true, CanWrite: true })
            // The setter of a private init property is visible only on the type that declares it.
            .Select(static property => property.DeclaringType!.GetProperty(property.Name)!);

    private static bool IsModel(Type type) => type is { IsClass: true, Namespace: "Foam.Analyzers.Models" };

    // A value that differs from the default of its type, with all of its own facts set the same way.
    private static object CreateSample(Type type) => CreateSample(type, []);

    private static object CreateSample(Type type, HashSet<Type> open)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type is { IsClass: true, IsAbstract: true })
        {
            type = type.Assembly.GetTypes().First(candidate => candidate.IsSubclassOf(type) && !candidate.IsAbstract);
        }
        if (type == typeof(string))
        {
            return "x";
        }
        if (type == typeof(bool))
        {
            return true;
        }
        if (type == typeof(int))
        {
            return 7;
        }
        if (type.IsEnum)
        {
            return Enum.GetValues(type).GetValue(1)!;
        }
        if (type == typeof(TextSpan))
        {
            return new TextSpan(3, 4);
        }
        if (type == typeof(LocationInfo))
        {
            return CreateLocation();
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EquatableArray<>))
        {
            var items = Array.CreateInstance(type.GetGenericArguments()[0], 1);
            items.SetValue(CreateSample(type.GetGenericArguments()[0], open), 0);
            return Activator.CreateInstance(type, items)!;
        }
        if (type.IsGenericType && type.IsAssignableTo(typeof(ITuple)))
        {
            var items = type.GetGenericArguments().Select(item => CreateSample(item, open)).ToArray();
            return Activator.CreateInstance(type, items)!;
        }

        var sample = RuntimeHelpers.GetUninitializedObject(type);
        // A type that holds itself ends here.
        if (type.Namespace != "Foam.Analyzers.Models" || !open.Add(type))
        {
            return sample;
        }

        foreach (var fact in ReadFacts(type))
        {
            fact.SetValue(sample, CreateSample(fact.PropertyType, open));
        }
        open.Remove(type);
        return sample;
    }

    private static LocationInfo CreateLocation()
        => LocationInfo.AtPlanSite(
            Location.Create("Steps.cs", new TextSpan(1, 2), new LinePositionSpan(new(3, 4), new(3, 6))));
}
