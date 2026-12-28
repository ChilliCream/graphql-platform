using System.Reflection;
using System.Runtime.InteropServices;
using Mocha.Features;

namespace Mocha.Tests.Features;

public sealed class FailureCheckFeatureTests
{
    [Theory]
    [InlineData(typeof(Base), typeof(Base), true)]
    [InlineData(typeof(Base), typeof(Derived), true)]
    [InlineData(typeof(Derived), typeof(Base), true)]
    [InlineData(typeof(object), typeof(Derived), true)]
    [InlineData(typeof(Derived), typeof(object), true)]
    [InlineData(typeof(IFoo), typeof(Base), true)]
    [InlineData(typeof(Base), typeof(IFoo), true)]
    [InlineData(typeof(IFoo), typeof(Derived), true)]
    [InlineData(typeof(IFoo), typeof(Value), true)]
    [InlineData(typeof(Derived), typeof(IFoo), true)]
    [InlineData(typeof(Value), typeof(IFoo), true)]
    [InlineData(typeof(IEnumerable<Base>), typeof(DerivedCollection), true)]
    [InlineData(typeof(int), typeof(int), true)]
    [InlineData(typeof(int), typeof(int?), true)]
    [InlineData(typeof(int?), typeof(int), true)]
    [InlineData(typeof(int?), typeof(int?), true)]
    [InlineData(typeof(IComparable), typeof(int?), true)]
    [InlineData(typeof(int), typeof(object), true)]
    [InlineData(typeof(int), typeof(ValueType), true)]
    [InlineData(typeof(int), typeof(IComparable), true)]
    [InlineData(typeof(int), typeof(Base), false)]
    [InlineData(typeof(OtherSealed), typeof(Base[]), false)]
    [InlineData(typeof(OtherSealed), typeof(Func<Base>), false)]
    [InlineData(typeof(IFoo[]), typeof(Base[]), true)]
    [InlineData(typeof(Func<IFoo>), typeof(Func<Base>), true)]
    [InlineData(typeof(IFoo), typeof(DynamicResponse), true)]
    [InlineData(typeof(DynamicResponse), typeof(IFoo), true)]
    [InlineData(typeof(Other), typeof(Base), false)]
    [InlineData(typeof(Other), typeof(Derived), false)]
    [InlineData(typeof(IFoo), typeof(OtherSealed), false)]
    [InlineData(typeof(IFoo), typeof(int), false)]
    [InlineData(typeof(OtherSealed), typeof(IFoo), false)]
    [InlineData(typeof(int), typeof(IFoo), false)]
    [InlineData(typeof(int), typeof(long), false)]
    [InlineData(typeof(int), typeof(Sample), false)]
    [InlineData(typeof(Sample), typeof(int), false)]
    public void CanApply_Should_MatchExpectedEligibility_When_GivenDeclaredTypes(
        Type checkType,
        Type responseType,
        bool expected)
    {
        // arrange
        var method = typeof(FailureCheckFeatureTests)
            .GetMethod(nameof(CreateCheck), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(checkType);
        var checks = (FailureCheckFeature)method.Invoke(null, null)!;

        // act
        var applies = checks.CanApply(responseType);

        // assert
        Assert.Equal(expected, applies);
    }

    [Fact]
    public void CanApply_Should_ReturnTrue_When_AnyCheckCouldMatch()
    {
        // arrange
        var checks = new FailureCheckFeature();
        checks.Add<int>(static _ => true);
        checks.Add<IFoo>(static _ => true);

        // act
        var applies = checks.CanApply(typeof(Derived));

        // assert
        Assert.True(applies);
    }

    [Fact]
    public void CanApply_Should_ReturnFalse_When_ThereAreNoChecks()
    {
        // arrange
        var checks = new FailureCheckFeature();

        // act
        var applies = checks.CanApply(typeof(object));

        // assert
        Assert.False(applies);
    }

    [Fact]
    public void IsFailure_Should_MatchTheRuntimeArray_When_TheDeclaredArrayDoesNotImplementTheCheck()
    {
        // arrange
        var checks = CreateCheck<IFoo[]>();
        Base[] response = new Derived[1];

        // act
        var result = checks.IsFailure(response);

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsFailure_Should_MatchTheRuntimeDelegate_When_TheDeclaredDelegateDoesNotImplementTheCheck()
    {
        // arrange
        var checks = CreateCheck<Func<IFoo>>();
        Func<Derived> factory = static () => new Derived();
        Func<Base> response = factory;

        // act
        var result = checks.IsFailure(response);

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsFailure_Should_MatchTheRuntimeInterface_When_TheResponseSuppliesItDynamically()
    {
        // arrange
        var checks = new FailureCheckFeature();
        checks.Add<IFoo>(static response => response.Failed);
        var response = new DynamicResponse();

        // act
        var result = checks.IsFailure(response);

        // assert
        Assert.True(result);
    }

    private class Base;

    private sealed class Derived : Base, IFoo
    {
        public bool Failed => true;
    }

    private class Other;

    private sealed class OtherSealed;

    private sealed class DerivedCollection : List<Derived>;

    private readonly struct Value : IFoo
    {
        public bool Failed => true;
    }

    private enum Sample
    {
        None
    }

    private interface IFoo
    {
        bool Failed { get; }
    }

    [DynamicInterfaceCastableImplementation]
    private interface IDynamicFoo : IFoo
    {
        bool IFoo.Failed => true;
    }

    private sealed class DynamicResponse : IDynamicInterfaceCastable
    {
        public bool IsInterfaceImplemented(RuntimeTypeHandle interfaceType, bool throwIfNotImplemented)
            => interfaceType.Equals(typeof(IFoo).TypeHandle);

        public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle interfaceType)
            => typeof(IDynamicFoo).TypeHandle;
    }

    private static FailureCheckFeature CreateCheck<T>() where T : notnull
    {
        var checks = new FailureCheckFeature();
        checks.Add<T>(static _ => true);
        return checks;
    }
}
