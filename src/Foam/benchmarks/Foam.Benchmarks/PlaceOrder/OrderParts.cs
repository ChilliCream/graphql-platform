using static Foam.Flow;

namespace Foam.Benchmarks.Orders;

internal static partial class OrderParts
{
    [Step]
    internal readonly partial record struct ApplyTax(int Subtotal, int Discount)
    {
        private int Execute() => Calculate(Subtotal, Discount);

        internal static int Calculate(int subtotal, int discount) => OrderData.Tax(subtotal, discount);
    }

    [Step]
    internal readonly partial record struct BuildReceipt(
        string Number,
        OrderContext Order,
        Shipping Shipping,
        Payment Payment)
    {
        private Receipt Execute() => Create(Number, Order, Shipping, Payment);

        internal static Receipt Create(string number, OrderContext order, Shipping shipping, Payment payment)
            => OrderData.Receipt(number, order, shipping, payment);
    }

    [Step]
    internal sealed partial record CalculateDiscount(Customer Customer, int Subtotal)
    {
        private IStep<int> Execute()
            => from loyalty in OrderParts.LoyaltyDiscount(Customer)
               from season in OrderParts.SeasonDiscount(Subtotal)
               from discount in OrderParts.CombineDiscounts(loyalty, season)
               select discount;
    }

    [Step]
    internal readonly partial record struct CalculateShipping(Address Address, Product Gift)
    {
        private Shipping Execute() => Calculate(Address, Gift);

        internal static Shipping Calculate(Address address, Product gift) => OrderData.Shipping(address, gift);
    }

    [Step]
    internal readonly partial record struct CalculateSubtotal(OrderLine Line)
    {
        private int Execute() => Calculate(Line);

        internal static int Calculate(OrderLine line) => OrderData.Subtotal(line);
    }

    [Step]
    internal readonly partial record struct ChargeCard(Customer Customer, int Amount, OrderWaitMode Mode)
    {
        private async ValueTask<Result<Payment>> Execute()
        {
            var (payment, error) = await ChargeAsync(Customer, Amount, Mode).ConfigureAwait(false);
            return error is null ? Ok(payment!) : Error(error);
        }

        internal static async ValueTask<(Payment? Payment, CardDeclined? Error)> ChargeAsync(
            Customer customer,
            int amount,
            OrderWaitMode mode)
        {
            if (mode == OrderWaitMode.Waiting)
            {
                await Task.Yield();
            }

            return amount <= customer.Limit
                ? (OrderData.Payment(customer, amount), null)
                : (null, new CardDeclined(customer.Id, amount));
        }
    }

    [Step]
    internal readonly partial record struct CheckStock(Product Product)
    {
        private Result<Unit> Execute() => Check(Product) is { } error ? Error(error) : Ok();

        internal static OutOfStock? Check(Product product) => product.Stock > 0 ? null : new OutOfStock(product.Id);
    }

    [Step]
    internal readonly partial record struct CombineDiscounts(int Loyalty, int Season)
    {
        private int Execute() => Combine(Loyalty, Season);

        internal static int Combine(int loyalty, int season) => OrderData.Combine(loyalty, season);
    }

    [Step]
    internal readonly partial record struct CreateLine(Product Product)
    {
        private OrderLine Execute() => Create(Product);

        internal static OrderLine Create(Product product) => OrderData.Line(product);
    }

    [Step]
    internal sealed partial record CreateReceipt(OrderContext Order, Shipping Shipping, Payment Payment)
    {
        private IStep<Receipt> Execute()
            => from number in OrderParts.FormatNumber(Payment)
               from receipt in OrderParts.BuildReceipt(number, Order, Shipping, Payment)
               select receipt;
    }

    [Step]
    internal readonly partial record struct FormatNumber(Payment Payment)
    {
        private string Execute() => Format(Payment);

        internal static string Format(Payment payment) => OrderData.Number(payment);
    }

    [Step]
    internal readonly partial record struct GetAddress(Customer Customer, OrderWaitMode Mode)
    {
        private ValueTask<Address> Execute() => ReadAsync(Customer, Mode);

        internal static async ValueTask<Address> ReadAsync(Customer customer, OrderWaitMode mode)
        {
            if (mode == OrderWaitMode.Waiting)
            {
                await Task.Yield();
            }

            return OrderData.Address(customer);
        }
    }

    [Step]
    internal readonly partial record struct GetCustomer(int Id, OrderWaitMode Mode)
    {
        private ValueTask<Customer> Execute() => ReadAsync(Id, Mode);

        internal static async ValueTask<Customer> ReadAsync(int id, OrderWaitMode mode)
        {
            if (mode == OrderWaitMode.Waiting)
            {
                await Task.Yield();
            }

            return OrderData.Customer(id);
        }
    }

    [Step]
    internal readonly partial record struct GetProductById(int Id, OrderWaitMode Mode)
    {
        private ValueTask<Product> Execute() => ReadAsync(Id, Mode);

        internal static async ValueTask<Product> ReadAsync(int id, OrderWaitMode mode)
        {
            if (mode == OrderWaitMode.Waiting)
            {
                await Task.Yield();
            }

            return OrderData.Product(id);
        }
    }

    [Step]
    internal sealed partial record LoadOrderContext(int CustomerId, int ProductId, OrderWaitMode Mode)
    {
        private IStep<OrderContext> Execute()
            => from customer in OrderParts.GetCustomer(CustomerId, Mode)
               from product in OrderParts.GetProductById(ProductId, Mode)
               select new OrderContext(customer, product);
    }

    [Step]
    internal readonly partial record struct LoyaltyDiscount(Customer Customer)
    {
        private int Execute() => Calculate(Customer);

        internal static int Calculate(Customer customer) => OrderData.Loyalty(customer);
    }

    [Step]
    internal sealed partial record PrepareShipping(Customer Customer, int GiftId, OrderWaitMode Mode)
    {
        private IStep<Shipping> Execute()
            => from address in OrderParts.GetAddress(Customer, Mode)
               from gift in OrderParts.GetProductById(GiftId, Mode)
               from shipping in OrderParts.CalculateShipping(address, gift)
               select shipping;
    }

    [Step]
    internal sealed partial record PriceOrder(OrderContext Order)
    {
        private IStep<int> Execute()
            => from line in OrderParts.CreateLine(Order.Product)
               from subtotal in OrderParts.CalculateSubtotal(line)
               from discount in OrderParts.CalculateDiscount(Order.Customer, subtotal)
               from total in OrderParts.ApplyTax(subtotal, discount)
               select total;
    }

    [Step]
    internal readonly partial record struct ReplacementFormatNumber(Payment Payment)
    {
        private string Execute() => OrderData.Number(Payment);
    }

    [Step]
    internal readonly partial record struct SeasonDiscount(int Subtotal)
    {
        private int Execute() => Calculate(Subtotal);

        internal static int Calculate(int subtotal) => OrderData.Season(subtotal);
    }
}
