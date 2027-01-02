using System.Diagnostics;

namespace Foam;

internal sealed record UsingStep<TResource, T>(
    IStep<TResource> Acquire,
    Func<TResource, IStep<T>> Body,
    Func<TResource, IStep<Unit>>? Release) : IUnobservedStep, IStep<T>
{
    private static readonly ParameterNode<TResource> s_resource = PlanNode.Parameter<TResource>("resource");

    private static readonly PlanNode<UsingStep<TResource, T>, TResource> s_acquire =
        PlanNode.CallAsync<UsingStep<TResource, T>, IStep<TResource>, TResource>(static (ref step, _) => step.Acquire);

    private static readonly LambdaNode<UsingStep<TResource, T>, TResource, T> s_body = CreateBody();

    public static Plan<UsingStep<TResource, T>, T> DisposePlan => Disposal.Plan;

    public static Plan<UsingStep<TResource, T>, T> ReleasePlan => ExplicitRelease.Plan;

    IPlan<T> IStep<T>.Plan => Release is null ? DisposePlan : ReleasePlan;

    private static class Disposal
    {
        public static Plan<UsingStep<TResource, T>, T> Plan { get; } = CreateDisposePlan();
    }

    private static class ExplicitRelease
    {
        public static Plan<UsingStep<TResource, T>, T> Plan { get; } = CreateReleasePlan();
    }

    private static LambdaNode<UsingStep<TResource, T>, TResource, T> CreateBody()
    {
        StepFactory<UsingStep<TResource, T>, IStep<T>> body = [StackTraceHidden]
        static (ref step, scope) => step.Body(scope.Get(s_resource));

        return PlanNode.Lambda(
            s_resource,
            PlanNode.CallAsync<UsingStep<TResource, T>, IStep<T>, T>(body, [s_resource]));
    }

    private static Plan<UsingStep<TResource, T>, T> CreateDisposePlan() => new(PlanNode.Using(s_acquire, s_body));

    private static Plan<UsingStep<TResource, T>, T> CreateReleasePlan()
    {
        StepFactory<UsingStep<TResource, T>, IStep<Unit>> release = [StackTraceHidden]
        static (ref step, scope) => step.Release!(scope.Get(s_resource));

        return new(
            PlanNode.Using(
                s_acquire,
                s_body,
                PlanNode.Lambda(
                    s_resource,
                    PlanNode.CallAsync<UsingStep<TResource, T>, IStep<Unit>, Unit>(release, [s_resource]))));
    }
}
