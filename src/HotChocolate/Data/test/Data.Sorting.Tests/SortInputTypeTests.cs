using HotChocolate.Configuration;
using HotChocolate.Data.Sorting;
using HotChocolate.Data.Sorting.Expressions;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors.Configurations;

namespace HotChocolate.Data.Tests;

public sealed class SortInputTypeTests : SortTestBase
{
    [Fact]
    public void SortInputType_DynamicName()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(
                new SortInputType<Foo>(
                    d => d
                        .Name(dep => dep.Name + "Foo")
                        .DependsOn<StringType>()
                        .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInputType_DynamicName_NonGeneric()
    {
        // arrange
        // act
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var schema = CreateSchema(
            s => s.AddType(
                new SortInputType<Foo>(
                    d => d.Name(dep => dep.Name + "Foo")
                        .DependsOn(typeof(StringType))
                        .Field(x => x.Bar))));
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddDirectives_NameArgs()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new SortInputType<Foo>(
                        d => d.Directive("foo")
                            .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddDirectives_NameArgs2()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s
                .AddDirectiveType<FooDirectiveType>()
                .AddType(new SortInputType<Foo>(d => d.Directive("foo").Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddDirectives_DirectiveNode()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new SortInputType<Foo>(
                        d => d.Directive(new DirectiveNode("foo")).Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddDirectives_DirectiveClassInstance()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new SortInputType<Foo>(
                        d => d
                            .Directive(new FooDirective())
                            .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddDirectives_DirectiveType()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddDirectiveType<FooDirectiveType>()
                .AddType(
                    new SortInputType<Foo>(
                        d => d
                            .Directive<FooDirective>()
                            .Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddDescription()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(
                new SortInputType<Foo>(
                    d => d.Description("Test").Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_AddName()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(
                new SortInputType<Foo>(
                    d => d.Name("Test").Field(x => x.Bar))));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInputType_Field_ArrayLengthExpression_Infers_IntRuntimeType()
    {
        // arrange
        var schema = CreateSchema(
            s => s
                .AddType<CardReaderSortInputType>());

        // act
        Assert.True(
            schema.Types.TryGetType<CardReaderSortInputType>(
                "CardReaderSortInput",
                out var sortType));

        // assert
        Assert.NotNull(sortType);
        var lengthField = Assert.IsType<SortField>(sortType.Fields["cardReaderUidLength"]);
        Assert.Equal(typeof(int), lengthField.RuntimeType?.Source);
    }

    [Fact]
    public void SortInputType_Should_PreserveConfiguredRuntimeType_When_FieldIsNamed()
    {
        // arrange
        var schema = CreateSchema(
            s => s.AddType(
                new SortInputType<Foo>(
                    d => d
                        .Field("custom")
                        .Type<StringType>()
                        .Extend()
                        .OnBeforeCreate(
                            configuration =>
                                configuration.Handler = new MatchAnyQueryableFieldHandler()))));

        // act
        var sortType = Assert.IsType<SortInputType<Foo>>(schema.Types["FooSortInput"]);

        // assert
        var field = Assert.IsType<SortField>(sortType.Fields["custom"]);
        Assert.Equal(typeof(string), field.RuntimeType?.Source);
    }

    [Fact]
    public void SortInputType_Should_ThrowException_WhenNoConventionIsRegistered()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Resolve(new List<Foo>())
                        .UseSorting("Foo"));

        // act
        // assert
        var exception = Assert.Throws<SchemaException>(builder.Create);
        Assert.Contains(
            "No sorting convention found for scope 'Foo'. Register a convention with "
            + "'AddConvention<ISortConvention, TYourConvention>(\"Foo\")' on the schema builder.",
            exception.Message);
    }

    [Fact]
    public void SortInputType_Should_ThrowException_WhenNoConventionIsRegisteredDefault()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddQueryType(
                c =>
                    c.Name("Query")
                        .Field("foo")
                        .Resolve(new List<Foo>())
                        .UseSorting());

        // act
        // assert
        var exception = Assert.Throws<SchemaException>(builder.Create);
        Assert.Contains(
            "No default sorting convention found. Call 'AddSorting()' on the schema builder.",
            exception.Message);
    }

    [Fact]
    public void SortInputType_Should_UseCustomSortType_When_Nested()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddSorting()
            .AddQueryType<UserQueryType>();

        // act
        // assert
        builder.Create().ToString().MatchSnapshot();
    }

    [Fact]
    public void SortInputType_Should_IgnoreFieldWithoutCallingConvention()
    {
        // arrange
        var builder = SchemaBuilder.New()
            .AddSorting(
                x => x.AddDefaultOperations()
                    .BindRuntimeType<int, DefaultSortEnumType>()
                    //should fail when not ignore properly because string is no explicitly bound
                    .Provider(new QueryableSortProvider(y => y.AddDefaultFieldHandlers())))
            .AddQueryType(
                new ObjectType(
                    x => x.Name("Query")
                        .Field("foo")
                        .Resolve(new List<IgnoreTest>())
                        .UseSorting<IgnoreTestSortInputType>()));

        // act
        var schema = builder.Create();

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInputType_Should_InfereType_When_ItIsAInterface()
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
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public void SortInputType_Honors_SortFieldsByName()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s
                .AddType(new SortInputType<SortTypeWithNonAlphabeticallyMembers>())
                .ModifyOptions(x => x.SortFieldsByName = true));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInputType_ShouldInferDeprecatedDirective_ForDeprecatedFields()
    {
        // arrange
        // act
        var schema = CreateSchema(
            s => s.AddType(new SortInputType<TypeWithDeprecatedField>()));

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public void SortInput_FieldIgnoredWithTypeInterceptor()
    {
        // arrange
        // act
        var schema = CreateSchema(s => s
            .TryAddTypeInterceptor(new IgnoreSortInputFieldTypeInterceptor(entityType: typeof(User), fieldName: "id"))
            .AddType(new SortInputType<User>()));

        // assert
        Assert.False(((SortInputType)schema.Types["UserSortInput"]).Fields.ContainsField("id"));
    }

    private sealed class IgnoreSortInputFieldTypeInterceptor(Type entityType, string fieldName) : TypeInterceptor
    {
        public override void OnBeforeCompleteType(
            ITypeCompletionContext completionContext,
            TypeSystemConfiguration configuration)
        {
            if (configuration is SortInputTypeConfiguration sortInputType
                && sortInputType.EntityType == entityType)
            {
                sortInputType.Fields.Single(f => f.Name == fieldName).Ignore = true;
            }

            base.OnBeforeCompleteType(completionContext, configuration);
        }
    }

    public class IgnoreTest
    {
        public int Id { get; set; }

        public string Name { get; set; } = null!;
    }

    public class ShouldNotBeVisible : SortInputType;

    public class IgnoreTestSortInputType : SortInputType<IgnoreTest>
    {
        protected override void Configure(ISortInputTypeDescriptor<IgnoreTest> descriptor)
            => descriptor.Ignore(x => x.Name);
    }

    public class FooDirectiveType : DirectiveType<FooDirective>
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

    public class Query
    {
        [GraphQLNonNullType]
        public IQueryable<Book> Books() => new List<Book>().AsQueryable();
    }

    public class Book
    {
        public int Id { get; set; }

        [GraphQLNonNullType]
        public string Title { get; set; } = null!;

        public int Pages { get; set; }

        public int Chapters { get; set; }

        [GraphQLNonNullType]
        public Author Author { get; set; } = null!;
    }

    public class Author
    {
        [GraphQLType(typeof(NonNullType<IdType>))]
        public int Id { get; set; }

        [GraphQLNonNullType]
        public string Name { get; set; } = null!;

        public User? Account { get; set; }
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

    public class InterfaceImpl2 : ITest
    {
        public string? Prop { get; set; }

        public string? Prop2 { get; set; }
    }

    public class UserSortInputType : SortInputType<User>
    {
        protected override void Configure(ISortInputTypeDescriptor<User> descriptor)
        {
            descriptor.Ignore(x => x.Id);
        }
    }

    public class CardReader
    {
        public byte[] CardReaderUid { get; set; } = [];
    }

    public class CardReaderSortInputType : SortInputType<CardReader>
    {
        protected override void Configure(ISortInputTypeDescriptor<CardReader> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Name("CardReaderSortInput");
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
                .UseSorting<UserSortInputType>();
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

    public record SortTypeWithNonAlphabeticallyMembers(int X, int A, int Y, int Z, int B);

    public record TypeWithDeprecatedField(
        string Foo,
        [property: GraphQLDeprecated("old")] string? DeprecatedField = null);
}
