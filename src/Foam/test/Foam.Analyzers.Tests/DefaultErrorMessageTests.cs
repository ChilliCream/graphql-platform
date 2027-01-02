using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Tests;

public sealed class DefaultErrorMessageTests
{
    [Theory]
    [InlineData("ProjectNotFound", "Project not found.")]
    [InlineData("AccessDenied", "Access denied.")]
    [InlineData("Missing", "Missing.")]
    [InlineData("SKUMissing", "SKU missing.")]
    [InlineData("MissingSKU", "Missing SKU.")]
    [InlineData("ProjectSKUMissing", "Project SKU missing.")]
    [InlineData("SKU", "SKU.")]
    [InlineData("ShelfAIsFull", "Shelf A is full.")]
    [InlineData("AShelfIsFull", "A shelf is full.")]
    [InlineData("Http2Failed", "Http2 failed.")]
    [InlineData("HTTP2Failed", "HTTP2 failed.")]
    [InlineData("NoTLS12Support", "No TLS12 support.")]
    [InlineData("projectNotFound", "project not found.")]
    [InlineData("ÄrgerÜberall", "Ärger überall.")]
    [InlineData("E", "E.")]
    [InlineData("INameConflict", "I name conflict.")]
    [InlineData("Not_Found", "Not found.")]
    [InlineData("not_found", "not found.")]
    [InlineData("NOT_FOUND", "NOT FOUND.")]
    [InlineData("_Project__NotFound_", "Project not found.")]
    [InlineData("_", "_")]
    public void FromTypeName_Should_WriteSentence_When_NameHasWords(string name, string expected)
        => Assert.Equal(expected, DefaultErrorMessage.FromTypeName(name, isInterface: false));

    [Theory]
    [InlineData("INameConflict", "Name conflict.")]
    [InlineData("ISKUMissing", "SKU missing.")]
    [InlineData("Item", "Item.")]
    [InlineData("Conflict", "Conflict.")]
    [InlineData("I_Conflict", "I conflict.")]
    [InlineData("I", "I.")]
    public void FromTypeName_Should_DropPrefix_When_TypeIsInterface(string name, string expected)
        => Assert.Equal(expected, DefaultErrorMessage.FromTypeName(name, isInterface: true));
}
