namespace Foam.Tests.PlanExplanation;

internal sealed class YearServices : IServiceProvider
{
    public int Resolutions { get; private set; }

    public object? GetService(Type serviceType)
    {
        if (serviceType != typeof(TimeProvider))
        {
            return null;
        }

        Resolutions++;
        return TimeProvider.System;
    }
}
