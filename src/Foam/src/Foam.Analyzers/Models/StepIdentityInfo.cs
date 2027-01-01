namespace Foam.Analyzers.Models;

/// <summary>
/// Identifies a step declaration within its assembly.
/// </summary>
internal readonly record struct StepIdentityInfo(string Namespace, string Name, int Arity, bool IsGrouped = false)
{
    public const int MaximumArity = 2;

    public int? PrivateOwnerArity { get; init; }

    public StepIdentityInfo PrivateOwner
    {
        get
        {
            var separator = Namespace.LastIndexOf('.');
            return new(
                separator < 0 ? "" : Namespace.Substring(0, separator),
                Namespace.Substring(separator + 1),
                PrivateOwnerArity.GetValueOrDefault(),
                IsGrouped);
        }
    }

    public string DisplayName => Namespace.Length == 0 ? Name : Namespace + "." + Name;

    public string GetMetadataName(StepGroupInfo? group = null)
    {
        var scope = (group?.Namespace ?? Namespace).Replace("@", "");
        var name = Arity == 0 ? Name : Name + "`" + Arity;
        if (group is not null)
        {
            name = string.Join("+", group.Types.Select(static type => type.Name)) + "+" + name;
        }

        return scope.Length == 0 ? name : scope + "." + name;
    }
}
