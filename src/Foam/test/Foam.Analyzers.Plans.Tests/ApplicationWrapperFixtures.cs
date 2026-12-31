namespace Foam.Analyzers.Tests;

internal static class ApplicationWrapperFixtures
{
    public static void AddScope(this CompilationTest test)
    {
        test.Add("""
            using System;
            using System.Collections.Generic;

            namespace LeaseLibrary;

            public sealed class Lease(List<string> calls) : IDisposable
            {
                public int Read()
                {
                    calls.Add("read");
                    return 42;
                }

                public void Dispose() => calls.Add("release");
            }
            """, "Lease.cs");
        test.Add("""
            namespace LeaseLibrary;

            public sealed record LeaseUnavailable;
            """, "LeaseUnavailable.cs");
        test.Add("""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;

            namespace LeaseLibrary;

            public static partial class S
            {
                [Step]
                public sealed partial record OpenLease(List<string> Calls, bool IsUnavailable)
                {
                    private Result<Lease> Execute()
                    {
                        Calls.Add("open");
                        return IsUnavailable ? Error(new LeaseUnavailable()) : Ok(new Lease(Calls));
                    }
                }
            }
            """, "OpenLease.cs");
        test.Add("""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;

            namespace LeaseLibrary;

            public static partial class S
            {
                [Step]
                public sealed partial record WithLease<T>(IStep<T> Work, List<string> Calls, bool IsUnavailable)
                {
                    private IStep<T> Execute()
                        => Using(S.OpenLease(Calls, IsUnavailable), lease => Provide(Work, lease));
                }
            }
            """, "WithLease.cs");
    }

    public static void AddScopedRead(this CompilationTest test)
    {
        test.Add("""
            namespace Application;

            public sealed record ReadingMissing;
            """, "ReadingMissing.cs");
        test.Add("""
            using Foam;
            using LeaseLibrary;
            using static Foam.Flow;

            namespace Application;

            public static partial class S
            {
                [Step]
                public sealed partial record ReadLease(bool IsMissing)
                {
                    private Result<int> Execute([Scoped] Lease lease)
                    {
                        var value = lease.Read();
                        return IsMissing ? Error(new ReadingMissing()) : Ok(value);
                    }
                }
            }
            """, "ReadLease.cs");
    }

    public static void AddManualWrapper(this CompilationTest test)
    {
        test.Add("""
            using System.Threading.Tasks;
            using Foam;

            namespace ReadingLibrary;

            [StepContract([], [], [], [], preservesChild: true)]
            public sealed record TryAgain<T, TError>(IStep<T> Work) : IStep<T>
            {
                private static readonly Plan<TryAgain<T, TError>, T> s_plan = new(
                    PlanNode.LeafAsync<TryAgain<T, TError>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private async ValueTask<Result<T>> Execute(StepContext context)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    var result = await context.InvokeAsync(Work);
                    if (result.IsOk || result.Error.Type != typeof(TError))
                    {
                        return result;
                    }

                    context.CancellationToken.ThrowIfCancellationRequested();
                    return await context.InvokeAsync(Work);
                }
            }
            """, "TryAgain.cs");
        test.Add("""
            using Foam;

            namespace ReadingLibrary;

            public static class RetryStepExtensions
            {
                [StepFactory]
                public static TryAgain<T, TError> TryAgain<T, TError>(this IStep<T> work) => new(work);
            }
            """,
            "RetryStepExtensions.cs");
    }

    public static void AddReadingPlan(this CompilationTest test)
    {
        test.Add("""
            namespace Application;

            public sealed record ReadBusy;
            """, "ReadBusy.cs");
        test.Add("""
            namespace Application;

            public sealed record ReadingMissing;
            """, "ReadingMissing.cs");
        test.Add("""
            using System.Collections.Generic;
            using Foam;

            namespace Application;

            public static partial class S
            {
                [Step]
                public sealed partial record PrepareRead(List<string> Calls)
                {
                    private Result<Unit> Execute()
                    {
                        Calls.Add("prepare");
                        return Flow.Ok();
                    }
                }
            }
            """, "PrepareRead.cs");
        test.Add("""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            namespace Application;

            public static partial class S
            {
                [Step]
                public sealed partial record ReadValue(List<string> Calls, Task Ready, int BusyReads, bool IsMissing)
                {
                    private int _visits;

                    private async ValueTask<Result<int>> Execute()
                    {
                        var visit = ++_visits;
                        Calls.Add("read " + visit);
                        if (visit == 2)
                        {
                            await Ready;
                        }

                        if (visit <= BusyReads)
                        {
                            return Error(new ReadBusy());
                        }

                        return IsMissing ? Error(new ReadingMissing()) : Ok(42);
                    }
                }
            }
            """, "ReadValue.cs");
    }
}
