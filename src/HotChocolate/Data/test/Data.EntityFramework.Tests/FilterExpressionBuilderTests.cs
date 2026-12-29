using System.Linq.Expressions;
using HotChocolate.Data.Filters.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HotChocolate.Data;

public sealed class FilterExpressionBuilderTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly OrderContext _context;

    public FilterExpressionBuilderTests()
    {
        _connection.Open();
        _context = new OrderContext(
            new DbContextOptionsBuilder<OrderContext>().UseSqlite(_connection).Options);
        _context.Database.EnsureCreated();
        _context.Orders.AddRange(
            new Order { Id = 1, Quantity = 3 },
            new Order { Id = 2, Quantity = null },
            new Order { Id = 3, Quantity = 10 });
        _context.SaveChanges();
    }

    [Fact]
    public void HasValue_Should_TranslateToSql_When_UsedWithEntityFramework()
    {
        // arrange
        var order = Expression.Parameter(typeof(Order), "o");
        var quantity = Expression.Property(order, nameof(Order.Quantity));
        var predicate = Expression.Lambda<Func<Order, bool>>(
            FilterExpressionBuilder.HasValue(quantity),
            order);

        // act
        var ids = _context.Orders
            .Where(predicate)
            .OrderBy(o => o.Id)
            .Select(o => o.Id)
            .ToList();

        // assert
        Assert.Equal([1, 3], ids);
    }

    [Fact]
    public void HasValueAndAlso_Should_TranslateToSql_When_UsedWithEntityFramework()
    {
        // arrange
        var order = Expression.Parameter(typeof(Order), "o");
        var quantity = Expression.Property(order, nameof(Order.Quantity));
        var greaterThanFive = Expression.GreaterThan(
            Expression.Property(quantity, nameof(Nullable<int>.Value)),
            Expression.Constant(5));
        var predicate = Expression.Lambda<Func<Order, bool>>(
            FilterExpressionBuilder.HasValueAndAlso(quantity, greaterThanFive),
            order);

        // act
        var ids = _context.Orders.Where(predicate).Select(o => o.Id).ToList();

        // assert
        Assert.Equal([3], ids);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private sealed class OrderContext(DbContextOptions<OrderContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
    }

    private sealed class Order
    {
        public int Id { get; set; }

        public int? Quantity { get; set; }
    }
}
