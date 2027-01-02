using Microsoft.EntityFrameworkCore;

namespace Foam.Mocha.Tests;

internal sealed class TransactionDbContext(DbContextOptions<TransactionDbContext> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();

    public async Task<int> SaveItemAsync(CancellationToken cancellationToken)
    {
        var item = new Item();
        Items.Add(item);
        await SaveChangesAsync(cancellationToken);
        return item.Id;
    }

    public sealed class Item
    {
        public int Id { get; set; }
    }
}
