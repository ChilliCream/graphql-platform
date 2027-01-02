using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Defers reading the message parts until Roslyn asks for the descriptor's format.
/// </summary>
internal sealed class DiagnosticMessageFormat(Func<string> format) : LocalizableString
{
    private readonly Func<string> _format = format;

    protected override string GetText(IFormatProvider? formatProvider) => _format();

    protected override int GetHash() => _format.GetHashCode();

    protected override bool AreEqual(object? other)
        => other is DiagnosticMessageFormat message && _format.Equals(message._format);
}
