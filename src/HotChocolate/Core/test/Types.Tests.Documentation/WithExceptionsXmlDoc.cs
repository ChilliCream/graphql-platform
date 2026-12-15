namespace HotChocolate.Types.Descriptors;

public class WithExceptionsXmlDoc
{
#pragma warning disable RCS1226
    /// <summary>
    /// Query and manages users.
    ///
    /// You need one of the following role: Owner,
    /// Editor, use XYZ to manage permissions.
    /// </summary>
    /// <returns>Bar</returns>
    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
    /// <exception cref="Exception" code="BAR_ERROR">Bar Error</exception>
#pragma warning restore RCS1226
    public void Foo() { }

#pragma warning disable RCS1226
    /// <summary>
    /// Query and manages users.
    ///
    /// You need one of the following role: Owner,
    /// Editor, use XYZ to manage permissions.
    /// </summary>
    /// <returns>Bar</returns>
    /// <exception cref="Exception">Foo Error</exception>
    /// <exception cref="Exception" code="FOO_ERROR">Foo Error</exception>
    /// <exception cref="Exception" code="BAR_ERROR">Bar Error</exception>
#pragma warning restore RCS1226
    public void Bar() { }

#pragma warning disable RCS1226
    /// <summary>
    /// Query and manages users.
    ///
    /// You need one of the following role: Owner,
    /// Editor, use XYZ to manage permissions.
    /// </summary>
    /// <returns>Bar</returns>
    /// <exception cref="Exception">Foo Error</exception>
#pragma warning restore RCS1226
    public void Baz() { }
}
