using System.Reflection;
using System.Runtime.Loader;
using HotChocolate.Execution;
using HotChocolate.Types.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types;

public sealed class StepResolverTests
{
    private const string StepAttributeSource =
        """
        namespace Foam
        {
            public sealed class StepAttribute : System.Attribute;
        }
        """;

    private const string StepSource =
        """
        namespace TestNamespace
        {
            [Foam.Step]
            public sealed record GetProductById(int Id);

            [Foam.Step]
            public sealed record RenameProduct(int Id, string Name);

            public sealed record Product(int Id, string Name);
        }
        """;

    private const string UnmarkedStepSource =
        """
        namespace TestNamespace
        {
            public sealed record GetProductById(int Id);

            public sealed record RenameProduct(int Id, string Name);

            public sealed record Product(int Id, string Name);
        }
        """;

    private const string ResolverSource =
        """
        using HotChocolate;
        using HotChocolate.Types;
        using HotChocolate.Types.Relay;

        namespace TestNamespace
        {
            [QueryType]
            public static partial class ProductQueries
            {
                public static GetProductById GetProduct(int id) => new(id);
            }

            [QueryType]
            public partial class MoreProductQueries
            {
                public GetProductById GetOtherProduct(int id) => new(id);
            }

            [MutationType]
            public static partial class ProductMutations
            {
                public static RenameProduct RenameProduct(int id, string name) => new(id, name);
            }

            [ObjectType<Product>]
            public static partial class ProductNode
            {
                [NodeResolver]
                public static GetProductById GetProductNode(int id) => new(id);

                public static GetProductById GetReplacement([Parent] Product product) => new(product.Id);
            }
        }

        namespace TestNamespace.@event
        {
            public static class ProductOperations
            {
                [Query]
                public static GetProductById GetProduct(int id) => new(id);

                [Mutation]
                public static RenameProduct RenameProduct(int id, string name) => new(id, name);
            }
        }
        """;

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_QueryTypeResolverReturnsStep()
    {
        // arrange
        const string source =
            """
            using System.Reflection;
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors;

            namespace TestNamespace;

            public sealed class FooAttribute : ObjectFieldDescriptorAttribute
            {
                protected override void OnConfigure(
                    IDescriptorContext context,
                    IObjectFieldDescriptor descriptor,
                    MemberInfo? member)
                    => descriptor.Directive("foo");
            }

            [QueryType]
            public static partial class Query
            {
                public static GetProductById GetProduct(int id) => new(id);

                [Foo]
                public static GetProductById GetProductWithAttribute(int id) => new(id);

                public static Product GetProductWithoutStep(int id) => new(id, "abc");
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_InstanceQueryTypeResolverReturnsStep()
    {
        // arrange
        const string source =
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            public partial class Query
            {
                public GetProductById GetProduct(int id) => new(id);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_StepIsWrappedInTask()
    {
        // arrange
        const string source =
            """
            using System.Threading.Tasks;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                public static Task<GetProductById> GetProductAsync(int id)
                    => Task.FromResult(new GetProductById(id));

                public static ValueTask<GetProductById> GetOtherProductAsync(int id)
                    => new(new GetProductById(id));
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_MutationTypeResolverReturnsStep()
    {
        // arrange
        const string source =
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [MutationType]
            public static partial class Mutation
            {
                public static RenameProduct RenameProduct(int id, string name) => new(id, name);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_ObjectTypeResolverReturnsStep()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [ObjectType<Product>]
            public static partial class ProductNode
            {
                public static GetProductById GetReplacement([Parent] Product product) => new(product.Id);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_NodeResolverReturnsStep()
    {
        // arrange
        const string source =
            """
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace TestNamespace;

            [ObjectType<Product>]
            public static partial class ProductNode
            {
                [NodeResolver]
                public static GetProductById GetProduct(int id) => new(id);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_NodeResolverWithAttributeReturnsStep()
    {
        // arrange
        const string source =
            """
            using System.Reflection;
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors;
            using HotChocolate.Types.Relay;

            namespace TestNamespace;

            public sealed class FooAttribute : ObjectFieldDescriptorAttribute
            {
                protected override void OnConfigure(
                    IDescriptorContext context,
                    IObjectFieldDescriptor descriptor,
                    MemberInfo? member)
                    => descriptor.Directive("foo");
            }

            [ObjectType<Product>]
            public static partial class ProductNode
            {
                [NodeResolver]
                [Foo]
                public static GetProductById GetProduct(int id) => new(id);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_QueryMethodReturnsStep()
    {
        // arrange
        const string source =
            """
            using HotChocolate;

            namespace TestNamespace;

            public static class ProductOperations
            {
                [Query]
                public static GetProductById GetProduct(int id) => new(id);

                [Query]
                public static Product GetProductWithoutStep(int id) => new(id, "abc");
            }

            public static class MoreProductOperations
            {
                [Query]
                public static GetProductById GetOtherProduct(int id) => new(id);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_CallConfigureField_When_MutationMethodReturnsStep()
    {
        // arrange
        const string source =
            """
            using HotChocolate;

            namespace TestNamespace;

            public static class ProductOperations
            {
                [Query]
                public static Product GetProductWithoutStep(int id) => new(id, "abc");

                [Mutation]
                public static RenameProduct RenameProduct(int id, string name) => new(id, name);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_Compile_When_ConfigureFieldIsNotImplemented()
    {
        // arrange
        var compilation = CreateCompilation(ResolverSource, StepSource);

        // act
        var generated = RunGenerator(compilation);

        // assert
        Assert.Empty(GetErrors(generated));
        Assert.Equal(
            [
                "Microsoft.Extensions.DependencyInjection.TestsTypesMutationType"
                    + ".ConfigureField_TestNamespace_event_ProductOperations_RenameProduct",
                "Microsoft.Extensions.DependencyInjection.TestsTypesQueryType"
                    + ".ConfigureField_TestNamespace_event_ProductOperations_GetProduct",
                "TestNamespace.MoreProductQueries.ConfigureField_GetOtherProduct",
                "TestNamespace.ProductMutations.ConfigureField_RenameProduct",
                "TestNamespace.ProductNode.ConfigureField_GetProductNode",
                "TestNamespace.ProductNode.ConfigureField_GetReplacement",
                "TestNamespace.ProductQueries.ConfigureField_GetProduct"
            ],
            GetConfigureFieldMethods(generated));
    }

    [Fact]
    public void Generate_Should_Compile_When_ConfigureFieldIsImplemented()
    {
        // arrange
        const string implementation =
            """
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors.Configurations;

            namespace TestNamespace
            {
                partial class ProductQueries
                {
                    static partial void ConfigureField_GetProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }
                }

                partial class MoreProductQueries
                {
                    static partial void ConfigureField_GetOtherProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }
                }

                partial class ProductMutations
                {
                    static partial void ConfigureField_RenameProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }
                }

                partial class ProductNode
                {
                    static partial void ConfigureField_GetProductNode(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }

                    static partial void ConfigureField_GetReplacement(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }
                }
            }

            namespace Microsoft.Extensions.DependencyInjection
            {
                partial class TestsTypesQueryType
                {
                    static partial void ConfigureField_TestNamespace_event_ProductOperations_GetProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }
                }

                partial class TestsTypesMutationType
                {
                    static partial void ConfigureField_TestNamespace_event_ProductOperations_RenameProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                    }
                }
            }
            """;
        var compilation = CreateCompilation(ResolverSource, StepSource, implementation);

        // act
        var generated = RunGenerator(compilation);

        // assert
        Assert.Empty(GetErrors(generated));
    }

    [Fact]
    public async Task Generate_Should_CreateUniqueNames_When_OperationMethodsHaveSimilarNames()
    {
        // arrange
        const string source =
            """
            using HotChocolate;

            namespace TestNamespace;

            public static class Products
            {
                [Query]
                public static GetProductById By_Id(int id) => new(id);

                [Query]
                public static GetProductById _ById(int id) => new(id);

                [Query]
                public static GetProductById Find() => new(1);

                [Query]
                public static GetProductById Find(int id) => new(id);

                public static class @internal
                {
                    [Query]
                    public static GetProductById @default() => new(1);
                }
            }

            public static class Products_By
            {
                [Query]
                public static GetProductById Id(int id) => new(id);
            }

            public static class Products_
            {
                [Query]
                public static GetProductById ById(int id) => new(id);
            }
            """;

        // act
        var snapshot = CreateSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(
        """
        namespace A.B { public static class C { [Query] public static GetProductById Get() => new(1); } }
        namespace A { public static class B_C { [Query] public static GetProductById Get() => new(1); } }
        """,
        "A_B_C_Get",
        "A_B__C_Get")]
    [InlineData(
        """
        namespace A
        {
            public static class O { [Query] public static GetProductById A_B() => new(1); }
            public static class O_A { [Query] public static GetProductById B() => new(1); }
        }
        """,
        "A_O_A__B",
        "A_O__A_B")]
    [InlineData(
        """
        namespace A
        {
            public static class O { [Query] public static GetProductById _B() => new(1); }
            public static class O_ { [Query] public static GetProductById B() => new(1); }
        }
        """,
        "A_O_0__B",
        "A_O___B")]
    [InlineData(
        """
        public static class _O
        {
            [Query] public static GetProductById Get() => new(1);
            [Query] public static GetProductById Get(int id) => new(id);
        }
        """,
        "0__O_Get")]
    public void Generate_Should_Compile_When_OperationMethodsHaveSimilarNames(
        string source,
        params string[] names)
    {
        // arrange
        var sources = new[]
        {
            $"""
            using HotChocolate;
            using TestNamespace;

            {source}
            """,
            StepSource
        };
        var methods = names.Select(
            t => $"static partial void ConfigureField_{t}(IDescriptorExtension<ObjectFieldConfiguration> field) {{ }}");
        var implementation =
            $$"""
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors.Configurations;

            namespace Microsoft.Extensions.DependencyInjection;

            partial class TestsTypesQueryType
            {
                {{string.Join("\n    ", methods)}}
            }
            """;

        // act
        var generated = RunGenerator(CreateCompilation(sources));
        var implemented = RunGenerator(CreateCompilation([.. sources, implementation]));

        // assert
        Assert.Empty(GetErrors(generated));
        Assert.Empty(GetErrors(implemented));
        Assert.Equal(
            names.Select(t => $"Microsoft.Extensions.DependencyInjection.TestsTypesQueryType.ConfigureField_{t}"),
            GetConfigureFieldMethods(generated));
    }

    [Fact]
    public async Task ConfigureField_Should_RunBeforeAttributesOfClassResolvers_When_SchemaIsBuilt()
    {
        // arrange
        const string source =
            """
            using System.Collections.Generic;
            using System.Reflection;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors;
            using HotChocolate.Types.Descriptors.Configurations;
            using HotChocolate.Types.Relay;

            namespace TestNamespace
            {
                public static class Recorder
                {
                    public static List<string> Entries { get; } = [];

                    public static void Complete(IDescriptorExtension<ObjectFieldConfiguration> field)
                    {
                        var configuration = field.Configuration;
                        Entries.Add(
                            $"{configuration.Member!.Name}: "
                                + $"{configuration.MiddlewareConfigurations.Count} middleware, "
                                + $"{configuration.Arguments.Count} arguments");

                        configuration.Type =
                            field.Context.TypeInspector.GetTypeRef(typeof(Product), TypeContext.Output);
                        configuration.MiddlewareConfigurations.Add(
                            new FieldMiddlewareConfiguration(next => async context =>
                            {
                                await next(context);
                                context.Result = new Product(((GetProductById)context.Result!).Id, "abc");
                            }));
                    }
                }

                public sealed class RecordResultAttribute : ObjectFieldDescriptorAttribute
                {
                    protected override void OnConfigure(
                        IDescriptorContext context,
                        IObjectFieldDescriptor descriptor,
                        MemberInfo? member)
                        => descriptor.Use(next => async context =>
                        {
                            await next(context);
                            Recorder.Entries.Add($"{member!.Name}: {context.Result!.GetType().Name}");
                        });
                }

                [QueryType]
                public static partial class Queries
                {
                    [RecordResult]
                    public static GetProductById GetQueryTypeProduct(int id) => new(id);

                    static partial void ConfigureField_GetQueryTypeProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => Recorder.Complete(field);
                }

                [MutationType]
                public static partial class Mutations
                {
                    [RecordResult]
                    public static GetProductById MutationTypeProduct(int id) => new(id);

                    static partial void ConfigureField_MutationTypeProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => Recorder.Complete(field);
                }

                [SubscriptionType]
                public static partial class Subscriptions
                {
                    [Subscribe]
                    [RecordResult]
                    public static GetProductById SubscriptionTypeProduct([EventMessage] int message, int id)
                        => new(id);

                    static partial void ConfigureField_SubscriptionTypeProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => Recorder.Complete(field);
                }

                [ObjectType<Product>]
                public static partial class ProductNode
                {
                    [NodeResolver]
                    [RecordResult]
                    public static GetProductById GetProductNode(int id) => new(id);

                    [RecordResult]
                    public static GetProductById GetReplacement([Parent] Product product, int id) => new(id);

                    static partial void ConfigureField_GetProductNode(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => Recorder.Complete(field);

                    static partial void ConfigureField_GetReplacement(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => Recorder.Complete(field);
                }

                public static class Operations
                {
                    [Query]
                    [RecordResult]
                    public static GetProductById GetQueryMethodProduct(int id) => new(id);

                    [Mutation]
                    [RecordResult]
                    public static GetProductById MutationMethodProduct(int id) => new(id);

                    [Subscription]
                    [Subscribe]
                    [RecordResult]
                    public static GetProductById SubscriptionMethodProduct([EventMessage] int message, int id)
                        => new(id);
                }
            }

            namespace Microsoft.Extensions.DependencyInjection
            {
                partial class TestsTypesQueryType
                {
                    static partial void ConfigureField_TestNamespace_Operations_GetQueryMethodProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => TestNamespace.Recorder.Complete(field);
                }

                partial class TestsTypesMutationType
                {
                    static partial void ConfigureField_TestNamespace_Operations_MutationMethodProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => TestNamespace.Recorder.Complete(field);
                }

                partial class TestsTypesSubscriptionType
                {
                    static partial void ConfigureField_TestNamespace_Operations_SubscriptionMethodProduct(
                        IDescriptorExtension<ObjectFieldConfiguration> field)
                        => TestNamespace.Recorder.Complete(field);
                }
            }
            """;
        var cancellationToken = TestContext.Current.CancellationToken;
        var assembly = LoadAssembly(RunGenerator(CreateCompilation(source, StepSource)));
        var entries = (List<string>)assembly
            .GetType("TestNamespace.Recorder")!
            .GetProperty("Entries")!
            .GetValue(null)!;
        var builder = new ServiceCollection().AddGraphQL().AddGlobalObjectIdentification();
        assembly
            .GetType("Microsoft.Extensions.DependencyInjection.TestsTypesRequestExecutorBuilderExtensions")!
            .GetMethod("AddTestsTypes")!
            .Invoke(null, [builder]);

        // act
        var executor = await builder.BuildRequestExecutorAsync(cancellationToken: cancellationToken);
        var fields = entries.Order(StringComparer.Ordinal).ToArray();
        entries.Clear();

        var queryResult = await executor.ExecuteAsync(
            """
            {
              queryMethodProduct(id: 1) { name }
              queryTypeProduct(id: 1) { replacement(id: 2) { name } }
              node(id: "UHJvZHVjdDox") { ... on Product { name } }
            }
            """,
            cancellationToken);
        var mutationResult = await executor.ExecuteAsync(
            "mutation { mutationMethodProduct(id: 1) { name } mutationTypeProduct(id: 1) { name } }",
            cancellationToken);
        var results = entries.Order(StringComparer.Ordinal).ToArray();

        // assert
        // the fields of resolver classes are completed before the attributes are applied, so that attributes
        // can infer from the completed type. The middleware of an attribute gets what the resolver returns.
        Assert.Equal(
            [
                "GetProductNode: 1 middleware, 0 arguments",
                "GetQueryMethodProduct: 1 middleware, 1 arguments",
                "GetQueryTypeProduct: 0 middleware, 1 arguments",
                "GetReplacement: 0 middleware, 1 arguments",
                "MutationMethodProduct: 1 middleware, 1 arguments",
                "MutationTypeProduct: 0 middleware, 1 arguments",
                "SubscriptionMethodProduct: 1 middleware, 1 arguments",
                "SubscriptionTypeProduct: 0 middleware, 1 arguments"
            ],
            fields);
        Assert.Empty(queryResult.ExpectOperationResult().Errors);
        Assert.Empty(mutationResult.ExpectOperationResult().Errors);
        Assert.Equal(
            [
                "GetProductNode: Product",
                "GetQueryMethodProduct: Product",
                "GetQueryTypeProduct: GetProductById",
                "GetReplacement: GetProductById",
                "MutationMethodProduct: Product",
                "MutationTypeProduct: GetProductById"
            ],
            results);
    }

    [Fact]
    public void Generate_Should_NotDeclareConfigureField_When_FieldIsNotSupported()
    {
        // arrange
        const string source =
            """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Pagination;

            namespace TestNamespace;

            public interface IProduct
            {
                int Id { get; }
            }

            [InterfaceType<IProduct>]
            public static partial class ProductInterface
            {
                public static GetProductById GetReplacement([Parent] IProduct product) => new(product.Id);
            }

            [ObjectType<Product>]
            public static partial class ProductNode
            {
                [BatchResolver]
                public static List<GetProductById> GetReplacement([Parent] List<Product> products)
                    => default!;

                [BatchResolver]
                public static GetSuccessors GetSuccessor([Parent] List<Product> products)
                    => default!;
            }

            [Foam.Step]
            public sealed class GetSuccessors : List<Product>;

            [QueryType]
            public static partial class Query
            {
                public static Task<ProductConnection> GetProductsAsync(
                    GreenDonut.Data.PagingArguments pagingArgs,
                    CancellationToken cancellationToken)
                    => default!;
            }

            public class ProductConnection : ConnectionBase<Product, ProductEdge, ConnectionPageInfo>
            {
                public override IReadOnlyList<ProductEdge> Edges => default!;

                public override ConnectionPageInfo PageInfo => default!;

                public GetProductById GetFirstProduct() => new(1);
            }

            public class ProductEdge : IEdge<Product>
            {
                public Product Node => default!;

                object? IEdge.Node => Node;

                public string Cursor => default!;

                public GetProductById GetReplacement() => new(1);
            }
            """;
        var compilation = CreateCompilation(source, StepSource);

        // act
        var generated = RunGenerator(compilation);

        // assert
        Assert.Empty(GetErrors(generated));
        Assert.Empty(GetConfigureFieldMethods(generated));
    }

    [Theory]
    [InlineData("[QueryType]", "")]
    [InlineData("[ObjectType<Product>]", "")]
    [InlineData("[ObjectType<Product>]", "[NodeResolver]")]
    [InlineData("", "[Query]")]
    public void Generate_Should_UpdateGeneratedCode_When_ReturnTypeInOtherFileBecomesStep(
        string typeAttribute,
        string methodAttribute)
    {
        // arrange
        var source =
            $$"""
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace TestNamespace;

            {{typeAttribute}}
            public static partial class Resolvers
            {
                {{methodAttribute}}
                public static GetProductById GetProduct(int id) => new(id);
            }
            """;
        var cancellationToken = TestContext.Current.CancellationToken;
        var before = CreateCompilation(source, UnmarkedStepSource);
        var after = before.ReplaceSyntaxTree(
            before.SyntaxTrees[1],
            CSharpSyntaxTree.ParseText(StepSource, cancellationToken: cancellationToken));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new GraphQLServerGenerator());

        // act
        driver = driver.RunGeneratorsAndUpdateCompilation(
            before,
            out var generatedBefore,
            out _,
            cancellationToken);
        _ = driver.RunGeneratorsAndUpdateCompilation(
            after,
            out var generatedAfter,
            out _,
            cancellationToken);

        // assert
        Assert.Empty(GetConfigureFieldMethods(generatedBefore));
        Assert.Single(GetConfigureFieldMethods(generatedAfter));
    }

    [Theory]
    [InlineData(StepSource)]
    [InlineData(UnmarkedStepSource)]
    public void Generate_Should_ReuseGeneratedCode_When_OtherFileChanges(string returnTypeSource)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var before = CreateCompilation(ResolverSource, returnTypeSource, "public class Other;");
        var after = before.ReplaceSyntaxTree(
            before.SyntaxTrees[2],
            CSharpSyntaxTree.ParseText("public class Changed;", cancellationToken: cancellationToken));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new GraphQLServerGenerator().AsSourceGenerator()],
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

        // act
        driver = driver.RunGenerators(before, cancellationToken);
        driver = driver.RunGenerators(after, cancellationToken);

        // assert
        var reasons = driver.GetRunResult().Results.Single().TrackedOutputSteps
            .SelectMany(t => t.Value)
            .SelectMany(t => t.Outputs)
            .Select(t => t.Reason);
        Assert.Equal([IncrementalStepRunReason.Cached], reasons.Distinct());
    }

    private static Snapshot CreateSnapshot(string source)
        => TestHelper.GetGeneratedSourceSnapshot([source, StepSource, StepAttributeSource]);

    private static CSharpCompilation CreateCompilation(params string[] sources)
        => TestHelper.CreateCompilation(sources[0]).AddSyntaxTrees(
            sources.Skip(1).Append(StepAttributeSource).Select(t => CSharpSyntaxTree.ParseText(t)));

    private static Compilation RunGenerator(CSharpCompilation compilation)
    {
        _ = CSharpGeneratorDriver
            .Create(new GraphQLServerGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
        return generated;
    }

    private static Assembly LoadAssembly(Compilation compilation)
    {
        using var stream = new MemoryStream();
        var emitResult = compilation.Emit(stream);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, GetErrors(compilation)));
        stream.Position = 0;

        return new AssemblyLoadContext(compilation.AssemblyName, isCollectible: true).LoadFromStream(stream);
    }

    private static IEnumerable<string> GetErrors(Compilation compilation)
        => compilation.GetDiagnostics()
            .Where(t => t.Severity is DiagnosticSeverity.Error)
            .Select(t => t.ToString());

    private static IEnumerable<string> GetConfigureFieldMethods(Compilation compilation)
        => compilation
            .GetSymbolsWithName(t => t.StartsWith("ConfigureField_", StringComparison.Ordinal))
            .Select(t => $"{t.ContainingType.ToDisplayString()}.{t.Name}")
            .Order(StringComparer.Ordinal);
}
