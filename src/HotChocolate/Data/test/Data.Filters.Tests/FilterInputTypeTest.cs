using HotChocolate.Configuration;
using HotChocolate.Data.Filters;
using HotChocolate.Data.Filters.Expressions;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Data.Tests;

public sealed class FilterInputTypeTest : FilterTestBase
{
    [Fact]
    public void FilterInputType_DynamicName()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(
                new FilterInputType<Foo>(
                    d => d
                        .Name(dep => dep.Name + "Foo")
                        .DependsOn<StringType>()
                        .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_DynamicName_NonGeneric()
    {
        // arrange
        // act
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var schema = CreateSchema(
            s => s.AddType(
                new FilterInputType<Foo>(
                    d => d.Name(dep => dep.Name + "Foo")
                        .DependsOn(typeof(StringType))
                        .Field(x => x.Bar))));
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_Struct()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s
                .AddType(new FilterInputType<FilterWithStruct>()));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddDirectives_NameArgs()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new FilterInputType<Foo>(
                        d => d.Directive("foo")
                            .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddDirectives_NameArgs2()
    {
        // arrange
        // act
        var schema = CreateSchema(s => s
            .AddDirectiveType<FooDirectiveType>()
            .AddType(new FilterInputType<Foo>(d => d.Directive("foo").Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddDirectives_DirectiveNode()
    {
        // arrange
        // act
        var schema = CreateSchema(s => s
            .AddDirectiveType<FooDirectiveType>()
            .AddType(new FilterInputType<Foo>(d => d
                .Directive(new DirectiveNode("foo"))
                .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddDirectives_DirectiveClassInstance()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new FilterInputType<Foo>(
                        d => d
                            .Directive(new FooDirective())
                            .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddDirectives_DirectiveType()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new FilterInputType<Foo>(
                        d => d
                            .Directive<FooDirective>()
                            .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddDescription()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(
                new FilterInputType<Foo>(
                    d => d.Description("Test").Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInput_AddName()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(
                new FilterInputType<Foo>(
                    d => d.Name("Test").Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_ImplicitBinding()
    {
        // arrange
        // act
        var schema = SchemaBuilder.New()
            .ModifyOptions(x => x.DefaultBindingBehavior = BindingBehavior.Explicit)
            .AddFiltering()
            .AddType(new ObjectType<Foo>(x => x.Field(x => x.Bar)))
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Type<ObjectType<Foo>>()
                        .Resolve("bar")
                        .UseFiltering<Foo>(x => x.BindFieldsImplicitly()))
            .Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_ImplicitBinding_BindFields()
    {
        // arrange
        // act
        var schema = SchemaBuilder.New()
            .ModifyOptions(x => x.DefaultBindingBehavior = BindingBehavior.Explicit)
            .AddFiltering()
            .AddType(new ObjectType<Foo>(x => x.Field(x => x.Bar)))
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Type<ObjectType<Foo>>()
                        .Resolve("bar")
                        .UseFiltering<Foo>(x => x.BindFields(BindingBehavior.Implicit)))
            .Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_ExplicitBinding()
    {
        // arrange
        // act
        var schema = SchemaBuilder.New()
            .ModifyOptions(x => x.DefaultBindingBehavior = BindingBehavior.Implicit)
            .AddFiltering()
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Type<ObjectType<Bar>>()
                        .Resolve("bar")
                        .UseFiltering<Bar>(x => x.BindFieldsExplicitly().Field(y => y.Qux)))
            .Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_ExplicitBinding_BindFields()
    {
        // arrange
        // act
        var schema = SchemaBuilder.New()
            .ModifyOptions(x => x.DefaultBindingBehavior = BindingBehavior.Implicit)
            .AddFiltering()
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Type<ObjectType<Bar>>()
                        .Resolve("bar")
                        .UseFiltering<Bar>(
                            x => x.BindFields(BindingBehavior.Explicit).Field(y => y.Qux)))
            .Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_Should_ThrowException_WhenNoConventionIsRegistered()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Resolve(new List<Foo>())
                        .UseFiltering("Foo"));

        // act
        // assert
        var exception = Assert.Throws<SchemaException>(builder.Create);
        Assert.Contains(
            "No filter convention found for scope 'Foo'. Register a convention with "
            + "'AddConvention<IFilterConvention, TYourConvention>(\"Foo\")' on the schema builder.",
            exception.Message);
    }

    [Fact]
    public void FilterInputType_Should_ThrowException_WhenNoConventionIsRegisteredDefault()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Resolve(new List<Foo>())
                        .UseFiltering());

        // act
        // assert
        var exception = Assert.Throws<SchemaException>(builder.Create);
        Assert.Contains(
            "No default filter convention found. Call 'AddFiltering()' on the schema builder.",
            exception.Message);
    }

    [Fact]
    public void FilterInputType_Should_UseCustomFilterInput_When_Nested()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddFiltering()
            .AddQueryType<UserQueryType>();

        // act
        // assert
        builder.Create().ToString().MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_Should_NotOverrideHandler_OnBeforeCreate()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddFiltering()
            .AddQueryType<CustomHandlerQueryType>()
            .Create();

        // act
        schema.Types.TryGetType<CustomHandlerFilterInputType>(
            "TestName",
            out var type);

        // assert
        Assert.NotNull(type);
        Assert.IsType<CustomHandler>(Assert.IsType<FilterField>(type.Fields["id"]).Handler);
    }

    [Fact]
    public void FilterInputType_Should_NotOverrideHandler_OnBeforeCompletion()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddFiltering()
            .AddQueryType<CustomHandlerQueryType>()
            .Create();

        // act
        schema.Types.TryGetType<CustomHandlerFilterInputType>(
            "TestName",
            out var type);

        // assert
        Assert.NotNull(type);
        Assert.IsType<CustomHandler>(
            Assert.IsType<FilterField>(type.Fields["friends"]).Handler);
        Assert.IsType<QueryableDefaultFieldHandler>(
            Assert.IsType<FilterField>(type.Fields["name"]).Handler);
    }

    [Fact]
    public void FilterInputType_Should_IgnoreFieldWithoutCallingConvention()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddFiltering(
                x => x.AddDefaultOperations()
                    .BindRuntimeType<string, StringOperationFilterInputType>()
                    .Provider(new QueryableFilterProvider(y => y.AddDefaultFieldHandlers())))
            .AddQueryType(
                new ObjectType(
                    x => x.Name("Query")
                        .Field("foo")
                        .Resolve(new List<IgnoreTest>())
                        .UseFiltering<IgnoreTestFilterInputType>()));

        // act
        var schema = builder.Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_Should_InfereType_When_ItIsAInterface()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddFiltering()
            .AddQueryType<TestingType<ITest<Foo>>>()
            .AddObjectType<ITest<Foo>>();

        // act
        var schema = builder.Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_Field_ArrayLengthExpression_Infers_IntOperationType()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddFiltering()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("cardReaders")
                    .Resolve(new List<CardReader>())
                    .UseFiltering<CardReaderFilterInputType>())
            .Create();

        // act
        Assert.True(
            schema.Types.TryGetType<CardReaderFilterInputType>(
                "CardReaderFilterInput",
                out var filterType));

        // assert
        Assert.NotNull(filterType);
        var lengthField = Assert.IsType<FilterField>(filterType.Fields["cardReaderUidLength"]);
        Assert.IsType<IntOperationFilterInputType>(lengthField.Type);
    }

    [Fact]
    public void FilterInputType_WithGlobalObjectIdentification_AppliesGlobalIdFormatter()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .ModifyOptions(x => x.StrictValidation = false)
            .AddGlobalObjectIdentification()
            .AddFiltering()
            .AddQueryType(
                d => d
                    .Field("books")
                    .UseFiltering<BookFilterInput>()
                    .Resolve(new List<Book>()));

        // act
        var schema = builder.Create();
        var idFilterField = ((BookFilterInput)schema.Types[nameof(BookFilterInput)]).Fields["id"];

        // assert
        Assert.True(
            ((IdOperationFilterInputType)idFilterField.Type).Fields.All(
                f => f.Formatter is FilterGlobalIdInputValueFormatter));
    }

    [Fact]
    public void FilterInputType_WithoutGlobalObjectIdentification_DoesNotApplyGlobalIdFormatter()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .ModifyOptions(x => x.StrictValidation = false)
            .AddFiltering()
            .AddQueryType(
                d => d
                    .Field("books")
                    .UseFiltering<BookFilterInput>()
                    .Resolve(new List<Book>()));

        // act
        var schema = builder.Create();
        var idFilterField = ((BookFilterInput)schema.Types[nameof(BookFilterInput)]).Fields["id"];

        // assert
        Assert.True(
            ((IdOperationFilterInputType)idFilterField.Type).Fields.All(
                f => f.Formatter is not FilterGlobalIdInputValueFormatter));
    }

    [Fact]
    public async Task Execute_CoerceWhereArgument_MatchesSnapshot()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddFiltering()
            .AddQueryType(
                d => d
                    .Field("bars")
                    .UseFiltering()
                    .Use(next => async context =>
                    {
                        context.OperationResult.SetExtension(
                            "where",
                            context.ArgumentValue<object>("where"));

                        await next(context);
                    })
                    .Resolve(new List<Bar>()));

        var schema = builder.Create();

        // act
        var result = await schema.MakeExecutable().ExecuteAsync(
            """{ bars(where: { baz: { contains: "test" } }) { baz } }""",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_Honors_SortFieldsByName()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s
                .AddType(new FilterInputType<FilterWithNonAlphabeticallyMembers>())
                .ModifyOptions(x => x.SortFieldsByName = true));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void FilterInputType_ShouldInferDeprecatedDirective_ForDeprecatedFields()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(new FilterInputType<TypeWithDeprecatedField>()));

        // assert
        schema.MatchSnapshot();
    }

    public class FooDirectiveType
        : DirectiveType<FooDirective>
    {
        protected override void Configure(IDirectiveTypeDescriptor<FooDirective> descriptor)
        {
            descriptor.Name("foo");
            descriptor.Location(Types.DirectiveLocation.InputObject)
                .Location(Types.DirectiveLocation.InputFieldDefinition);
        }
    }

    public class FooDirective;

    public class Foo
    {
        public string Bar { get; set; } = null!;
    }

    public class Bar
    {
        public string Baz { get; set; } = null!;

        public string Qux { get; set; } = null!;
    }

    public class Query
    {
        [GraphQLNonNullType]
        public IQueryable<Book> Books() => new List<Book>().AsQueryable();
    }

    public class Book
    {
        public int Id { get; set; }

        [GraphQLNonNullType]
        public string? Title { get; set; }

        public int Pages { get; set; }

        public int Chapters { get; set; }

        public int[] LinesPerPage { get; set; } = [];

        public ICollection<Author>? CoAuthors { get; set; }

        [GraphQLNonNullType]
        public Author? Author { get; set; }
    }

    public class Author
    {
        [GraphQLType(typeof(NonNullType<IdType>))]
        public int Id { get; set; }

        [GraphQLNonNullType]
        public string? Name { get; set; }

        public Address? Address { get; set; }
    }

    public class Address
    {
        public string? Street { get; set; }

        public string? PostalCode { get; set; }

        public string? City { get; set; }

        public Country? Country { get; set; }
    }

    public class Country
    {
        public string? Name { get; set; }
    }

    public class User
    {
        public int Id { get; set; }

        public string Name { get; set; } = null!;

        public List<User> Friends { get; set; } = null!;
    }

    public interface ITest
    {
        string? Prop { get; set; }

        string? Prop2 { get; set; }
    }

    public interface ITest<T>
    {
        T Prop { get; set; }
    }

    public class InterfaceImpl1 : ITest
    {
        public string? Prop { get; set; }

        public string? Prop2 { get; set; }
    }

    public class IgnoreTest
    {
        public int Id { get; set; }

        public string Name { get; set; } = null!;
    }

    public class CardReader
    {
        public byte[] CardReaderUid { get; set; } = [];
    }

    public class IgnoreTestFilterInputType
        : FilterInputType<IgnoreTest>
    {
        protected override void Configure(IFilterInputTypeDescriptor<IgnoreTest> descriptor)
        {
            descriptor.Ignore(x => x.Id);
        }
    }

    public class UserFilterInput : FilterInputType<User>
    {
        protected override void Configure(IFilterInputTypeDescriptor<User> descriptor)
        {
            descriptor.Ignore(x => x.Id);
        }
    }

    public class CardReaderFilterInputType : FilterInputType<CardReader>
    {
        protected override void Configure(IFilterInputTypeDescriptor<CardReader> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Name("CardReaderFilterInput");
            descriptor.Field(x => x.CardReaderUid.Length).Name("cardReaderUidLength");
        }
    }

    public class UserQueryType : ObjectType<User>
    {
        protected override void Configure(IObjectTypeDescriptor<User> descriptor)
        {
            descriptor.Name(nameof(Query));
            descriptor
                .Field("foo")
                .Resolve(new List<User>())
                .UseFiltering<UserFilterInput>();
        }
    }

    public class CustomHandlerFilterInputType : FilterInputType<User>
    {
        protected override void Configure(IFilterInputTypeDescriptor<User> descriptor)
        {
            descriptor.Name("TestName");
            descriptor.Field(x => x.Id)
                .Extend()
                .OnBeforeCreate(x => x.Handler = new CustomHandler());

            descriptor.Field(x => x.Friends)
                .Extend()
                .OnBeforeCompletion((_, x) => x.Handler = new CustomHandler());
        }
    }

    public class CustomHandlerQueryType : ObjectType<User>
    {
        protected override void Configure(IObjectTypeDescriptor<User> descriptor)
        {
            descriptor.Name(nameof(Query));
            descriptor
                .Field("foo")
                .Resolve(new List<User>())
                .UseFiltering<CustomHandlerFilterInputType>();
        }
    }

    public class TestObject<T>
    {
        public T Root { get; set; } = default!;
    }

    public class TestingType<T> : ObjectType<TestObject<T>>
    {
        protected override void Configure(IObjectTypeDescriptor<TestObject<T>> descriptor)
        {
            descriptor.Name(nameof(Query));
            descriptor.Field(x => x.Root).UseFiltering();
        }
    }

    public class CustomHandler : IFilterFieldHandler
    {
        public bool CanHandle(
            ITypeCompletionContext context,
            IFilterInputTypeConfiguration typeConfiguration,
            IFilterFieldConfiguration fieldConfiguration)
        {
            throw new NotImplementedException();
        }
    }

    public class FilterWithStruct
    {
        public ExampleValueType ValueType { get; set; }

        public ExampleValueType? ValueTypeNullable { get; set; }
    }

    public record struct ExampleValueType(string Foo, string Bar);

    public record FilterWithNonAlphabeticallyMembers(int X, int A, int Y, int Z, int B);

    public record TypeWithDeprecatedField(
        string Foo,
        [property: GraphQLDeprecated("old")] string? DeprecatedField = null);

    private sealed class BookFilterInput : FilterInputType<Book>
    {
        protected override void Configure(IFilterInputTypeDescriptor<Book> descriptor)
        {
            descriptor.Field(b => b.Id).Type<IdOperationFilterInputType>();
        }
    }
}
