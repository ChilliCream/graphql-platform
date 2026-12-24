namespace Foam.Analyzers.Models;

/// <summary>
/// The syntax kinds lowering tests on an operand.
/// </summary>
[Flags]
internal enum OperandFlags
{
    None = 0,
    Block = 1,

    // The operand itself is a tuple. The other expression kinds look through parentheses.
    Tuple = 2,
    AnonymousFunction = 4,
    SuppressedNull = 8,
    Literal = 16,
    NullOrDefaultLiteral = 32,
    Identifier = 64
}
