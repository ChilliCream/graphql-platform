namespace Foam.Analyzers.Models;

/// <summary>
/// Identifies a step declaration within its assembly.
/// </summary>
internal readonly record struct StepIdentityInfo(string Namespace, string Name, int Arity)
{
    public const int MaximumArity = 2;

    public string DisplayName => Namespace.Length == 0 ? Name : Namespace + "." + Name;
}
