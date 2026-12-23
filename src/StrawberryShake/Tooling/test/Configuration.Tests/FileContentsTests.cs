namespace StrawberryShake.Tools.Configuration;

public sealed class FileContentsTests
{
    [Fact]
    public void Ensure_Extensions_Are_Correct()
    {
        FileContents.SchemaExtensionFileContent.MatchSnapshot();
    }
}
