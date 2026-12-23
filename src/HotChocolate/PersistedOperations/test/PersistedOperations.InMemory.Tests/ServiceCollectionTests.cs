namespace HotChocolate.PersistedOperations.InMemory;

public sealed class ServiceCollectionTests
{
    [Fact]
    public void AddFileSystemOperationDocumentStorage_Services_Is_Null()
    {
        // arrange
        // act
        void Action()
            => HotChocolateInMemoryPersistedOperationsServiceCollectionExtensions
                .AddInMemoryOperationDocumentStorage(null!);

        // assert
        Assert.Throws<ArgumentNullException>(Action);
    }
}
