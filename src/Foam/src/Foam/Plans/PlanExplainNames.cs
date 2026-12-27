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

    private bool NeedsNamespace(Type type) => _collisions.Contains(DiagnosticTypeName.FormatName(type));

    private bool RegisterType(Type type)
    {
        var name = DiagnosticTypeName.FormatName(type);
        RegisterName(name, QualifiedName(type, name));
        return false;
    }

    private bool RegisterName(string name, string fullName)
    {
        if (!_firstNames.TryAdd(name, fullName) && _firstNames[name] != fullName)
        {
            _collisions.Add(name);
        }

        return false;
    }

    private static string QualifiedName(Type type, string name)
        => type.DeclaringType is { } containing
            ? $"{QualifiedName(containing, DiagnosticTypeName.FormatName(containing))}.{name}"
        : type.Namespace is { Length: > 0 } typeNamespace ? $"{typeNamespace}.{name}" : name;
}
