using HotChocolate.Language;
using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public sealed class EnumTypeDescriptorTests : DescriptorTestBase
{
    [Fact]
    public void InferNameFromType()
    {
        // act
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var descriptor = EnumTypeDescriptor.New(Context, typeof(FooEnum));
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // assert
        Assert.Equal("FooEnum", descriptor.CreateConfiguration().Name);
    }

    [Fact]
    public void NoTypeProvided()
    {
        // act
        Action a = () => EnumTypeDescriptor.New(Context, null);

        // assert
        Assert.Throws<ArgumentNullException>(a);
    }

    [Fact]
    public void InferValuesFromType()
    {
        // act
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var descriptor = EnumTypeDescriptor.New(Context, typeof(FooEnum));
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // assert
        var description = descriptor.CreateConfiguration();
        Assert.Collection(description.Values,
            t =>
            {
                Assert.Equal("BAR1", t.Name);
                Assert.Equal(FooEnum.Bar1, t.RuntimeValue);
            },
            t =>
            {
                Assert.Equal("BAR2", t.Name);
                Assert.Equal(FooEnum.Bar2, t.RuntimeValue);
            });
    }

    [Fact]
    public void SpecifyOneValueInferTheOthers()
    {
        // arrange
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var descriptor = EnumTypeDescriptor.New(Context, typeof(FooEnum));
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // act
        IEnumTypeDescriptor desc = descriptor;
        desc.Value(FooEnum.Bar1).Name("FOOBAR");

        // assert
        var description = descriptor.CreateConfiguration();
        Assert.Collection(description.Values,
            t =>
            {
                Assert.Equal("FOOBAR", t.Name);
                Assert.Equal(FooEnum.Bar1, t.RuntimeValue);
            },
            t =>
            {
                Assert.Equal("BAR2", t.Name);
                Assert.Equal(FooEnum.Bar2, t.RuntimeValue);
            });
    }

    [Fact]
    public void ExplicitValueBinding()
    {
        // arrange
#pragma warning disable CA2263 // Prefer generic overload when type is known
        var descriptor = EnumTypeDescriptor.New(Context, typeof(FooEnum));
#pragma warning restore CA2263 // Prefer generic overload when type is known

        // act
        IEnumTypeDescriptor desc = descriptor;
        desc.Value(FooEnum.Bar1).Name("FOOBAR");
        desc.BindValues(BindingBehavior.Explicit);

        // assert
        var description = descriptor.CreateConfiguration();
        var value = Assert.Single(description.Values);
        Assert.Equal("FOOBAR", value.Name);
        Assert.Equal(FooEnum.Bar1, value.RuntimeValue);
    }

    [Fact]
    public void AddDirective()
    {
        // arrange
        var descriptor = EnumTypeDescriptor.New(Context);

        // act
        IEnumTypeDescriptor desc = descriptor;
        desc.Directive("Bar");

        // assert
        var description = descriptor.CreateConfiguration();
        var directive = Assert.Single(description.Directives);
        Assert.Equal("Bar", Assert.IsType<DirectiveNode>(directive.Value).Name.Value);
    }

    [Fact]
    public void AddDirectiveWithDirectiveNode()
    {
        // arrange
        var descriptor = EnumTypeDescriptor.New(Context);

        // act
        IEnumTypeDescriptor desc = descriptor;
        desc.Directive(new DirectiveNode("Bar"));

        // assert
        var description = descriptor.CreateConfiguration();
        var directive = Assert.Single(description.Directives);
        Assert.Equal("Bar", Assert.IsType<DirectiveNode>(directive.Value).Name.Value);
    }

    [Fact]
    public void AddDirectiveWithArgument()
    {
        // arrange
        var descriptor = EnumTypeDescriptor.New(Context);

        // act
        IEnumTypeDescriptor desc = descriptor;
        desc.Directive("Bar",
            new ArgumentNode("a", new StringValueNode("b")));

        // assert
        var description = descriptor.CreateConfiguration();
        var directive = Assert.Single(description.Directives);
        Assert.Equal("Bar", Assert.IsType<DirectiveNode>(directive.Value).Name.Value);
        var argument = Assert.Single(Assert.IsType<DirectiveNode>(directive.Value).Arguments);
        Assert.Equal("a", argument.Name.Value);
        var argumentValue = Assert.IsType<StringValueNode>(argument.Value);
        Assert.Equal("b", argumentValue.Value);
    }

    private enum FooEnum
    {
        Bar1,
        Bar2
    }
}
