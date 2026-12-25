namespace Foam.WrapperFixtures;

public static class Steps
{
    [StepFactory]
    public static Pick<T> Pick<T>(IStep<T> primary, IStep<T> label) => new(primary, label);

    [StepFactory]
    public static ReorderedPick<T> ReorderedPick<T>(IStep<T> label, IStep<T> primary) => new(primary, label);

    [StepFactory]
    public static Guarded Guarded(IStep<int> body) => new(new NeedsWrapperService(), body);

    [StepFactory]
    [Foam.Resilience.ForwardsPrimaryConstructorInputs]
    public static Tagged Tagged(IStep<int> label, IStep<int> primary, int tag) => new(label, primary, tag);

    [StepFactory]
    [System.CodeDom.Compiler.GeneratedCode("Foam", "1")]
    public static Swapped Swapped(IStep<int> primary, IStep<int> label) => new(label, primary);

    [StepFactory]
    [System.CodeDom.Compiler.GeneratedCode("Other", "1")]
    public static DefaultChild DefaultChild(IStep<int> child, int tag = 7) => new(child, tag);

    [StepFactory]
    public static ParamsChild ParamsChild(IStep<int> child, params int[] tags) => new(child, tags);

    public static ParamsChild ParamsChild(int value) => new(Flow.Ok(value), []);
}
