using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record ClosedAnswerInfo(
    AnswerCallInfo Authored,
    ValueReference Subject,
    string Fact,
    EquatableArray<string> PrivateScopes);
