namespace Shop;

public static class Receipt
{
    public static string Title(string customer) => customer.Length == 0 ? "Receipt for a guest" : $"Receipt for {customer}";
}
