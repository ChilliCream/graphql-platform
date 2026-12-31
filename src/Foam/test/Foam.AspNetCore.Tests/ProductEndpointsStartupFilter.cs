using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
namespace Foam.AspNetCore.Tests;

internal sealed class ProductEndpointsStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.UseRouting();
            app.UseEndpoints(endpoints => endpoints.MapGet("/product", () => new GetProductById(2)));
            next(app);
        };
}
