using System.Globalization;
using System.Text;

namespace HotChocolate.Fusion.Planning.Search;

internal static class PlannerFuzzGenerator
{
    public static (string[] Schemas, string Operation) Generate(int seed)
    {
        var random = new SeededRandom(seed);
        var schemaCount = random.Next(2, 6);
        var schemas = new List<string>();
        var aHasEmail = random.NextDouble() < 0.5;
        var sharedEverywhere = random.NextDouble() < 0.3;
        var selections = new List<string> { "name" };
        var userScalars = new List<string> { "name" };
        var allFields = new List<string>();
        var productFields = new List<string>();

        var sb = new StringBuilder();
        sb.AppendLine("# name: a");
        sb.AppendLine("type Query {");
        sb.AppendLine("  userById(id: ID!): User @lookup");
        sb.AppendLine("  users: [User]");
        sb.AppendLine("}");
        sb.AppendLine("type User {");
        sb.AppendLine("  id: ID!");
        sb.AppendLine("  name: String");
        if (aHasEmail)
        {
            sb.AppendLine("  email: String! @shareable");
        }
        sb.AppendLine("}");
        schemas.Add(sb.ToString().ReplaceLineEndings("\n"));

        for (var i = 0; i < schemaCount; i++)
        {
            sb.Clear();
            var hasId = random.NextDouble() < 0.85;
            var hasEmail = random.NextDouble() < 0.4 || !hasId;
            var lookupById = hasId && (random.NextDouble() < 0.9 || !hasEmail);
            var lookupByEmail = hasEmail && (random.NextDouble() < 0.6 || !lookupById);
            var body = new StringBuilder();
            var extra = new StringBuilder();

            if (hasId)
            {
                body.AppendLine("  id: ID!");
            }

            if (hasEmail)
            {
                body.AppendLine("  email: String! @shareable");
            }

            var n = random.Next(1, 3);
            for (var j = 0; j < n; j++)
            {
                var field = string.Create(CultureInfo.InvariantCulture, $"f{i}_{j}");
                body.AppendLine($"  {field}: String");
                allFields.Add(field);
                userScalars.Add(field);
            }

            if (sharedEverywhere && random.NextDouble() < 0.6)
            {
                body.AppendLine("  shared: String @shareable");
                allFields.Add("shared");
            }

            if (random.NextDouble() < 0.3)
            {
                body.AppendLine(CultureInfo.InvariantCulture, $"  o{i}: Info{i}");
                extra.AppendLine(CultureInfo.InvariantCulture, $"type Info{i} {{ x: String y: String }}");
                allFields.Add(string.Create(CultureInfo.InvariantCulture, $"o{i} {{ x y }}"));
            }

            if (random.NextDouble() < 0.3)
            {
                body.AppendLine(CultureInfo.InvariantCulture, $"  friend{i}: User");
                allFields.Add(string.Create(CultureInfo.InvariantCulture, $"friend{i} {{ @@USER@@ }}"));
            }

            if (random.NextDouble() < 0.2)
            {
                body.AppendLine(CultureInfo.InvariantCulture, $"  r{i}(arg: String @require(field: \"name\")): String");
                allFields.Add(string.Create(CultureInfo.InvariantCulture, $"r{i}"));
            }

            var hasProduct = random.NextDouble() < 0.3;
            if (hasProduct)
            {
                body.AppendLine(CultureInfo.InvariantCulture, $"  p{i}: Product");
                extra.AppendLine(CultureInfo.InvariantCulture, $"type Product {{ id: ID! pf{i}: String }}");
                productFields.Add(string.Create(CultureInfo.InvariantCulture, $"pf{i}"));
                allFields.Add(string.Create(CultureInfo.InvariantCulture, $"p{i} {{ @@PRODUCT@@ }}"));
            }

            sb.AppendLine(CultureInfo.InvariantCulture, $"# name: s{i}");
            sb.AppendLine("type Query {");
            if (lookupById)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  lkId{i}(id: ID! @is(field: \"id\")): User @lookup @internal");
            }
            if (lookupByEmail)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  lkEmail{i}(email: String! @is(field: \"email\")): User @lookup @internal");
            }
            if (hasProduct)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  prod{i}(id: ID! @is(field: \"id\")): Product @lookup @internal");
            }
            sb.AppendLine("}");
            sb.AppendLine("type User {");
            sb.Append(body);
            sb.AppendLine("}");
            sb.Append(extra);
            schemas.Add(sb.ToString().ReplaceLineEndings("\n"));
        }

        var seenFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in allFields)
        {
            if (seenFields.Add(field) && random.NextDouble() < 0.75)
            {
                selections.Add(field);
            }
        }

        if (random.NextDouble() < 0.2)
        {
            selections.Add("id");
        }

        if (random.NextDouble() < 0.2)
        {
            selections.Remove("name");
        }

        if (selections.Count == 0)
        {
            selections.Add("name");
        }

        var userNested = string.Join(" ", userScalars.Where(_ => random.NextDouble() < 0.5).DefaultIfEmpty("name"));
        var productNested = string.Join(" ", productFields.Where(_ => random.NextDouble() < 0.7).DefaultIfEmpty("id"));
        var inner = string.Join(" ", selections)
            .Replace("@@USER@@", userNested, StringComparison.Ordinal)
            .Replace("@@PRODUCT@@", productNested, StringComparison.Ordinal);
        var root = random.NextDouble() < 0.7 ? "userById(id: \"1\")" : "users";
        return (schemas.ToArray(), $"{{ {root} {{ {inner} }} }}");
    }

    // SplitMix32 produces the same sequence for a seed on every platform.
    private struct SeededRandom(int seed)
    {
        private uint _state = unchecked((uint)seed);

        public int Next(int min, int max)
            => min + (int)(NextDouble() * (max - min));

        public double NextDouble()
        {
            unchecked
            {
                var value = _state += 0x9E3779B9u;
                value = (value ^ (value >> 16)) * 0x21F0AAADu;
                value = (value ^ (value >> 15)) * 0x735A2D97u;
                return (value ^ (value >> 15)) / 4294967296.0;
            }
        }
    }
}
