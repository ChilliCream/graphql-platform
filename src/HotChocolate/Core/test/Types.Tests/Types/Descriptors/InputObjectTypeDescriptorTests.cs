using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public sealed class InputObjectTypeDescriptorTests
    : DescriptorTestBase
{
    [Fact]
    public void Field_Ignore_PropertyIsExcluded()
    {
        // arrange
        var descriptor =
            InputObjectTypeDescriptor.New<SimpleInput>(Context);

        // act
        descriptor.Field(t => t.Id).Ignore();

        // assert
        var description =
            descriptor.CreateConfiguration();

        var field = Assert.Single(description.Fields);
        Assert.Equal("name", field.Name);
    }

    [Fact]
    public void Field_Unignore_PropertyIsExcluded()
    {
        // arrange
        var descriptor =
            InputObjectTypeDescriptor.New<SimpleInput>(Context);

        // act
        descriptor.Field(t => t.Id).Ignore();
        descriptor.Field(t => t.Id).Ignore(false);

        // assert
        var description =
            descriptor.CreateConfiguration();

        Assert.Collection(description.Fields,
            t => Assert.Equal("id", t.Name),
            t => Assert.Equal("name", t.Name));
    }

    public class SimpleInput
    {
        public int Id { get; set; }
        public required string Name { get; set; }
    }
}
