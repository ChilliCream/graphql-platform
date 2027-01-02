using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

public sealed partial class SharedErrorTests
{
    private const string Version =
        "[QueryType] public static partial class BaseQueries { public static int GetVersion() => 1; }\n";

    // An exception with members that only an ordinary resolver may send.
    private const string HostException =
        """
        public sealed class HostException(string host) : Exception("No answer from " + host)
        {
            public string Host => host;

            public int Retry => 5;
        }

        """;

    // The type of an exception that the author of the schema wrote.
    private const string Fault =
        """
        public sealed class Fault(string text) : Exception(text)
        {
            public int Number => 3;
        }

        public sealed class FaultType : ObjectType<Fault>
        {
            protected override void Configure(IObjectTypeDescriptor<Fault> descriptor)
                => descriptor.BindFieldsExplicitly().Field(fault => fault.Number);
        }

        """;

    private const string StepErrors = "errors { __typename ... on Error { message } }";

    private static readonly Action<IRequestExecutorBuilder> s_configureCodeError =
        static builder => builder.AddMutationConventions().AddErrorInterfaceType<ICodeError>();

    private static readonly Dictionary<string, SharedError> s_sharedErrors = new()
    {
        ["record with Message"] = new("Oops", "new Oops(\"text\", 7)")
        {
            Types = Version + "public sealed record Oops(string Message, int Extra);",
            Ordinary = Change("Oops", "new Oops(\"text\", 7)"),
            Request = RequestChange("message extra"),
            Answer = ChangeError("""{"message":"text","extra":7}"""),
            StepSelection = "errors { ... on Oops { message extra } }",
            StepAnswer = StepError("""{"message":"text","extra":7}""")
        },
        ["blank Message"] = new("Oops", "new Oops(\" \", 7)")
        {
            Types = Version + "public sealed record Oops(string Message, int Extra);",
            Ordinary = Change("Oops", "new Oops(\" \", 7)"),
            Request = RequestChange("message extra"),
            Answer = ChangeError("""{"message":" ","extra":7}"""),
            StepAnswer = StepError("""{"__typename":"Oops","message":"Oops."}""")
        },
        ["returned exception"] = new("HostException", "new HostException(\"secret\")")
        {
            Types = Version + HostException,
            Ordinary = Change("HostException", "new HostException(\"db1\")"),
            Request = "mutation { change { errors { ... on HostError { message host retry } } } }",
            Answer = ChangeError("""{"message":"No answer from db1","host":"db1","retry":5}"""),
            StepSelection = "int",
            StepAnswer = GraphQLError("Host exception.", "HostException")
        },
        ["thrown exception"] = new("HostException", "new HostException(\"secret\")")
        {
            Types = Version + HostException,
            Ordinary =
                """
                [MutationType]
                public static partial class Mutations
                {
                    [Error<HostException>]
                    public static int Change() => throw new HostException("db1");
                }
                """,
            Request = "mutation { change { errors { ... on HostError { message host retry } } } }",
            Answer = ChangeError("""{"message":"No answer from db1","host":"db1","retry":5}"""),
            StepSelection = "int",
            StepAnswer = GraphQLError("Host exception.", "HostException")
        },
        ["exception without members"] = new("TakenException", "new TakenException()")
        {
            Types = Version + "public sealed class TakenException() : Exception(\"The seat is taken.\");",
            Ordinary = Change("TakenException", "new TakenException()"),
            Request = "mutation { change { errors { ... on TakenError { message } } } }",
            Answer = ChangeError("""{"message":"The seat is taken."}"""),
            StepSelection = "int",
            StepAnswer = GraphQLError("Taken exception.", "TakenException")
        },
        ["GraphQLName message"] = new("Oops", "new Oops(\"text\")")
        {
            Types = Version + "public sealed record Oops([property: GraphQLName(\"message\")] string Text);",
            Ordinary = Change("Oops", "new Oops(\"text\")"),
            Request = RequestChange("message"),
            Answer = ChangeError("""{"message":"text"}"""),
            StepAnswer = StepError("""{"__typename":"Oops","message":"Oops."}""")
        },
        ["ignored Message next to a field message"] = new("Oops", "new Oops(\"secret\", \"text\")")
        {
            Types = Version
                + """
                public sealed record Oops(
                    [property: GraphQLIgnore] string Message,
                    [property: GraphQLName("message")] string Text);
                """,
            Ordinary = Change("Oops", "new Oops(\"secret\", \"text\")"),
            Request = RequestChange("message"),
            Answer = ChangeError("""{"message":"text"}"""),
            StepAnswer = StepError("""{"__typename":"Oops","message":"Oops."}""")
        },
        ["method GetMessage"] = new("Oops", "new Oops(7)")
        {
            Types = Version + "public sealed record Oops(int Extra) { public string GetMessage() => \"text\"; }",
            Ordinary = Change("Oops", "new Oops(7)"),
            Request = RequestChange("message extra"),
            Answer = ChangeError("""{"message":"text","extra":7}"""),
            StepAnswer = StepError("""{"__typename":"Oops","message":"Oops."}""")
        },
        ["message of a type class"] = new("Oops", "new Oops(\"text\")")
        {
            Types = Version
                + """
                public sealed record Oops(string Message);

                [ObjectType<Oops>]
                public static partial class OopsNode
                {
                    public static string GetMessage([Parent] Oops oops) => "localized " + oops.Message;

                    public static string GetHint([Parent] Oops oops) => "hint";
                }
                """,
            Ordinary = Change("Oops", "new Oops(\"text\")"),
            Request = RequestChange("message hint"),
            Answer = ChangeError("""{"message":"localized text","hint":"hint"}"""),
            StepSelection = "errors { ... on Oops { message hint } }",
            StepAnswer = StepError("""{"message":"text","hint":"hint"}""")
        },
        ["own type check in the options"] = new("AnyOops", "new Hidden(\"text\")")
        {
            Configure = static builder => builder
                .AddMutationConventions()
                .ModifyOptions(static options => options.DefaultIsOfTypeCheck =
                    static (type, _, value) => type.RuntimeType != typeof(object)
                        && type.RuntimeType.IsInstanceOfType(value)),
            Types = Version
                + """
                public record AnyOops(string Message);

                public sealed record Hidden(string Message) : AnyOops(Message);
                """,
            Ordinary = Change("AnyOops", "new Hidden(\"text\")"),
            Request = "mutation { change { errors { __typename } } }",
            Answer = ChangeError("""{"__typename":"AnyOops"}"""),
            StepAnswer = StepError("""{"__typename":"AnyOops","message":"text"}""")
        },
        ["member of an ordinary union"] = new("Oops", "new Oops(\"\")")
        {
            Types =
                """
                [UnionType("Thing")]
                public interface IThing;

                public sealed record Oops(string Message) : IThing;

                [QueryType]
                public static partial class Queries
                {
                    public static IThing GetThing() => new Oops(" ");
                }

                """,
            Ordinary = Change("Oops", "new Oops(\"text\")"),
            Request = "{ thing { ... on Oops { message } } }",
            Answer = """{"data":{"thing":{"message":" "}}}""",
            StepAnswer = StepError("""{"__typename":"Oops","message":"Oops."}""")
        },
        ["convention disabled on the ordinary field"] = new("Oops", "new Oops(\"\")")
        {
            Types = CreateOutput("public sealed record Oops(string Message);", "new Oops(\" \")"),
            Ordinary =
                """
                [MutationType]
                public static partial class Mutations
                {
                    [Error<Oops>]
                    [UseMutationConvention(Disable = true)]
                    public static int Change() => 1;
                }
                """,
            Request = "{ last { message } }",
            Answer = """{"data":{"last":{"message":" "}}}""",
            StepAnswer = StepError("""{"__typename":"Oops","message":"Oops."}""")
        },
        ["output that holds an exception"] = new("Oops", "new Oops(7, new Fault(\"secret\"))")
        {
            Types = Fault
                + CreateOutput(
                    "public sealed record Oops(int Extra, Fault Cause);",
                    "new Oops(7, new Fault(\"text\"))"),
            Request = "{ last { extra cause { number } } }",
            Answer = """{"data":{"last":{"extra":7,"cause":{"number":3}}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("Oops.", "Oops")
        },
        ["output and error that holds an exception"] = new("Oops", "new Oops(\"text\", new Fault(\"secret\"))")
        {
            Types = Fault
                + CreateOutput(
                    "public sealed record Oops(string Message, Fault Cause);",
                    "new Oops(\"text\", new Fault(\"text\"))"),
            Ordinary = Change("Oops", "new Oops(\"text\", new Fault(\"text\"))"),
            Request = RequestChange("message cause { number }"),
            Answer = ChangeError("""{"message":"text","cause":{"number":3}}"""),
            StepSelection = "int",
            StepAnswer = GraphQLError("text", "Oops")
        },
        ["exception as base type"] = new("AnyOops", "new Hidden()")
        {
            Types = Version
                + """
                public class AnyOops(string text) : Exception(text)
                {
                    public string Host => "db1";
                }

                public sealed class Hidden() : AnyOops("secret");
                """,
            Ordinary = Change("AnyOops", "new AnyOops(\"text\")"),
            Request = "mutation { change { errors { ... on AnyOops { message host } } } }",
            Answer = ChangeError("""{"message":"text","host":"db1"}"""),
            StepSelection = "int",
            StepAnswer = GraphQLError("Any oops.", "AnyOops")
        },
        ["output whose Message is a number"] = new("Oops", "new Oops(7041)")
        {
            Types = CreateOutput("public sealed record Oops(int Message);", "new Oops(5)"),
            Request = "{ last { message } }",
            Answer = """{"data":{"last":{"message":5}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("Oops.", "Oops")
        },
        ["output without Message"] = new("Oops", "new Oops(7)")
        {
            Types = CreateOutput("public sealed record Oops(int Extra);", "new Oops(5)"),
            Request = "{ last { extra } }",
            Answer = """{"data":{"last":{"extra":5}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("Oops.", "Oops")
        },
        ["output whose Message can be null"] = new("Oops", "new Oops(\"text\")")
        {
            Types = CreateOutput("public sealed record Oops(string? Message);", "new Oops(null)"),
            Request = "{ last { message } }",
            Answer = """{"data":{"last":{"message":null}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("text", "Oops")
        },
        ["output with an own type class"] = new("Oops", "new Oops(7)")
        {
            Types = "public sealed class OopsType : ObjectType<Oops>;\n"
                + CreateOutput("public sealed record Oops(int Extra);", "new Oops(5)"),
            Request = "{ last { extra } }",
            Answer = """{"data":{"last":{"extra":5}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("Oops.", "Oops")
        },
        ["output and own error interface"] = new("Oops", "new Oops(\"text\", 7)")
        {
            Configure = s_configureCodeError,
            Types = CreateOutput("public sealed record Oops(string Code, int Extra);", "new Oops(\"last\", 5)"),
            Request = "{ last { __typename code extra } }",
            Answer = """{"data":{"last":{"__typename":"Oops","code":"last","extra":5}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("Oops.", "Oops")
        },
        ["output type with deprecated Message"] = new("Oops", "new Oops(\"step\")")
        {
            Types = CreateOutput(
                "public sealed record Oops([property: GraphQLDeprecated(\"old\")] string Message);",
                "new Oops(\"last\")"),
            Request = "{ last { __typename message } }",
            Answer = """{"data":{"last":{"__typename":"Oops","message":"last"}}}""",
            StepSelection = "int",
            StepAnswer = GraphQLError("step", "Oops")
        },
        ["own error interface with deprecated message"] = new("Oops", "new Oops(\"step\")")
        {
            Configure = static builder => builder
                .AddMutationConventions()
                .AddErrorInterfaceType<IDeprecatedMessageError>(),
            Types = Version + "public sealed record Oops([property: GraphQLDeprecated(\"old\")] string Message);",
            Ordinary = Change("Oops", "new Oops(\"text\")"),
            Request = RequestChange("message"),
            Answer = ChangeError("""{"message":"text"}"""),
            StepSelection = "errors { ... on DeprecatedMessageError { message } }",
            StepAnswer = StepError("""{"message":"step"}""")
        },
        ["own error interface without message"] = new("Oops", "new Oops(\"step\", 7)")
        {
            Configure = s_configureCodeError,
            Types = Version + "public sealed record Oops(string Code, int Extra);",
            Ordinary = Change("Oops", "new Oops(\"text\", 7)"),
            Request = RequestChange("code extra"),
            Answer = ChangeError("""{"code":"text","extra":7}"""),
            StepSelection = "errors { ... on CodeError { code } ... on Oops { extra } }",
            StepAnswer = StepError("""{"code":"step","extra":7}""")
        },
        ["own error interface whose message can be null"] = new("Oops", "new Oops(null)")
        {
            Configure = static builder => builder
                .AddMutationConventions()
                .AddErrorInterfaceType<IOptionalMessageError>(),
            Types = Version + "public sealed record Oops(string? Message);",
            Ordinary = Change("Oops", "new Oops(null)"),
            Request = RequestChange("message"),
            Answer = ChangeError("""{"message":null}"""),
            StepSelection = "errors { ... on OptionalMessageError { message } }",
            StepAnswer = StepError("""{"message":"Oops."}""")
        }
    };

    private static string Change(string error, string value)
        => $$"""

            [MutationType]
            public static partial class Mutations
            {
                [Error<{{error}}>]
                public static FieldResult<int> Change() => new({{value}});
            }
            """;

    private static string CreateOutput(string type, string value)
        => $$"""
            {{type}}

            [QueryType]
            public static partial class Queries
            {
                public static Oops GetLast() => {{value}};
            }

            """;

    private static string RequestChange(string fields)
        => $"mutation {{ change {{ errors {{ ... on Oops {{ {fields} }} }} }} }}";

    private static string ChangeError(string error) => "{\"data\":{\"change\":{\"errors\":[" + error + "]}}}";

    private static string StepError(string error) => "{\"data\":{\"failToChange\":{\"errors\":[" + error + "]}}}";

    private static string GraphQLError(string message, string code)
        => "{\"errors\":[{\"message\":\"" + message + "\",\"path\":[\"failToChange\"],\"extensions\":{\"code\":\""
            + code + "\"}}],\"data\":null}";

    /// <summary>
    /// An error type that an ordinary resolver and a step use.
    /// </summary>
    /// <param name="Error">The error type that the step declares.</param>
    /// <param name="Value">The error that the step returns.</param>
    private sealed record SharedError(string Error, string Value)
    {
        public Action<IRequestExecutorBuilder> Configure { get; init; } =
            static builder => builder.AddMutationConventions();

        public required string Types { get; init; }

        public string Ordinary { get; init; } =
            "[MutationType] public static partial class Mutations { public static int Change() => 1; }";

        public required string Request { get; init; }

        public required string Answer { get; init; }

        public string StepSelection { get; init; } = StepErrors;

        public required string StepAnswer { get; init; }
    }
}
