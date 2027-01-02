namespace Foam.Analyzers.Models;

/// <summary>
/// A value that flow analysis can follow from one use to the next. A variable is known by the place that
/// declares it, relative to the method start, because another variable or a member can have its name. A name
/// without a declaration means an input.
/// </summary>
internal readonly record struct ValueReference(string Name, int? Declaration = null);
