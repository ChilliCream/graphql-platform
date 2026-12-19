using Mocha.Testing;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

internal static class MessageTrackingExceptionExtensions
{
    public static string Headline(this MessageTrackingException exception)
        => exception.Message[..^(Environment.NewLine.Length + exception.DiagnosticOutput.Length)];
}
