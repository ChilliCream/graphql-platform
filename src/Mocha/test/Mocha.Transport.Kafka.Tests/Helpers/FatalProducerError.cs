using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Confluent.Kafka;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// Puts a producer into the fatal state with the function that librdkafka has for tests. The .NET client
/// does not expose it.
/// </summary>
public static class FatalProducerError
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TestFatalError(
        IntPtr client,
        int error,
        [MarshalAs(UnmanagedType.LPStr)] string reason);

    public static void Raise(IClient client)
    {
        var librdkafka = Process
            .GetCurrentProcess()
            .Modules
            .Cast<ProcessModule>()
            .First(m => m.ModuleName.Contains("librdkafka", StringComparison.Ordinal));
        var testFatalError = Marshal.GetDelegateForFunctionPointer<TestFatalError>(
            NativeLibrary.GetExport(NativeLibrary.Load(librdkafka.FileName), "rd_kafka_test_fatal_error"));

        var handle = client.Handle;
        var nativeHandle = (SafeHandle)handle
            .GetType()
            .GetProperty("LibrdkafkaHandle", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(handle)!;

        _ = testFatalError(
            nativeHandle.DangerousGetHandle(),
            (int)ErrorCode.ClusterAuthorizationFailed,
            "raised by a test");
    }
}
