using System.Text.RegularExpressions;

namespace HotChocolate.Types;

public sealed partial class ObjectTypeXmlDocInferenceTests
{
    private static readonly Regex s_description = DescriptionExtractorRegex();
    private static readonly Regex s_paramDescription = ParameterDescriptionExtractorRegex();

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_And_MultipleLayersOfInheritance()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class BaseBaseClass
                {
                    /// <summary>Method doc.</summary>
                    public virtual void Bar() { }
                }

                public class BaseClass : BaseBaseClass
                {
                    /// <inheritdoc />
                    public override void Bar() { }
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <inheritdoc cref="BaseClass.Bar" />
                    public static int Bar(string baz) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Method doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_ThatContainsInheritdoc()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class BaseBaseClass
                {
                    /// <summary>Method doc.</summary>
                    public virtual void Bar() { }
                }

                public class BaseClass : BaseBaseClass
                {
                    /// <summary>
                    /// Concrete Method doc.
                    /// <inheritdoc />
                    /// </summary>
                    public override void Bar() { }
                }

                public class ConcreteClass : BaseClass
                {
                    /// <inheritdoc />
                    public override void Bar() { }
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <inheritdoc cref="ConcreteClass.Bar" />
                    public static int Bar(string baz) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Concrete Method doc.\\nMethod doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_OnRootLevel_CustomSummary()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <summary>
                    /// My Method doc.
                    /// </summary>
                    /// <inheritdoc cref="ConcreteClass.Bar" />
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "My Method doc.\\n\\n\\n**Returns:**\\nReturns doc.\\n\\n**Errors:**\\n1. FOO_ERROR: Foo Error\\n2. BAR_ERROR: Bar Error",
            "Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_OnRootLevel_CustomParam()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <inheritdoc cref="ConcreteClass.Bar" />
                    /// <param name="x">My Parameter doc.</param>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "Method doc.\\n\\n\\n**Returns:**\\nReturns doc.\\n\\n**Errors:**\\n1. FOO_ERROR: Foo Error\\n2. BAR_ERROR: Bar Error",
            "My Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_OnRootLevel_CustomReturns()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <inheritdoc cref="ConcreteClass.Bar" />
                    /// <returns>My Returns doc.</returns>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "Method doc.\\n\\n\\n**Returns:**\\nMy Returns doc.\\n\\n**Errors:**\\n1. FOO_ERROR: Foo Error\\n2. BAR_ERROR: Bar Error",
            "Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_OnRootLevel_CustomException()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <inheritdoc cref="ConcreteClass.Bar" />
                    /// <exception cref="Exception" code="FOO_ERROR">My Foo Error</exception>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "Method doc.\\n\\n\\n**Returns:**\\nReturns doc.\\n\\n**Errors:**\\n1. BAR_ERROR: Bar Error\\n2. FOO_ERROR: My Foo Error",
            "Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_Inside_Summary()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <summary>
                    /// My Method doc. Inherited: <inheritdoc cref="ConcreteClass.Bar" />
                    /// </summary>
                    /// <param name="x">My Parameter doc.</param>
                    /// <returns>My Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">My Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">My Bar Error</exception>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "My Method doc. Inherited: Method doc.\\n\\n\\n**Returns:**\\nMy Returns doc.\\n\\n**Errors:**\\n1. FOO_ERROR: My Foo Error\\n2. BAR_ERROR: My Bar Error",
            "My Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_Inside_Param()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <summary>
                    /// My Method doc.
                    /// </summary>
                    /// <param name="x">My Parameter doc. Inherited: <inheritdoc cref="ConcreteClass.Bar" /></param>
                    /// <returns>My Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">My Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">My Bar Error</exception>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "My Method doc.\\n\\n\\n**Returns:**\\nMy Returns doc.\\n\\n**Errors:**\\n1. FOO_ERROR: My Foo Error\\n2. BAR_ERROR: My Bar Error",
            "My Parameter doc. Inherited: Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_Inside_Returns()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <summary>
                    /// My Method doc.
                    /// </summary>
                    /// <param name="x">My Parameter doc.</param>
                    /// <returns>My Returns doc. Inherited: <inheritdoc cref="ConcreteClass.Bar" /></returns>
                    /// <exception cref="Exception" code="FOO_ERROR">My Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">My Bar Error</exception>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "My Method doc.\\n\\n\\n**Returns:**\\nMy Returns doc. Inherited: Returns doc.\\n\\n**Errors:**\\n1. FOO_ERROR: My Foo Error\\n2. BAR_ERROR: My Bar Error",
            "My Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_WithInheritdoc_Inside_Exception()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using System.Collections.Generic;
                using System.Threading;
                using System.Threading.Tasks;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class ConcreteClass
                {
                    /// <summary>
                    /// Method doc.
                    /// </summary>
                    /// <param name="x">Parameter doc.</param>
                    /// <returns>Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">Bar Error</exception>
                    public int Bar(int x) => 0;
                }

                [QueryType]
                internal static partial class Query
                {
                    /// <summary>
                    /// My Method doc.
                    /// </summary>
                    /// <param name="x">My Parameter doc.</param>
                    /// <returns>My Returns doc.</returns>
                    /// <exception cref="Exception" code="FOO_ERROR">My Foo Error Inherited: <inheritdoc cref="ConcreteClass.Bar" /></exception>
                    /// <exception cref="InvalidOperationException" code="BAR_ERROR">My Bar Error</exception>
                    public static int Bar(int x) => 0;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "My Method doc.\\n\\n\\n**Returns:**\\nMy Returns doc.\\n\\n**Errors:**\\n"
            + "1. FOO_ERROR: My Foo Error Inherited: Foo Error\\n2. BAR_ERROR: My Bar Error",
            "My Parameter doc.");
    }

