namespace Shop;

public sealed class ShopTests
{
    [Test]
    public async Task A_Small_Cart_Has_No_Discount() => await Assert.That(CartOf(10, 20).Total()).IsEqualTo(30);

    [Test]
    public async Task A_Large_Cart_Gets_Ten_Percent_Off() => await Assert.That(CartOf(150, 50).Total()).IsEqualTo(180);

    [Test]
    public async Task The_Discount_Begins_At_100() => await Assert.That(CartOf(100).Total()).IsEqualTo(90);

    [Test]
    public async Task A_Cart_Pays_Shipping_Once() => await Assert.That(CartOf(10, 20, 30).Shipping()).IsEqualTo(5);

    [Test]
    public async Task An_Empty_Cart_Pays_No_Shipping() => await Assert.That(CartOf().Shipping()).IsEqualTo(0);

    [Test]
    public async Task A_Receipt_Has_The_Whole_Name() => await Assert.That(Receipt.Title("Ada Lovelace")).IsEqualTo("Receipt for Ada Lovelace");

    [Test]
    public async Task A_Receipt_Without_A_Name_Is_For_A_Guest() => await Assert.That(Receipt.Title("")).IsEqualTo("Receipt for a guest");

    private static Cart CartOf(params decimal[] prices)
    {
        var cart = new Cart();
        foreach (var price in prices) { cart.Add(price); }
        return cart;
    }
}
