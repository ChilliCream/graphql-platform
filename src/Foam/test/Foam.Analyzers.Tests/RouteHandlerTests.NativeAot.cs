using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class RouteHandlerTests
{
    private const string NativeTypes = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        using System.Reflection;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.Metadata;

        namespace Demo;

        public readonly record struct Key(int Value)
        {
            public static ValueTask<Key> BindAsync(HttpContext context) => new(new Key(1));
        }

        public sealed record ClassKey(int Value)
        {
            public static ValueTask<ClassKey> BindAsync(HttpContext context) => new(new ClassKey(1));
        }

        public sealed record Form(string Name);
        public sealed record Group(Key Key);
        public sealed record GroupBody([Microsoft.AspNetCore.Mvc.FromBody] Key Value);
        public sealed record GroupService([Microsoft.AspNetCore.Mvc.FromServices] Service Value);
        public sealed record GroupForm([Microsoft.AspNetCore.Mvc.FromForm] Form Value);
        public sealed record GroupMetadata(WithMetadata Item);

        public sealed record ComputedGroup(int Id)
        {
            public Key Value => new(Id);
        }

        public sealed class ReadOnlyGroup
        {
            public int Id { get; set; }
            public Key Value => new(Id);
        }

        public readonly record struct NullableKey(int Value)
        {
            public static ValueTask<NullableKey?> BindAsync(HttpContext context) => new(new NullableKey(1));
        }

        public interface IBindKey<TSelf> where TSelf : struct, IBindKey<TSelf>
        {
            static ValueTask<TSelf> BindAsync(HttpContext context) => new(default(TSelf));
        }

        public readonly record struct InterfaceKey(int Value) : IBindKey<InterfaceKey>;

        public readonly record struct Parsed(int Value) : IParsable<Parsed>
        {
            static Parsed IParsable<Parsed>.Parse(string text, IFormatProvider? provider) => new(1);

            static bool IParsable<Parsed>.TryParse([NotNullWhen(true)] string? text, IFormatProvider? provider, out Parsed value)
            {
                value = new(1);
                return true;
            }
        }

        public readonly record struct WithMetadata(int Value) : IEndpointParameterMetadataProvider
        {
            public static void PopulateMetadata(ParameterInfo parameter, EndpointBuilder builder) { }
        }

        public sealed record TrimKey(int Value)
        {
            [RequiresUnreferencedCode("Requires reflection.")]
            public static bool TryParse(string? text, out TrimKey key) { key = new(1); return true; }
        }

        public sealed record DynamicKey(int Value)
        {
            [RequiresDynamicCode("Requires runtime code generation.")]
            public static ValueTask<DynamicKey> BindAsync(HttpContext context, ParameterInfo parameter)
                => new(new DynamicKey(1));
        }

        public sealed class UnsafeGroup
        {
            [RequiresUnreferencedCode("Requires reflection.")]
            public UnsafeGroup(int value) => Value = value;
            public int Value { get; }
        }

        public sealed record Service(int Id)
        {
            [RequiresDynamicCode("Requires runtime code generation.")]
            public static ValueTask<Service> BindAsync(HttpContext context) => new(new Service(1));
        }

        public sealed record Other(string Name)
        {
            [RequiresUnreferencedCode("Requires reflection.")]
            public void Load() { }
        }
        """;

    [Theory]
    [InlineData("Key key", "key", "Key")]
    [InlineData("Key? key", "key", "Key")]
    [InlineData("NullableKey key", "key", "NullableKey")]
    [InlineData("InterfaceKey key", "key", "InterfaceKey")]
    [InlineData("[AsParameters] Group query", "query.Key", "Key")]
    public async Task Analyze_Should_ReportFOAM609_When_AParameterIsAStructWithBindAsync(
        string parameter,
        string name,
        string type)
    {
        // arrange
        var run = CompileNative($"app.MapGet(\"/\", ({parameter}) => Find(1));");

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        AssertNativeWarning(
            run,
            issues,
            "MapGet",
            name,
            $"'{type}' is a struct with 'BindAsync', and this endpoint answers 500 there. Make '{type}' a class.");
    }

    [Theory]
    [InlineData("[FromForm] Form form", "form", "Form")]
    [InlineData("[FromForm] List<string> form", "form", "List<string>")]
    [InlineData("[FromForm] Dictionary<string, string> form", "form", "Dictionary<string, string>")]
    [InlineData("[AsParameters] GroupForm form", "form.Value", "Form")]
    public async Task Analyze_Should_ReportFOAM609_When_AParameterRequiresFormModelBinding(
        string parameter,
        string name,
        string type)
    {
        // arrange
        var run = CompileNative($"app.MapPost(\"/\", ({parameter}) => Find(1));");

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        AssertNativeWarning(
            run,
            issues,
            "MapPost",
            name,
            $"ASP.NET Core cannot read '{type}' from a form there, and every endpoint of the application answers 500. Take the form values as single parameters.");
    }

    [Fact]
    public async Task Analyze_Should_ReportFOAM609_When_TheHandlerIsAVariable()
    {
        // arrange
        var run = CompileNative("Func<int, IStep<int, Never>> handler = id => Find(id); app.MapGet(\"/\", handler);");

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", Mapping(run).ContainingType.Name);
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM609", DiagnosticSeverity.Warning, "handler"), (issue.Id, issue.Severity, Span(issue)));
        Assert.Equal(
            "'MapGet' gets its handler from 'handler', and Foam cannot see its parameters in a Native AOT application. "
                + "Write the lambda in the call."
                + DiagnosticMessages.Docs("FOAM609"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("T")]
    [InlineData("PrivateKey")]
    [InlineData("FileLocal")]
    public async Task Analyze_Should_ReportFOAM609_When_TheCompilerCannotNameATypeWithABinder(string type)
    {
        // arrange
        var run = CompileNative(
            $"app.MapGet(\"/\", ({type} value) => Find(1));",
            """
            file sealed record FileLocal(int Value)
            {
                public static bool TryParse(string? text, out FileLocal key)
                {
                    key = new(1);
                    return true;
                }
            }
            """);

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        AssertNativeWarning(
            run,
            issues,
            "MapGet",
            "value",
            $"Foam cannot name '{type}' in generated code, so the trimmer removes what the binding reads. Use a type that is at least internal and has no type parameter.");
    }

    [Theory]
    [InlineData("WithMetadata item", "item")]
    [InlineData("[AsParameters] GroupMetadata item", "item.Item")]
    public async Task Analyze_Should_ReportFOAM609_When_AParameterIsAStructWithMetadata(string parameter, string name)
    {
        // arrange
        var run = CompileNative($"app.MapGet(\"/\", ({parameter}) => Find(1));");

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        AssertNativeWarning(
            run,
            issues,
            "MapGet",
            name,
            "'WithMetadata' is a struct that implements 'IEndpointParameterMetadataProvider', and every endpoint of the application answers 500 there. Make 'WithMetadata' a class.");
    }

    [Theory]
    [InlineData("TrimKey", "TrimKey.TryParse", "RequiresUnreferencedCode", "Requires reflection.")]
    [InlineData("DynamicKey", "DynamicKey.BindAsync", "RequiresDynamicCode", "Requires runtime code generation.")]
    [InlineData(
        "[AsParameters] UnsafeGroup",
        "UnsafeGroup constructor",
        "RequiresUnreferencedCode",
        "Requires reflection.")]
    public async Task Analyze_Should_ReportFOAM609_When_TheBinderDeclaresAnAotRequirement(
        string parameter,
        string binder,
        string attribute,
        string reason)
    {
        // arrange
        var run = CompileNative($"app.MapGet(\"/\", ({parameter} item) => Find(1));");

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        AssertNativeWarning(
            run,
            issues,
            "MapGet",
            "item",
            $"The binder '{binder}' has [{attribute}]: {reason} Use a binder that works in Native AOT.");
    }

    [Theory]
    [InlineData("app.MapGet(\"/\", (ClassKey key) => Find(key.Value));")]
    [InlineData(
        "app.MapPost(\"/\", ([FromForm] string text, [FromForm] int number, [FromForm] IFormFile file) => Find(number));")]
    [InlineData("app.MapPost(\"/\", ([FromForm] Guid id) => Find(1));")]
    [InlineData("app.MapGet(\"/\", ([FromServices] Service service) => Find(service.Id));")]
    [InlineData("app.MapGet(\"/\", (Other other) => Find(1));")]
    [InlineData("app.MapGet(\"/\", ([FromBody] Key key) => Find(1));")]
    [InlineData("app.MapGet(\"/\", (Func<ClassKey, IStep<int, Never>>)(key => Find(key.Value)));")]
    [InlineData("app.MapGet(\"/\", delegate (ClassKey key) { return Find(key.Value); });")]
    [InlineData("app.MapGet(\"/\", ([FromServices] Private value) => Find(1));")]
    [InlineData(
        "app.MapGet(\"/\", ([Microsoft.Extensions.DependencyInjection.FromKeyedServices(\"key\")] Private value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", ([FromServices] T value) => Find(1));")]
    [InlineData(
        "app.MapGet(\"/\", ([Microsoft.Extensions.DependencyInjection.FromKeyedServices(\"key\")] T value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", (Private value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", (PrivateColor value) => Find(1));")]
    [InlineData("app.MapPost(\"/\", ([AsParameters] GroupBody value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", ([AsParameters] GroupService value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", ([AsParameters] ComputedGroup value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", ([AsParameters] ReadOnlyGroup value) => Find(1));")]
    [InlineData("app.MapPost(\"/\", (Key[] value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", (WithMetadata? value) => Find(1));")]
    [InlineData("app.MapGet(\"/\", (WithMetadata[] value) => Find(1));")]
    [InlineData("app.MapPost(\"/\", ([FromForm] Uri value) => Find(1));")]
    [InlineData("app.MapPost(\"/\", ([FromForm] Parsed value) => Find(1));")]
    public async Task Analyze_Should_AcceptTheParameter_When_ItDoesNotRequireUnsupportedBinding(string body)
    {
        // arrange
        var run = CompileNative(body);

        // act
        var issues = await AnalyzeNativeAsync(run);

        // assert
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", Mapping(run).ContainingType.Name);
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Analyze_Should_ReportNoFOAM609_When_TheProjectDoesNotPublishWithNativeAot(string? enabled)
    {
        // arrange
        var run = CompileNative("app.MapGet(\"/\", (Key key) => Find(1));");

        // act
        var issues = await AnalyzeNativeAsync(run, enabled);

        // assert
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", Mapping(run).ContainingType.Name);
        Assert.Empty(issues);
    }

    private static RunResult CompileNative(string body, string extra = "")
    {
        var test = Compile(body, extra);
        test.Add(NativeTypes, "Bindings.cs");
        return test.Run();
    }

    private static Task<Diagnostic[]> AnalyzeNativeAsync(RunResult run, string? enabled = "true")
        => run.AnalyzeAsync(CompilationTest.WithBuildProperty("EnableAotAnalyzer", enabled));

    private static void AssertNativeWarning(
        RunResult run,
        Diagnostic[] issues,
        string method,
        string parameter,
        string advice)
    {
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", Mapping(run).ContainingType.Name);
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM609", DiagnosticSeverity.Warning), (issue.Id, issue.Severity));
        Assert.EndsWith(" " + parameter.Split('.')[0], Span(issue), StringComparison.Ordinal);
        Assert.Equal(
            $"'{method}' cannot bind '{parameter}' in a Native AOT application. "
                + advice
                + DiagnosticMessages.Docs("FOAM609"),
            issue.GetMessage());
    }
}
