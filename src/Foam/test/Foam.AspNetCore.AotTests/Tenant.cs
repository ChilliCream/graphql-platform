namespace Foam.AspNetCore.AotTests;

internal sealed record Tenant(string Name)
{
    public static ValueTask<Tenant?> BindAsync(HttpContext context)
        => new(context.Request.Query["tenant"] is { Count: > 0 } values ? new Tenant(values.ToString()) : null);
}
