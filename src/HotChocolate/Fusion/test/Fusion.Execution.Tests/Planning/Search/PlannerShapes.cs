using System.Globalization;
using System.Text;

namespace HotChocolate.Fusion.Planning.Search;

internal static class PlannerShapes
{
    public static (string[] Schemas, string Operation) Independent(int count)
        => Build(count, Shape.Independent);

    public static (string[] Schemas, string Operation) Shareable(int count)
        => Build(count, Shape.Shareable);

    public static (string[] Schemas, string Operation) Nested(int count)
        => Build(count, Shape.Nested);

    public static (string[] Schemas, string Operation) WithRequirement(int count)
        => Build(count, Shape.Requirement);

    public static (string[] Schemas, string Operation) WithAlternateKey(int count)
        => Build(count, Shape.AlternateKey);

    public static (string[] Schemas, string Operation) WithSharedField(int count)
        => Build(count, Shape.SharedField);

    private static (string[] Schemas, string Operation) Build(int count, Shape shape)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var schemas = new List<string>
        {
            """
            # name: a
            type Query { userById(id: ID!): User @lookup }
            type User { id: ID! name: String }
            """
        };
        var operation = new StringBuilder("{ userById(id: \"1\") { name");

        for (var i = 0; i < count; i++)
        {
            var field = string.Create(CultureInfo.InvariantCulture, $"field{i}");
            var (fields, extraTypes, selection) = shape switch
            {
                Shape.Shareable when count > 1 => (
                    string.Create(CultureInfo.InvariantCulture,
                        $"{field}: String @shareable field{(i + count - 1) % count}: String @shareable"),
                    "",
                    field),
                Shape.Shareable => ($"{field}: String @shareable", "", field),
                Shape.Nested => (
                    string.Create(CultureInfo.InvariantCulture, $"{field}: String nest{i}: Thing"),
                    "type Thing { id: ID! @shareable }",
                    string.Create(CultureInfo.InvariantCulture, $"{field} nest{i} {{ detail }}")),
                Shape.AlternateKey when i == 0 => ($"{field}: String email: String! @shareable", "", field),
                _ => ($"{field}: String", "", field)
            };
            schemas.Add(UserSchema(string.Create(CultureInfo.InvariantCulture, $"s{i}"), fields, extraTypes));
            operation.Append(' ').Append(selection);
        }

        switch (shape)
        {
            case Shape.Shareable when count == 1:
                schemas.Add(UserSchema("s1", "field0: String @shareable", ""));
                break;

            case Shape.Nested:
                schemas.Add(
                    """
                    # name: t
                    type Query { thingById(id: ID! @is(field: "id")): Thing @lookup @internal }
                    type Thing { id: ID! detail: String }
                    """);
                break;

            case Shape.Requirement:
                schemas.Add(UserSchema("sr", """fieldR(arg: String @require(field: "field0")): String""", ""));
                operation.Append(" fieldR");
                break;

            case Shape.AlternateKey:
                schemas.Add(
                    """
                    # name: se
                    type Query { userByEmail(email: String! @is(field: "email")): User @lookup @internal }
                    type User { email: String! @shareable fieldE: String }
                    """);
                operation.Append(" fieldE");
                break;

            case Shape.SharedField:
                schemas.Add(UserSchema("sh0", "shared: String @shareable", ""));
                schemas.Add(UserSchema("sh1", "shared: String @shareable", ""));
                operation.Append(" shared");
                break;
        }

        operation.Append(" } }");
        return ([.. schemas], operation.ToString());
    }

    private static string UserSchema(string name, string fields, string extraTypes)
        => $$"""
            # name: {{name}}
            type Query { lookup_{{name}}(id: ID! @is(field: "id")): User @lookup @internal }
            type User { id: ID! {{fields}} }
            {{extraTypes}}
            """;

    private enum Shape
    {
        Independent,
        Shareable,
        Nested,
        Requirement,
        AlternateKey,
        SharedField
    }
}
