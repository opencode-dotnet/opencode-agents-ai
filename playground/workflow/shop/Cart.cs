namespace Shop;

public sealed class Cart
{
    private readonly List<decimal> _prices = [];

    public void Add(decimal price) => _prices.Add(price);

    public decimal Total()
    {
        var total = _prices.Sum();
        return total - Discount(total);
    }

    public decimal Shipping() => _prices.Count == 0 ? 0 : 5;

    private static decimal Discount(decimal total) => total >= 100 ? total / 10 : 0;
}
