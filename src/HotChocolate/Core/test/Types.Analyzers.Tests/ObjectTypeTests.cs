using CookieCrumble.Xunit3.Attributes;

namespace HotChocolate.Types;

public class ObjectTypeTests
{
    [Fact]
    public async Task GenerateSource_BatchDataLoader_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Shareable_On_Class()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [Shareable]
            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Shareable_On_Class_Scoped()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [Shareable(scoped: true)]
            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Shareable_On_Field()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [Shareable]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BindField_BoundProperty_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public class Query
            {
                public string Greeting { get; set; }
            }

            [ObjectType<Query>]
            internal static partial class QueryType
            {
                [BindField("greeting")]
                public static string GetGreeting([Parent] Query query)
                    => query.Greeting + " world";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BindField_MultipleAttributes_RaisesError()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public class Query
            {
                public string Greeting { get; set; }
                public string Salutation { get; set; }
            }

            [ObjectType<Query>]
            internal static partial class QueryType
            {
                [BindField("greeting")]
                [BindField("salutation")]
                public static string GetGreeting([Parent] Query query)
                    => query.Greeting + query.Salutation;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Argument_With_DefaultValue()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [QueryType]
            internal static partial class Query
            {
                public static string GetFoo(string bar = "baz")
                    => bar;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NullableValueTypeArgument_With_DefaultValue()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [QueryType]
            internal static partial class Query
            {
                public static string GetBooleanExplicitValue(bool? bar = false)
                    => bar?.ToString();
                public static string GetBooleanExplicitNull(bool? bar = null)
                    => bar?.ToString();
                public static string GetBooleanExplicitDefault(bool? bar = default)
                    => bar?.ToString();

                // Same for decimal, single etc, just a different suffix
                public static string GetLongExplicitValue(long? bar = 42)
                    => bar?.ToString();
                public static string GetLongExplicitValueWithSuffix(long? bar = 42L)
                    => bar?.ToString();
                public static string GetLongExplicitNull(long? bar = null)
                    => bar?.ToString();
                public static string GetLongExplicitDefault(long? bar = default)
                    => bar?.ToString();

                public static string GetCharExplicitValue(char? bar = 'c')
                    => bar?.ToString();
                public static string GetCharExplicitNull(char? bar = null)
                    => bar?.ToString();
                public static string GetCharExplicitDefault(char? bar = default)
                    => bar?.ToString();

