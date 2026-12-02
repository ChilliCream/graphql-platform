var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres")
    .WithArgs("-c", "max_connections=500")
    .WithArgs("-c", "shared_buffers=512MB")
    .WithArgs("-c", "effective_cache_size=1GB")
    .WithArgs("-c", "maintenance_work_mem=128MB")
    .WithArgs("-c", "checkpoint_completion_target=0.9")
    .WithArgs("-c", "wal_buffers=16MB")
    .WithArgs("-c", "default_statistics_target=100")
    .WithArgs("-c", "random_page_cost=1.1")
    .WithArgs("-c", "work_mem=32MB");

var database = postgres.AddDatabase("catalog-db");

#pragma warning disable CS0618 // The AppHost SDK still generates project metadata for AddProject.
builder
    .AddProject<Projects.eShop_Catalog_API>("catalog-api")
#pragma warning restore CS0618
    .WithReference(database)
    .WaitFor(database);

builder.Build().Run();
