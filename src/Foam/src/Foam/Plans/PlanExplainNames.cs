namespace Foam;

internal sealed class PlanExplainNames
{
    private readonly Dictionary<string, string> _firstNames = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _collisions = [with(StringComparer.Ordinal)];
    private readonly HashSet<Type> _registeredTypes = [];
    private readonly HashSet<string> _registeredText = [with(StringComparer.Ordinal)];

    public void Add(Type type)
    {
        if (_registeredTypes.Add(type))
        {
            DiagnosticTypeName.Format(type, RegisterType);
        }
    }

    public void Add(string name)
    {
        if (_registeredText.Add(name))
        {
            DiagnosticTypeName.Shorten(name, RegisterName);
        }
    }

    public string Format(Type type) => DiagnosticTypeName.Format(type, NeedsNamespace);

    public string Format(string type) => DiagnosticTypeName.Shorten(type, (name, _) => _collisions.Contains(name));

    private bool NeedsNamespace(Type type)
        => _collisions.Contains(CollisionKey(type, DiagnosticTypeName.FormatName(type)));

    private bool RegisterType(Type type)
    {
        var name = DiagnosticTypeName.FormatName(type);
        var fullName = type.Namespace is { Length: > 0 } typeNamespace ? $"{typeNamespace}.{name}" : name;
        return RegisterName(CollisionKey(type, name), fullName);
    }

    private bool RegisterName(string name, string fullName)
    {
        if (!_firstNames.TryAdd(name, fullName) && _firstNames[name] != fullName)
        {
            _collisions.Add(name);
        }

        return false;
    }

    private static string CollisionKey(Type type, string name)
    {
        for (var containing = type.DeclaringType; containing is not null; containing = containing.DeclaringType)
        {
            if (typeof(IStep).IsAssignableFrom(containing) && !typeof(IStep).IsAssignableFrom(type))
            {
                return name[(name.LastIndexOf('.') + 1)..];
            }
        }

        return name;
    }
}
