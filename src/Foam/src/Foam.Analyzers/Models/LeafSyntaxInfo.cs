using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record LeafSyntaxInfo(
    EquatableArray<string> Errors,
    EquatableArray<ErrorTypeInfo> ErrorTypes,
    bool CanFail,
    bool HasRejectedOutcome) : SyntaxInfo;
