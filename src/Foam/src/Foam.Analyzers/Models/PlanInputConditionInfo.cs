using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal readonly record struct PlanInputConditionInfo(
    string Input,
    EquatableArray<string> Requires,
    EquatableArray<string> Ensures);
