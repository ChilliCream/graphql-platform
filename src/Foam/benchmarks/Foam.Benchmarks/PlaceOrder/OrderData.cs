using System.Globalization;

namespace Foam.Benchmarks.Orders;

internal static class OrderData
{
    internal static Customer Customer(int id) => new(id, "Ada", 4, id < 0 ? 0 : 100_000);

    internal static Product Product(int id) => new(id, id == 5 ? "Gift" : "Product", 1000 + id, id < 0 ? 0 : 10);

    internal static Address Address(Customer customer) => new((customer.Id & 1) + 1);

    internal static Shipping Shipping(Address address, Product gift)
        => new(gift, (address.Zone * 5) + (gift.Price / 100));

    internal static OrderLine Line(Product product) => new(1, product.Price);

    internal static int Subtotal(OrderLine line) => line.Quantity * line.Price;

    internal static int Loyalty(Customer customer) => customer.Years * 10;

    internal static int Season(int subtotal) => subtotal / 20;

    internal static int Combine(int loyalty, int season) => Math.Min(loyalty + season, 500);

    internal static int Tax(int subtotal, int discount) => (subtotal - discount) * 108 / 100;

    internal static Payment Payment(Customer customer, int amount) => new(customer.Id + amount, amount);

    internal static string Number(Payment payment) => payment.Id.ToString(CultureInfo.InvariantCulture);

    internal static Receipt Receipt(string number, OrderContext order, Shipping shipping, Payment payment)
        => new(number, order.Customer.Name, order.Product.Name, shipping.Gift.Name, payment.Amount, payment.Id);
}
