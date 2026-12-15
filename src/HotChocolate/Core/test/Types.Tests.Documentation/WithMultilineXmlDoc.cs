namespace HotChocolate.Types.Descriptors;

public class WithMultilineXmlDoc(string foo)
{
#pragma warning disable RCS1226
    /// <summary>
    /// Query and manages users.
    ///
    /// Please note:
    /// * Users ...
    /// * Users ...
    ///     * Users ...
    ///     * Users ...
    ///
    /// You need one of the following role: Owner,
    /// Editor, use XYZ to manage permissions.
    /// </summary>
#pragma warning restore RCS1226
    public string Foo { get; set; } = foo;
}
