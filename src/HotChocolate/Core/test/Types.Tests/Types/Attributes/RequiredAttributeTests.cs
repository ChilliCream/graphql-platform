using System.ComponentModel.DataAnnotations;
using HotChocolate.Types.Descriptors;

namespace HotChocolate.Types;

public sealed class RequiredAttributeTests
{
    [Fact]
    public void Infer_RequiredAttribute_As_NonNull()
    {
        SchemaBuilder.New()
            .AddQueryType<Foo>()
            .Create()
            .ToString()
            .MatchSnapshot();
    }

    [Fact]
    public void Ignore_RequiredAttribute()
    {
        // arrange
        var inspector = new DefaultTypeInspector(ignoreRequiredAttribute: true);

        // act & assert
        SchemaBuilder.New()
            .AddQueryType<Foo>()
            .AddConvention<ITypeInspector>(inspector)
            .Create()
            .ToString()
            .MatchSnapshot();
    }

    public class Foo
    {
        [Required]
        public string? SomeString { get; }

        public string? AddFoo([Required] Bar? input) => throw new NotSupportedException();
    }

    public class Bar
    {
        [Required]
        public string? Foo { get; set; }
    }
}
