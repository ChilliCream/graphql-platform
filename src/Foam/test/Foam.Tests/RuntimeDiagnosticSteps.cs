namespace Foam.Tests;

[Step]
internal readonly partial record struct ServiceDiagnosticStep
{
#line 21 "DiagnosticSteps.cs"
    private int Execute(IServiceProvider service) => 0;
#line default
}

[Step]
internal readonly partial record struct ScopeDiagnosticStep
{
#line 31 "DiagnosticSteps.cs"
    private int Execute([Scoped] int value) => value;
#line default
}

[Step]
internal sealed partial record GenericServiceDiagnosticStep<T>(T Input)
{
#line 41 "DiagnosticSteps.cs"
    private int Execute(IServiceProvider service) => 0;
#line default
}
