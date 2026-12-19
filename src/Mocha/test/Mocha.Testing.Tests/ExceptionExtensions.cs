namespace Mocha.Testing.Tests;

internal static class ExceptionExtensions
{
    public static string Headline(this MessageTrackingException exception)
        => exception.Message[..^(Environment.NewLine.Length + exception.DiagnosticOutput.Length)];
}