                public static string GetEnumExplicitValue(ConsoleColor? bar = ConsoleColor.Blue)
                    => bar?.ToString();
                public static string GetEnumExplicitNull(ConsoleColor? bar = null)
                    => bar?.ToString();
                public static string GetEnumExplicitDefault(ConsoleColor? bar = default)
                    => bar?.ToString();
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_MultilineDescription()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            internal static partial class Query
            {
                /// <summary>
                /// This is a multiline description.
                /// It spans multiple lines.
                /// And should be properly normalized.
                /// </summary>
                public static string GetUser()
                    => "User";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_SpecialCharacters()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            internal static partial class Query
            {
                /// <summary>
                /// Use "quotes" and `backticks` here.
                /// Path: C:\Windows\System32
                /// </summary>
                public static string GetPath()
                    => "Path";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_ParameterDescription()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            internal static partial class Query
            {
                /// <summary>
                /// Gets a user by ID.
                /// Returns null if not found.
                /// </summary>
                /// <param name="userId">The user's unique identifier with "quotes"</param>
                /// <param name="includeDeleted">Include deleted users (default: false)</param>
                public static string GetUserById(int userId, bool includeDeleted = false)
                    => $"User {userId}";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_ComplexScenario()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            internal static partial class Query
            {
                /// <summary>
                /// Executes a complex query with:
                /// - Multiple lines
                /// - Special chars: "quotes", 'apostrophes', `backticks`
                /// - Paths: C:\Program Files\App
                /// - Tab	separated	values
                /// </summary>
                /// <param name="query">SQL query like: SELECT * FROM "Users" WHERE name = 'John'</param>
                /// <param name="timeout">Timeout in ms (default: 30000)</param>
                public static string ExecuteQuery(string query, int timeout = 30000)
                    => query;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_InheritdocFromBaseClass()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ObjectType<Query>]
            public static partial class QueryType
            {
            }

            public abstract class BaseQuery
            {
                /// <summary>
                /// Gets the user by their unique identifier.
                /// </summary>
                public virtual string GetUser() => "User";
            }

            public class Query : BaseQuery
            {
                /// <inheritdoc />
                public override string GetUser() => "Query User";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_InheritdocFromInterface()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ObjectType<Query>]
            public static partial class QueryType
            {
            }

            public interface IQuery
            {
                /// <summary>
                /// Retrieves the current user from the context.
                /// </summary>
                string GetCurrentUser();
            }

            public class Query : IQuery
            {
                /// <inheritdoc />
                public string GetCurrentUser() => "Current User";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task XmlDocumentation_With_InheritdocCref()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ObjectType<Query>]
            public static partial class QueryType
            {
            }

            public interface IUserResolver
            {
                /// <summary>
                /// Resolves user information by ID.
                /// </summary>
                string ResolveUser();
            }

            public class Query
            {
                /// <inheritdoc cref="IUserResolver.ResolveUser"/>
                public string GetUserInfo() => "User Info";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CustomAttribute_On_Parameter_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class FooAttribute : Attribute;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [Foo] int version,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CustomAttribute_With_Enum_And_Composite_Enum_Arguments_On_Parameter_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public enum Visibility
            {
                Public = 0,
                Internal = 1,
                Private = 2
            }

            [Flags]
            public enum Access
            {
                None = 0,
                Read = 1,
                Write = 2,
                Execute = 4
            }

            public sealed class FooAttribute : Attribute
            {
                public FooAttribute(Visibility visibility)
                {
                    Visibility = visibility;
                }

                public Visibility Visibility { get; }

                public Visibility NamedVisibility { get; set; }

                public Access AccessFlags { get; set; }
            }

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [Foo(
                        Visibility.Internal,
                        NamedVisibility = Visibility.Private,
                        AccessFlags = Access.Read | Access.Write)] int version,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GraphQLType_On_Parameter_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType<StringType>] int version,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GraphQLType_String_On_Parameter_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType("[String]")] int version,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GraphQLType_NonGeneric_On_Parameter_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType(typeof(StringType))] int version,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GraphQLType_On_Resolver_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [GraphQLType<StringType>]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType<StringType>] int version,
                    CancellationToken cancellationToken)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Field_Arguments_With_DefaultValue_Int_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [GraphQLType<StringType>]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType<StringType>] int version = 1,
                    CancellationToken cancellationToken = default)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Field_Arguments_With_DefaultValue_String_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [GraphQLType<StringType>]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType<StringType>] string version = "Test",
                    CancellationToken cancellationToken = default)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Field_Arguments_With_DefaultValue_Enum_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            public enum Foo
            {
                Bar
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [GraphQLType<StringType>]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    [GraphQLType<StringType>] Foo version = Foo.Bar,
                    CancellationToken cancellationToken = default)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [UseCulture("sv-SE")]
    public async Task Generate_Should_WriteInvariantNumberDefaultValues_When_CultureUsesDecimalCommaAndMinusSign()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Book
            {
                public int Id { get; set; }
            }

            [ObjectType<Book>]
            public static partial class BookNode
            {
                public static string GetReviews(
                    [Parent] Book book,
                    double minRating = 0.5,
                    decimal maxPrice = 12.5m,
                    int offset = -1,
                    long limit = -2)
                    => "";
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_EscapeDefaultValues_When_StringAndCharContainQuotesAndBackslashes()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Book
            {
                public int Id { get; set; }
            }

            [ObjectType<Book>]
            public static partial class BookNode
            {
                public static string GetReviews(
                    [Parent] Book book,
                    string search = "say \"hi\" C:\\books",
                    char separator = '\'')
                    => "";
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_WriteDefaultValuesWithTypeSuffix_When_ArgumentsHaveNumericTypes()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Book
            {
                public int Id { get; set; }
            }

            [ObjectType<Book>]
            public static partial class BookNode
            {
                public static string GetValues(
                    [Parent] Book book,
                    double ratio = 1,
                    float weight = 0.5f,
                    decimal price = 10,
                    long total = 5,
                    ulong size = 5,
                    uint count = 5,
                    int offset = 5,
                    short rank = 5,
                    byte level = 5,
                    long? limit = 5,
                    float? scale = 1.5f)
                    => "";
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Field_Nullable_Enum_Arguments_Nullability_Is_Honored_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            public enum Foo
            {
                Bar
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [GraphQLType<StringType>]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    Foo? version = Foo.Bar,
                    CancellationToken cancellationToken = default)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Field_Nullable_RefType_Arguments_Nullability_Is_Honored_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Author
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class Book
            {
                public int Id { get; set; }
                public string Title { get; set; }
                public int AuthorId { get; set; }
            }

            public enum Foo
            {
                Bar
            }

            [ObjectType<Book>]
            internal static partial class BookNode
            {
                [GraphQLType<StringType>]
                [BindMember(nameof(Book.AuthorId))]
                public static Task<Author?> GetAuthorAsync(
                    [Parent] Book book,
                    string? version = "hello",
                    CancellationToken cancellationToken = default)
                    => default;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BatchResolver_Simple_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class User
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            [ObjectType<User>]
            public static partial class UserExtensions
            {
                [BatchResolver]
                public static List<string> GetGreeting([Parent] List<User> users)
                    => default!;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BatchResolver_Async_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using System.Security.Claims;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Execution;
            using HotChocolate.Language;
            using HotChocolate.Types;
            using HotChocolate.Types.Pagination;

            namespace TestNamespace;

            public sealed class User
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            [ObjectType<User>]
            public static partial class UserExtensions
            {
                [BatchResolver]
                public static ValueTask<List<string>> GetGreeting(
                    [Parent] List<User> users,
                    CancellationToken cancellationToken,
                    ClaimsPrincipal claimsPrincipal,
                    DocumentNode documentNode,
                    FieldNode fieldNode,
                    IOutputFieldDefinition outputField,
                    ConnectionFlags connectionFlags,
                    ISelection selection)
                    => default!;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BatchResolver_With_Service_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class User
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class GreetingService
            {
            }

            [ObjectType<User>]
            public static partial class UserExtensions
            {
                [BatchResolver]
                public static List<string> GetGreeting(
                    [Parent] List<User> users,
                    [Service] GreetingService greetingService)
                    => default!;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BatchResolver_With_KeyedService_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class User
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            public sealed class GreetingService
            {
            }

            [ObjectType<User>]
            public static partial class UserExtensions
            {
                [BatchResolver]
                public static List<string> GetGreeting(
                    [Parent] List<User> users,
                    [Service("greeting")] GreetingService greetingService)
                    => default!;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task BatchResolver_With_Argument_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class User
            {
                public int Id { get; set; }
                public string Name { get; set; }
            }

            [ObjectType<User>]
            public static partial class UserExtensions
            {
                [BatchResolver]
                public static List<string> GetGreeting(
                    [Parent] List<User> users,
                    List<string> prefix)
                    => default!;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenerateSource_BindField_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class LineItem
            {
                public int Id { get; set; }
                public int ProductId { get; set; }
                public int Quantity { get; set; }
            }

            public sealed class Product
            {
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
            }

            [ObjectType<LineItem>]
            public static partial class LineItemType
            {
                [BindField("product")]
                public static Product GetProduct([Parent] LineItem lineItem)
                    => new Product { Id = lineItem.ProductId, Name = "Test Product" };
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenerateSource_BindField_And_BindMember_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class User
            {
                public int Id { get; set; }
                public string Email { get; set; } = string.Empty;
                public int ProfileId { get; set; }
            }

            public sealed class Profile
            {
                public int Id { get; set; }
                public string DisplayName { get; set; } = string.Empty;
            }

            [ObjectType<User>]
            public static partial class UserType
            {
                [BindField("profile")]
                public static Profile GetProfile([Parent] User user)
                    => new Profile { Id = user.ProfileId, DisplayName = "Profile" };

                [BindMember(nameof(User.Email))]
                public static string GetEmailFormatted([Parent] User user)
                    => $"Email: {user.Email}";
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CustomAttribute_On_NodeResolver_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Reflection;
            using HotChocolate.Types;
            using HotChocolate.Types.Descriptors;
            using HotChocolate.Types.Relay;

            namespace TestNamespace;

            public sealed class FooAttribute(string name) : ObjectFieldDescriptorAttribute
            {
                public string Name { get; } = name;

                protected override void OnConfigure(
                    IDescriptorContext context,
                    IObjectFieldDescriptor descriptor,
                    MemberInfo? member)
                    => descriptor.Directive(Name);
            }

            public sealed record Product(int Id, string Name);

            [ObjectType<Product>]
            public static partial class ProductNode
            {
                [NodeResolver]
                [Foo("bar")]
                public static Product GetProduct(int id) => new(id, "abc");
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_ReportTypeClassNested_When_TypeClassIsNestedInAnotherType()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public interface IEntity
            {
                int Id { get; }
            }

            public sealed class Book : IEntity
            {
                public int Id { get; set; }
            }

            public sealed class Author : IEntity
            {
                public int Id { get; set; }
            }

            public static class Books
            {
                [ObjectType<Book>]
                public static partial class BookNode
                {
                    public static string GetTitle([Parent] Book book) => "";
                }
            }

            public static class Authors
            {
                [ObjectType<Author>]
                public static partial class AuthorNode
                {
                    public static string GetName([Parent] Author author) => "";
                }
            }

            public static class Entities
            {
                [InterfaceType<IEntity>]
                public static partial class EntityNode
                {
                    public static string GetKey([Parent] IEntity entity) => "";
                }
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_AddNameHashToFileNames_When_TypeNamesDifferOnlyInCase()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public sealed class Book
            {
                public int Id { get; set; }
            }

            public sealed class Author
            {
                public int Id { get; set; }
            }

            [ObjectType<Book>]
            public static partial class BookNode
            {
                public static string GetTitle([Parent] Book book) => "";
            }

            [ObjectType<Book>]
            public static partial class Booknode
            {
                public static string GetSubtitle([Parent] Book book) => "";
            }

            [ObjectType<Author>]
            public static partial class AuthorNode
            {
                public static string GetName([Parent] Author author) => "";
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
