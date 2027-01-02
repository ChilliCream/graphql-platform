namespace Foam.Analyzers.Generators;

internal abstract class LoweredVisitor<T>
{
    public abstract T VisitUnit(UnitNode node);

    public abstract T VisitValue(ValueNode node);

    public abstract T VisitFail(FailNode node);

    public abstract T VisitSequence(SequenceNode node);

    public abstract T VisitConditional(ConditionalNode node);

    public abstract T VisitSwitch(SwitchNode node);

    public abstract T VisitOrElse(OrElseNode node);

    public abstract T VisitForEach(ForEachNode node);

    public abstract T VisitParallelForEach(ParallelForEachNode node);

    public abstract T VisitFinally(FinallyNode node);

    public abstract T VisitUsing(UsingNode node);

    public abstract T VisitProvide(ProvideNode node);

    public abstract T VisitWhenAll(WhenAllNode node);

    public abstract T VisitValidate(ValidateNode node);

    public abstract T VisitInvoke(InvokeNode node);

    public abstract T VisitCall(CallNode node);

    public abstract T VisitCast(CastNode node);

    public abstract T VisitConverted(ConvertedNode node);
}
