using System.Text.Json;
using HotChocolate.Features;
using HotChocolate.Language;
using HotChocolate.Text.Json;

namespace HotChocolate.Types;

public sealed class ScalarBindingTests
{
    [Fact]
    public void Ensure_That_Explicit_Binding_Behavior_Is_Respected_On_Scalars()
    {
        // arrange
        // act
        var schema = SchemaBuilder.New()
            .AddQueryType<QueryA>()
            .Create();

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public void Ensure_That_Implicit_Binding_Behavior_Is_Respected_On_Scalars()
    {
        // arrange
        // act
        var schema = SchemaBuilder.New()
            .AddQueryType<QueryB>()
            .Create();

        // assert
        schema.ToString().MatchSnapshot();
    }

    public class QueryA
    {
        public Bar? Bar([GraphQLType(typeof(ExplicitBindingScalar))] decimal id) => new Bar();
    }

    public class QueryB
    {
        public Bar? Bar([GraphQLType(typeof(ImplicitBindingScalar))] decimal id) => new Bar();
    }

    public class Bar
    {
        public Baz? Baz { get; set; }
    }

    public class Baz
    {
        public decimal Text { get; set; }
    }

    public class ImplicitBindingScalar : ScalarType<decimal>
    {
        public ImplicitBindingScalar()
            : base("FOO", BindingBehavior.Implicit)
        {
        }

        public override ScalarSerializationType SerializationType => ScalarSerializationType.Int;

        public override object CoerceInputLiteral(IValueNode valueSyntax)
        {
            throw new NotImplementedException();
        }

        public override object CoerceInputValue(JsonElement inputValue, IFeatureProvider context)
        {
            throw new NotImplementedException();
        }

        protected override void OnCoerceOutputValue(decimal runtimeValue, ResultElement resultValue)
        {
            throw new NotImplementedException();
        }

        protected override IValueNode OnValueToLiteral(decimal runtimeValue)
        {
            throw new NotImplementedException();
        }
    }

    public class ExplicitBindingScalar : ScalarType<decimal>
    {
        public ExplicitBindingScalar()
            : base("FOO", BindingBehavior.Explicit)
        {
        }

        public override ScalarSerializationType SerializationType => ScalarSerializationType.Int;

        public override object CoerceInputLiteral(IValueNode valueSyntax)
        {
            throw new NotImplementedException();
        }

        public override object CoerceInputValue(JsonElement inputValue, IFeatureProvider context)
        {
            throw new NotImplementedException();
        }

        protected override void OnCoerceOutputValue(decimal runtimeValue, ResultElement resultValue)
        {
            throw new NotImplementedException();
        }

        protected override IValueNode OnValueToLiteral(decimal runtimeValue)
        {
            throw new NotImplementedException();
        }
    }
}
