namespace Foam.AspNetCore.AotTests;

internal interface IBindTenant<T> where T : class, IBindTenant<T>, new()
{
    string Name { get; set; }

    static ValueTask<T?> BindAsync(HttpContext context)
        => new(new T { Name = "interface-" + context.Request.Query["tenant"] });
}
