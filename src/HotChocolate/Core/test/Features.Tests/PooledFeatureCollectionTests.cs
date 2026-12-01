namespace HotChocolate.Features;

public class PooledFeatureCollectionTests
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
}
