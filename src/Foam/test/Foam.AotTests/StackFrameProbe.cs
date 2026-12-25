using System.Runtime.CompilerServices;
using Foam.Testing;
using static Foam.AotTests.Steps;

namespace Foam.AotTests;

[Step]
internal sealed partial record LookupLeaf(int Index)
{
    private static readonly int[] s_values = [0];

    private int Execute() => s_values[Index];
}

[Step]
internal sealed partial record LookupPipeline(int Index)
{
    private static readonly int[] s_values = [0];

    private IStep<int> Execute() => Constant(Index).Map(index => s_values[index]);
}

// Pins which frames optimized code leaves in a trace. "Stack traces" in docs/foam/architecture.md describes the limits.
internal static class StackFrameProbe
{
    private const string Lambda = "StackFrameProbe.<>c.";
    private const string Callee = "StackFrameProbe.Reject";

    public static async Task VerifyAsync()
    {
        var source = Constant(0);

        var trace = await TraceAsync(source.Map<int, int>(static _ => throw new InvalidOperationException()));
        Check("Map selector that throws", trace, Lambda, expected: true);

        trace = await TraceAsync(source.Then<int, int>(static _ => throw new InvalidOperationException()));
        Check("Then factory that throws", trace, Lambda, expected: true);

        trace = await TraceAsync(source.Map(static _ => Reject<int>()));
        Check("Map selector that ends in a call", trace, Callee, expected: true);
        Check("Map selector that ends in a call", trace, Lambda, expected: false);

        trace = await TraceAsync(source.Then(static _ => Reject<IStep<int>>()));
        Check("Then factory that ends in a call", trace, Callee, expected: true);
        Check("Then factory that ends in a call", trace, Lambda, expected: false);

        trace = await TraceAsync(source.Map([MethodImpl(MethodImplOptions.NoInlining)] static (_) => Reject<int>()));
        Check("Map selector marked NoInlining", trace, Lambda, expected: true);

        var request = LookupPipeline(1);

        trace = await TraceAsync(() => request.RunAsync(default));
        Check("Copied selector in a compiled method", trace, "LookupPipeline.Run", expected: true);

        var walked = LookupPipeline.Plan.WithoutCompiledMethods();
        trace = await TraceAsync(() => StepRuntime.Default.ExecuteAsync(walked, request, default));
        Check("Copied selector in a plan walk", trace, "LookupPipeline", expected: false);

        trace = await TraceAsync(LookupLeaf(1));
        Check("Leaf on its own", trace, "LookupLeaf", expected: false);

        Console.WriteLine("Stack frames: throwing lambdas kept, tail calls and inlined code left no frame");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Reject<T>() => throw new InvalidOperationException();

    private static Task<string> TraceAsync(IStep<int> step) => TraceAsync(() => new StepExecutor().ExecuteAsync(step));

    private static async Task<string> TraceAsync(Func<ValueTask<Result<int>>> run)
    {
        try
        {
            await run();
        }
        catch (Exception error) when (error is InvalidOperationException or IndexOutOfRangeException)
        {
            return error.StackTrace!;
        }

        throw ThrowHelper.Unexpected("Stack trace", "an exception", "a result");
    }

    private static void Check(string scenario, string trace, string frame, bool expected)
    {
        if (trace.Contains(frame, StringComparison.Ordinal) != expected)
        {
            throw ThrowHelper.Unexpected($"{scenario}, frame '{frame}' present", expected, trace);
        }
    }
}
