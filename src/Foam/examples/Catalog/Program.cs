using Catalog;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddFoam();
builder.Services.AddSingleton<CatalogStore>();

var app = builder.Build();
CatalogEndpoints.MapRoutes(app);
await app.RunAsync();
