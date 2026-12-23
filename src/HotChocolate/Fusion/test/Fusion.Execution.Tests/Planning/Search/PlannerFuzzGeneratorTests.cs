using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class PlannerFuzzGeneratorTests
{
    [Fact]
    public void Generate_Should_ProduceSameCorpus_When_CultureChanges()
    {
        // arrange
        var originalCulture = CultureInfo.CurrentCulture;
        byte[] first;
        byte[] second;

        // act
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            first = HashCorpus();
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            second = HashCorpus();
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        // assert
        Assert.Equal(Convert.ToHexString(first), Convert.ToHexString(second));
    }

    private static byte[] HashCorpus()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var seed = 0; seed < PlannerSearchTests.SeedCount; seed++)
        {
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            foreach (var schema in schemas)
            {
                hash.AppendData(Encoding.UTF8.GetBytes(schema));
            }

            hash.AppendData(Encoding.UTF8.GetBytes(operation));
        }

        return hash.GetHashAndReset();
    }
}
