using System.Reflection;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Tests;

public sealed class PlanOperationVisitorTests
{
    private static readonly Type[] s_records = typeof(PlanOperationInfo)
        .Assembly.GetTypes()
        .Where(static type => type.IsSubclassOf(typeof(PlanOperationInfo)) && !type.IsAbstract)
        .ToArray();

    [Fact]
    public void Visitor_Should_HaveAMethodForEveryRecord_When_AnOperationRecordExists()
    {
        // arrange
        var visitable = typeof(PlanOperationVisitor<int, string>)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(static method => method.IsAbstract)
            .Select(static method => method.GetParameters()[0].ParameterType)
            .ToHashSet();

        // act
        var missing = s_records.Where(record => !visitable.Contains(record)).Select(static record => record.Name);

        // assert
        Assert.Empty(missing);
    }

    [Fact]
    public void Accept_Should_BeDeclaredByEveryRecord_When_AnOperationRecordExists()
    {
        // act
        var inherited = s_records
            .Where(static record => record.GetMethod("Accept")!.DeclaringType != record)
            .Select(static record => record.Name);

        // assert
        Assert.Empty(inherited);
    }

    [Fact]
    public void Accept_Should_CallTheMethodOfItsOwnRecord_When_ARecordIsVisited()
    {
        // arrange
        var visitor = new NameVisitor();
        var wrong = new List<string>();

        // act
        foreach (var record in s_records)
        {
            var node = (PlanOperationInfo)RuntimeHelpers.GetUninitializedObject(record);
            var visited = node.Accept(visitor, 0);
            if (visited
                != "Visit" + record.Name.Replace("OperationInfo", string.Empty, StringComparison.Ordinal))
            {
                wrong.Add($"{record.Name} -> {visited}");
            }
        }

        // assert
        Assert.Empty(wrong);
    }

    private sealed class NameVisitor : PlanOperationVisitor<int, string>
    {
        public override string VisitCall(CallOperationInfo node, int argument) => nameof(VisitCall);

        public override string VisitChoice(ChoiceOperationInfo node, int argument) => nameof(VisitChoice);

        public override string VisitContinuation(ContinuationOperationInfo node, int argument)
            => nameof(VisitContinuation);

        public override string VisitFail(FailOperationInfo node, int argument) => nameof(VisitFail);

        public override string VisitFailureRead(FailureReadOperationInfo node, int argument)
            => nameof(VisitFailureRead);

        public override string VisitFinally(FinallyOperationInfo node, int argument) => nameof(VisitFinally);

        public override string VisitFlow(FlowOperationInfo node, int argument) => nameof(VisitFlow);

        public override string VisitForEach(ForEachOperationInfo node, int argument) => nameof(VisitForEach);

        public override string VisitHandwrittenCall(HandwrittenCallOperationInfo node, int argument)
            => nameof(VisitHandwrittenCall);

        public override string VisitProjection(ProjectionOperationInfo node, int argument) => nameof(VisitProjection);

        public override string VisitProvide(ProvideOperationInfo node, int argument) => nameof(VisitProvide);

        public override string VisitQueryClause(QueryClauseOperationInfo node, int argument)
            => nameof(VisitQueryClause);

        public override string VisitRecovery(RecoveryOperationInfo node, int argument) => nameof(VisitRecovery);

        public override string VisitResultCall(ResultCallOperationInfo node, int argument) => nameof(VisitResultCall);

        public override string VisitSequence(SequenceOperationInfo node, int argument) => nameof(VisitSequence);

        public override string VisitUnknown(UnknownOperationInfo node, int argument) => nameof(VisitUnknown);

        public override string VisitUsing(UsingOperationInfo node, int argument) => nameof(VisitUsing);

        public override string VisitValidate(ValidateOperationInfo node, int argument) => nameof(VisitValidate);

        public override string VisitVariable(VariableOperationInfo node, int argument) => nameof(VisitVariable);

        public override string VisitWhen(WhenOperationInfo node, int argument) => nameof(VisitWhen);

        public override string VisitWhenAll(WhenAllOperationInfo node, int argument) => nameof(VisitWhenAll);

        public override string VisitIfNull(IfNullOperationInfo node, int argument) => nameof(VisitIfNull);
    }
}
