namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>A bug that is planted into a fresh copy of the shop. The task tells the writer one half of it. The other half is a rule that only the tests know, so the first try fails.</summary>
/// <param name="Title">What the page shows.</param>
/// <param name="Task">What the writer gets.</param>
/// <param name="File">The file of the shop that has the bug.</param>
/// <param name="Planted">The right code, and what stands there instead.</param>
internal sealed record Bug(string Title, string Task, string File, params (string Right, string Wrong)[] Planted)
{
    public static IReadOnlyList<Bug> All { get; } =
    [
        new("The discount is counted twice", "A customer has a cart of 200 and should pay 180 with our ten percent discount, but the shop asks for 160.", "Cart.cs",
            ("total - Discount(total);", "total - Discount(total) - Discount(total);"), ("total >= 100", "total > 100")),
        new("Shipping is charged for each item", "A customer buys three things and pays 15 for shipping. Shipping is 5, however many things are in the cart.", "Cart.cs",
            ("_prices.Count == 0 ? 0 : 5", "_prices.Count * 5")),
        new("A receipt cuts the name", "The receipt for Ada Lovelace says only 'Receipt for Ada'. It should have the whole name.", "Receipt.cs",
            ("""customer.Length == 0 ? "Receipt for a guest" : $"Receipt for {customer}";""", """$"Receipt for {customer.Split(' ')[0]}";""")),
    ];
}