    [Fact]
    public void XmlDocumentation_ForMethod_Is_Overridden_By_DescriptionAttribute()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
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
                    /// This is ...
                    /// </summary>
                    [GraphQLDescription("Nothing")]
                    public static string GetUser() => "User";
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Nothing");
    }

    [Fact]
    public async Task XmlDocumentation_With_InheritdocCref_AllPossibleTargets()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System;
            using HotChocolate.Types;

            namespace TestNamespace;

            /// <summary>
            /// Type description.
            /// </summary>
            public class Foo
            {
                /// <summary>
                /// Field description.
                /// </summary>
                public static int F = 0;

                /// <summary>
                /// Property description.
                /// </summary>
                public static int P => 0;

                /// <summary>
                /// Method description.
                /// </summary>
                public static int M() => 0;

                /// <summary>
                /// Event description.
                /// </summary>
                public event EventHandler E;

                /// <summary>
                /// Int-overloaded method description.
                /// </summary>
                public static Bar GetBar(int id) => new Bar();

                /// <summary>
                /// String-overloaded method description.
                /// </summary>
                public static Bar GetBar(string id) => new Bar();

                public class Bar
                {
                    /// <summary>
                    /// Nested type instance field description.
                    /// </summary>
                    public int B = 0;
                }
            }

            [QueryType]
            public static partial class Query
            {
                /// <inheritdoc cref="Foo"/>
                public static string? T() => null;
                /// <inheritdoc cref="Foo.F"/>
                public static string? F() => null;
                /// <inheritdoc cref="Foo.P"/>
                public static string? P() => null;
                /// <inheritdoc cref="Foo.M"/>
                public static string? M() => null;
                /// <inheritdoc cref="Foo.E"/>
                public static string? E() => null;
                /// <inheritdoc cref="Foo.Bar.B"/>
                public static string? Nested() => null;
                /// <inheritdoc cref="Foo.GetBar(int)"/>
                public static string? Overloaded(int id) => null;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void XmlDocumentation_ForMethod_With_Nested_InheritdocCref()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate.Types;

                namespace TestNamespace;

                /// <summary>
                /// This type is similar useless to '<inheritdoc cref="BarType"/>'.
                /// </summary>
                public class FooType
                {
                }

                /// <summary>
                /// The Bar type.
                /// </summary>
                public class BarType
                {
                }

                [QueryType]
                public static partial class Query
                {
                    /// <inheritdoc cref="FooType"/>
                    public static string? Foo() => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "This type is similar useless to 'The Bar type.'.");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_IsInferred()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate.Types;

                namespace TestNamespace;

                [QueryType]
                public static partial class Query
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    public static string? Foo(int bar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Foo.", "Bar.");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_Is_Overridden_By_DescriptionAttribute()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                [QueryType]
                public static partial class Query
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    public static string? Foo([GraphQLDescription("FooBar")]int bar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Foo.", "FooBar");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_WithInheritdoc_Is_Overridden_By_DescriptionAttribute()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class TestClass
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    public static string? Foo(int bar) => null;
                }

                [QueryType]
                public static partial class Query
                {
                    /// <inheritdoc cref="TestClass.Foo(int)" />
                    public static string? Foo([GraphQLDescription("FooBar")]int bar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Foo.", "FooBar");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_WithInheritdoc_Is_Overridden_By_ExplicitParamComment()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class TestClass
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    public static string? Foo(int bar) => null;
                }

                [QueryType]
                public static partial class Query
                {
                    /// <inheritdoc cref="TestClass.Foo(int)" />
                    /// <param name="bar">Explicit Bar.</param>
                    public static string? Foo(int bar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Foo.", "Explicit Bar.");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_WithInheritdoc_AndAdditional_ExplicitParamComment()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class TestClass
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    public static string? Foo(int bar) => null;
                }

                [QueryType]
                public static partial class Query
                {
                    /// <inheritdoc cref="TestClass.Foo(int)" />
                    /// <param name="fooBar">FooBar.</param>
                    public static string? Foo(int bar, int fooBar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "Foo.", "Bar.", "FooBar.");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_WithInheritdoc_WithinParamComment()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;

                public class TestClass
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    public static string? Foo(int bar) => null;
                }

                [QueryType]
                public static partial class Query
                {
                    /// <summary>
                    /// My Foo.
                    /// </summary>
                    /// <param name="bar">My Bar (inherited from: <inheritdoc cref="TestClass.Foo(int)" />).</param>
                    public static string? Foo(int bar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(content, "My Foo.", "My Bar (inherited from: Bar.).");
    }

    [Fact]
    public void XmlDocumentation_ForParameter_Ignores_ReturnsAndExceptions()
    {
        var snapshot =
            TestHelper.GetGeneratedSourceSnapshot(
                """
                using System;
                using HotChocolate;
                using HotChocolate.Types;

                namespace TestNamespace;


                [QueryType]
                public static partial class Query
                {
                    /// <summary>
                    /// Foo.
                    /// </summary>
                    /// <param name="bar">Bar.</param>
                    /// <returns>Bar-object</returns>
                    /// <exception cref="Exception" code="EX">Foo-exception</exception>
                    public static string? Foo(int bar) => null;
                }
                """);

        var content = snapshot.Match();
        AssertFieldDocumentation(
            content,
            "Foo.\\n\\n\\n**Returns:**\\nBar-object\\n\\n**Errors:**\\n1. EX: Foo-exception",
            "Bar.");
    }
}
