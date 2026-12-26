using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// An identifier that depends on a variable of the method, and where the method declares that variable.
/// </summary>
internal readonly record struct VariableReadInfo(TextSpan Identifier, string Name, int Declaration)
{
    /// <summary>
    /// A copy needs the value of the variable.
    /// </summary>
    public bool IsRequired { get; init; }

    /// <summary>
    /// The identifier means the type that has the name of the variable.
    /// </summary>
    public bool NamesType { get; init; }

    /// <summary>
    /// The name means nothing where the variable is not in scope.
    /// </summary>
    public bool NeedsDeclaration { get; init; }
}
