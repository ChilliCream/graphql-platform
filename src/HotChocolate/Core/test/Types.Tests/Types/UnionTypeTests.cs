using HotChocolate.Language;

namespace HotChocolate.Types;

public sealed class UnionTypeTests
    : TypeTestBase
{
    [Fact]
    public void UnionType_DynamicName()
    {
        // act
        var schema = SchemaBuilder.New()
            .AddUnionType(d => d
                .Name(dep => dep.Name + "Foo")
                .DependsOn<StringType>()
                .Type<FooType>()
                .Type<BarType>())
            .ModifyOptions(o => o.StrictValidation = false)
            .Create();

        // assert
        var type = schema.Types.GetType<UnionType>("StringFoo");
        Assert.NotNull(type);
    }

    [Fact]
    public void UnionType_DynamicName_NonGeneric()
    {
        // act
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var schema = SchemaBuilder.New()
            .AddUnionType(d => d
                .Name(dep => dep.Name + "Foo")
                .DependsOn(typeof(StringType))
                .Type<FooType>()
                .Type<BarType>())
            .ModifyOptions(o => o.StrictValidation = false)
            .Create();
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // assert
        var type = schema.Types.GetType<UnionType>("StringFoo");
        Assert.NotNull(type);
    }

    [Fact]
    public void GenericUnionType_DynamicName()
    {
        // act
        var schema = SchemaBuilder.New()
            .AddUnionType(d => d
                .Name(dep => dep.Name + "Foo")
                .DependsOn<StringType>()
                .Type<FooType>()
                .Type<BarType>())
            .ModifyOptions(o => o.StrictValidation = false)
            .Create();

        // assert
        var type = schema.Types.GetType<UnionType>("StringFoo");
        Assert.NotNull(type);
    }

    [Fact]
    public void GenericUnionType_DynamicName_NonGeneric()
    {
        // act
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var schema = SchemaBuilder.New()
            .AddUnionType(d => d
                .Name(dep => dep.Name + "Foo")
                .DependsOn(typeof(StringType))
                .Type<FooType>()
                .Type<BarType>())
            .ModifyOptions(o => o.StrictValidation = false)
            .Create();
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // assert
        var type = schema.Types.GetType<UnionType>("StringFoo");
        Assert.NotNull(type);
    }

    [Fact]
    public void DeclareUnion_ByProvidingExplicitTypeSet()
    {
        // arrange
        // act
        var fooBarType = CreateType(new UnionType(d => d
            .Name("FooOrBar")
            .Type<FooType>()
            .Type<BarType>()));

        // assert
        Assert.Collection(fooBarType.Types,
            t => Assert.Equal("Foo", t.Name),
            t => Assert.Equal("Bar", t.Name));
    }

    [Fact]
    public void DeclareUnion_InferTypeSetFromMarkerInterface()
    {
        // arrange
        // act
        var fooBarType = CreateType(
            new UnionType<IFooOrBar>(),
            b => b.AddTypes(new FooType(), new BarType()));

        // assert
        Assert.Collection(fooBarType.Types,
            t => Assert.Equal("Foo", t.Name),
            t => Assert.Equal("Bar", t.Name));
    }

    [Fact]
    public void DeclareUnion_MarkerInterfaceAndTypeSet()
    {
        // arrange
        // act
        var fooBarType = CreateType(
            new UnionType<IFooOrBar>(c => c.Type<BazType>()),
            b => b.AddTypes(new FooType(), new BarType()));

        // assert
        Assert.Collection(fooBarType.Types,
            t => Assert.Equal("Baz", t.Name),
            t => Assert.Equal("Foo", t.Name),
            t => Assert.Equal("Bar", t.Name));
    }

    [Fact]
    public void UnionType_AddDirectives_NameArgs()
    {
        // arrange
        // act
        var fooBarType = CreateType(new UnionType(d => d
                .Name("BarUnion")
                .Directive("foo")
                .Type<FooType>()
                .Type<BarType>()),
            b => b.AddDirectiveType<FooDirectiveType>());

        // assert
        Assert.NotEmpty(fooBarType.Directives["foo"]);
    }

    [Fact]
    public void UnionType_AddDirectives_NameArgs2()
    {
        // arrange
        // act
        var fooBarType = CreateType(new UnionType(d => d
                .Name("BarUnion")
                .Directive("foo")
                .Type<FooType>()
                .Type<BarType>()),
            b => b.AddDirectiveType<FooDirectiveType>());

        // assert
        Assert.NotEmpty(fooBarType.Directives["foo"]);
    }

    [Fact]
    public void UnionType_AddDirectives_DirectiveNode()
    {
        // arrange
        // act
        var fooBarType = CreateType(new UnionType(d => d
                .Name("BarUnion")
                .Directive(new DirectiveNode("foo"))
                .Type<FooType>()
                .Type<BarType>()),
            b => b.AddDirectiveType<FooDirectiveType>());

        // assert
        Assert.NotEmpty(fooBarType.Directives["foo"]);
    }

    [Fact]
    public void UnionType_AddDirectives_DirectiveClassInstance()
    {
        // arrange
        // act
        var fooBarType = CreateType(new UnionType(d => d
                .Name("BarUnion")
                .Directive(new FooDirective())
                .Type<FooType>()
                .Type<BarType>()),
            b => b.AddDirectiveType<FooDirectiveType>());

        // assert
        Assert.NotEmpty(fooBarType.Directives["foo"]);
    }

    [Fact]
    public void UnionType_AddDirectives_DirectiveType()
    {
        // arrange
        // act
        var fooBarType = CreateType(new UnionType(d => d
                .Name("BarUnion")
                .Directive<FooDirective>()
                .Type<FooType>()
                .Type<BarType>()),
            b => b.AddDirectiveType<FooDirectiveType>());

        // assert
        Assert.NotEmpty(fooBarType.Directives["foo"]);
    }

    [Fact]
    public void UnionType_InUnionType_ThrowsSchemaException()
    {
        // arrange
        // act
        var ex = Record.Exception(
            () => SchemaBuilder
                .New()
                .AddQueryType(x => x.Name("Query").Field("Foo").Resolve("bar"))
                .AddType<UnionType<UnionType<Foo>>>()
                .ModifyOptions(o => o.StrictRuntimeTypeValidation = true)
                .Create());

        // assert
        Assert.IsType<SchemaException>(ex);
        ex.Message.MatchSnapshot();
    }

    public class FooType : ObjectType<Foo>;

    public class BarType : ObjectType<Bar>;

    public class BazType : ObjectType<Baz>;

    public class Foo : IFooOrBar
    {
        public required string FooField { get; set; }
    }

    public class Bar : IFooOrBar
    {
        public required string BarField { get; set; }
    }

    public class Baz : IFooOrBar
    {
        public required string BazField { get; set; }
    }

    public interface IFooOrBar;

    public class FooDirectiveType
        : DirectiveType<FooDirective>
    {
        protected override void Configure(
            IDirectiveTypeDescriptor<FooDirective> descriptor)
        {
            descriptor.Name("foo");
            descriptor.Location(DirectiveLocation.Union)
                .Location(DirectiveLocation.FieldDefinition);
        }
    }

    public class FooDirective;
}
