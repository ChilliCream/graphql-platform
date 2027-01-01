namespace Foam.Analyzers.Models;

[Flags]
internal enum RecordFlags
{
    None = 0,
    HasReplaceMember = 1,
    HidesRunAsync = 2,
    MayHaveGeneratedBasePlan = 4,
    CanReplace = 8,
    AsyncResultExecute = 16,
    HasAssumeMember = 32,
    HasResultConversion = 64,
    CanAssume = 128
}
