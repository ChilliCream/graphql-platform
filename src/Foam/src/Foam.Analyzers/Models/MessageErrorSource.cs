namespace Foam.Analyzers.Models;

[Flags]
internal enum MessageErrorSource : byte
{
    None = 0,
    InvalidCallee = 1,
    UnknownCall = 2,
    ObjectArm = 4
}
