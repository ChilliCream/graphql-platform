using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Foam;

namespace ProjectTracker.Inspection;

internal static class PlanTools
{
    private static readonly JsonSerializerOptions s_jsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new TypeNameConverter() }
    };

    internal static string ToJson(PlanNode root)
        => JsonSerializer.Serialize(Describe(root), s_jsonOptions);

    internal static string ToMermaid(PlanNode root)
    {
        var builder = new StringBuilder("flowchart TD\n");
        Draw(Describe(root), "n0");
        return builder.ToString();

        void Draw(Description node, string id)
        {
            var label = node.Name is { } name ? $"{node.Kind} {name}" : node.Kind;
            builder.Append("  ").Append(id).Append("[\"").Append(EscapeMermaid(label)).Append("\"]\n");
            for (var index = 0; index < node.Children.Count; index++)
            {
                var childId = id + "_" + index.ToString(CultureInfo.InvariantCulture);
                Draw(node.Children[index], childId);
                builder.Append("  ").Append(id).Append(" --> ").Append(childId).Append('\n');
            }
        }
    }

    internal static IEnumerable<string> CheckServices(PlanNode root, Func<Type, bool> isRegistered)
    {
        var tree = Describe(root);
        var calls = Descendants(tree).Where(static node => node.Kind == nameof(PlanNodeType.Call)).ToArray();
        foreach (var service in calls.SelectMany(static node => node.Contract?.Services ?? [])
            .Distinct().OrderBy(static type => type.FullName, StringComparer.Ordinal))
        {
            yield return isRegistered(service) ? $"Registered: {service}" : $"Missing: {service}";
        }

        if (calls.Any(static call => call.Contract is not { HasCompleteServices: true }))
        {
            yield return "Unknown: service metadata is incomplete.";
        }
    }

    internal static string FormatSource(SourceLocation? source)
        => source is { } location
            ? FormattableString.Invariant($"{location.Path}:{location.Line}:{location.Column}")
            : "unknown source";

    private static Description Describe(PlanNode root)
    {
        var visitor = new InspectionVisitor();
        visitor.Visit(root);
        return visitor.Root;
    }

    private static IEnumerable<Description> Descendants(Description node)
    {
        yield return node;
        foreach (var child in node.Children.SelectMany(Descendants))
        {
            yield return child;
        }
    }

    private static string EscapeMermaid(string value)
    {
        var builder = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) || rune.Value is ' ' or '.' or ':' or '_' or '-')
            {
                builder.Append(rune);
            }
            else
            {
                builder.Append('#').Append(rune.Value.ToString(CultureInfo.InvariantCulture)).Append(';');
            }
        }
        return builder.ToString();
    }

    private sealed class InspectionVisitor : PlanVisitor
    {
        private readonly Stack<Description> _parents = new();
        private readonly HashSet<PlanNode> _active = [with(ReferenceEqualityComparer.Instance)];

        public Description Root { get; private set; } = null!;

        public override PlanNode Visit(PlanNode node)
        {
            var item = new Description(node);
            if (_parents.TryPeek(out var parent))
            {
                parent.Children.Add(item);
            }
            else
            {
                Root = item;
            }
            if (!_active.Add(node))
            {
                return node;
            }

            _parents.Push(item);
            try
            {
                return base.Visit(node);
            }
            finally
            {
                _parents.Pop();
                _active.Remove(node);
            }
        }

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node)
        {
            var item = _parents.Peek();
            item.Name = typeof(TStep).Name;
            item.Contract = node.Contract;
            item.DeclaredErrors = node.DeclaredErrors.Select(static error => error.FullName).ToArray();
            item.ParametersRead = node.ParametersRead.Select(static parameter => parameter.Name).ToArray();
            return base.VisitCall(node);
        }
    }

    private sealed class TypeNameConverter : JsonConverter<Type>
    {
        public override Type Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, Type value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString());
    }

    private sealed class Description(PlanNode node)
    {
        public string Kind { get; } = node.NodeType.ToString();
        public SourceLocation? Location { get; } = node.Location;
        public string? Name { get; set; } = (node as ParameterNode)?.Name;
        public CallContract? Contract { get; set; }
        public string?[]? DeclaredErrors { get; set; }
        public string[]? ParametersRead { get; set; }
        public List<Description> Children { get; } = [];
    }
}
