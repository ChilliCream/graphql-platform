namespace HotChocolate.Features;

public sealed class PooledFeatureCollectionTests
{
    [Fact]
    public void GetEnumerator_Should_MaskDefaults_When_FeatureIsOverridden()
    {
        // arrange
        var defaults = new FeatureCollection();
        defaults[typeof(byte)] = "default-a";
        defaults[typeof(short)] = "default-b";
        var features = new PooledFeatureCollection(new object());
        features.Initialize(defaults);

        // act
        features[typeof(byte)] = "a";
        features[typeof(int)] = "c";

        // assert
        features.Format().MatchInlineSnapshot(
            """
            Revision: 4
            Byte: a
            Int32: c
            Int16: default-b
            """);
    }

    [Fact]
    public void Indexer_Should_ReturnDefault_When_FeatureIsNotOverridden()
    {
        // arrange
        var defaults = new FeatureCollection();
        defaults[typeof(byte)] = "default-a";
        var features = new PooledFeatureCollection(new object());
        features.Initialize(defaults);

        // act
        var value = features[typeof(byte)];

        // assert
        Assert.Equal("default-a", value);
    }

    [Fact]
    public void Indexer_Should_RemoveFeature_When_ValueIsNull()
    {
        // arrange
        var features = new PooledFeatureCollection(new object());
        features.Initialize();
        features[typeof(byte)] = "a";

        // act
        features[typeof(byte)] = null;

        // assert
        Assert.Null(features[typeof(byte)]);
        Assert.True(features.IsEmpty);
    }

    [Fact]
    public void TryGet_Should_ReturnDefault_When_OwnFeatureIsMissing()
    {
        // arrange
        var defaults = new FeatureCollection();
        defaults.Set("default");
        var features = new PooledFeatureCollection(new object());
        features.Initialize(defaults);

        // act
        var found = features.TryGet<string>(out var feature);

        // assert
        Assert.True(found);
        Assert.Equal("default", feature);
    }

    [Fact]
    public void TryGet_Should_ReturnFalse_When_OwnFeatureHasOtherTypeAndDefaultMatches()
    {
        // arrange
        var defaults = new FeatureCollection();
        defaults.Set("default");
        var features = new PooledFeatureCollection(new object());
        features.Initialize(defaults);
        features[typeof(string)] = 42;

        // act
        var found = features.TryGet<string>(out var feature);

        // assert
        Assert.False(found);
        Assert.Null(feature);
    }

    [Fact]
    public void Get_Should_ThrowInvalidOperationException_When_StructFeatureIsMissing()
    {
        // arrange
        var features = new PooledFeatureCollection(new object());
        features.Initialize();

        // act
        void Fail() => features.Get<int>();

        // assert
        Assert.Throws<InvalidOperationException>(Fail);
    }

    [Fact]
    public void Revision_Should_IncludeDefaults_When_DefaultsChange()
    {
        // arrange
        var defaults = new FeatureCollection();
        var features = new PooledFeatureCollection(new object());
        features.Initialize(defaults);
        var revision = features.Revision;

        // act
        defaults.Set("default");

        // assert
        Assert.True(features.Revision > revision);
    }

    [Fact]
    public void IsEmpty_Should_ReturnFalse_When_OnlyDefaultsHaveFeatures()
    {
        // arrange
        var defaults = new FeatureCollection();
        defaults.Set("default");
        var features = new PooledFeatureCollection(new object());
        features.Initialize(defaults);

        // act
        var isEmpty = features.IsEmpty;

        // assert
        Assert.False(isEmpty);
    }

    [Fact]
    public void Set_Should_InitializePooledFeature_When_FeatureIsAdded()
    {
        // arrange
        var state = new object();
        var features = new PooledFeatureCollection(state);
        features.Initialize();
        var feature = new TestPooledFeature();

        // act
        features.Set(feature);

        // assert
        Assert.Equal(1, feature.InitializeCount);
        Assert.Same(state, feature.State);
    }

    [Fact]
    public void Reset_Should_ResetPooledFeature_And_Initialize_RestoresIt_When_CollectionIsReused()
    {
        // arrange
        var state = new object();
        var features = new PooledFeatureCollection(state);
        features.Initialize();
        var feature = new TestPooledFeature();
        features.Set(feature);

        // act
        features.Reset();
        features.Initialize();

        // assert
        Assert.Same(feature, features.Get<TestPooledFeature>());
        Assert.Equal(1, feature.ResetCount);
        Assert.Equal(2, feature.InitializeCount);
    }

    [Fact]
    public void Reset_Should_DropFeature_When_FeatureIsNotPooled()
    {
        // arrange
        var features = new PooledFeatureCollection(new object());
        features.Initialize();
        features[typeof(byte)] = "a";

        // act
        features.Reset();
        features.Initialize();

        // assert
        Assert.Null(features[typeof(byte)]);
        Assert.True(features.IsEmpty);
    }

    private sealed class TestPooledFeature : IPooledFeature
    {
        public object? State { get; private set; }

        public int InitializeCount { get; private set; }

        public int ResetCount { get; private set; }

        public void Initialize(object state)
        {
            State = state;
            InitializeCount++;
        }

        public void Reset()
        {
            State = null;
            ResetCount++;
        }
    }
}
