namespace Foam.WrapperFixtures;

public static class StepExtensions
{
    [StepFactory]
    public static Pick<T> Pick<T>(this IStep<T> primary, IStep<T> label) => new(primary, label);

    [StepFactory]
    public static Pick<T> Pick<T, TLabel>(this IStep<T> label, IStep<T> primary) => new(primary, label);

    [StepFactory]
    public static ReorderedPick<T> ReorderedPick<T>(this IStep<T> primary, IStep<T> label) => new(label, primary);

    [StepFactory]
    public static Guarded Guarded(this IStep<int> body) => new(new NeedsWrapperService(), body);

    [StepFactory]
    [Foam.Resilience.ForwardsPrimaryConstructorInputs]
    public static Tagged Tagged(this IStep<int> label, IStep<int> primary, int tag) => new(label, primary, tag);

    [StepFactory]
    [System.CodeDom.Compiler.GeneratedCode("Foam", "1")]
    public static Swapped Swapped(this IStep<int> primary, IStep<int> label) => new(label, primary);

    [StepFactory]
    [System.CodeDom.Compiler.GeneratedCode("Other", "1")]
    public static DefaultChild DefaultChild(this IStep<int> child, int tag = 7) => new(child, tag);

    [StepFactory]
    public static ParamsChild ParamsChild(this IStep<int> child, params int[] tags) => new(child, tags);

    public static ParamsChild ParamsChild(int value) => new(Flow.Ok(value), []);
}
