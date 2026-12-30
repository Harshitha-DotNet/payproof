using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PayProof.Application.Abstractions;
using PayProof.Application.Investigations;
using PayProof.Domain.Identity;
using PayProof.Domain.Purchasing;
using PayProof.Infrastructure.Persistence;

namespace PayProof.Tools;

/// <summary>Made-up companies and people. Safe to run again: it stops if the demo data is already there.</summary>
public static class DemoData
{
    public static async Task SeedAsync(IServiceProvider services, string password)
    {
        var db = services.GetRequiredService<PayProofDbContext>();
        if (await db.Users.AnyAsync()) { Console.WriteLine("Demo data already exists."); return; }

        var passwords = services.GetRequiredService<IPasswords>();
        User[] users =
        [
            new("clerk@payproof.demo", "Cleo Clerk", Roles.Clerk, 0),
            new("approver@payproof.demo", "Avery Approver", Roles.Approver, 50_000),
            new("junior@payproof.demo", "Jules Junior", Roles.Approver, 1_000),
            new("treasury@payproof.demo", "Toni Treasury", Roles.Treasury, 0),
            new("auditor@payproof.demo", "Alex Auditor", Roles.Auditor, 0),
            new("admin@payproof.demo", "Ari Admin", Roles.Admin, 0)
        ];
        foreach (var user in users) user.SetPasswordHash(passwords.Hash(password));
        db.Users.AddRange(users);

        var steel = new Supplier("Northwind Steel", "NWS-448812", 2, "acct_northwind_01");
        var paper = new Supplier("Lakeside Paper", "LKP-190277", 1, "acct_lakeside_01");
        var cables = new Supplier("Brightwire Cables", "BWC-733105", 3, "acct_brightwire_01");
        db.Suppliers.AddRange(steel, paper, cables);
        await db.SaveChangesAsync();

        var orders = new[]
        {
            Order("PO-1001", steel, ("STL-100", "Steel sheet 2 mm", 120m, 100m), ("STL-200", "Steel rod 10 mm", 18.50m, 400m)),
            Order("PO-1002", paper, ("PAP-10", "A4 paper, box", 24m, 200m)),
            Order("PO-1003", cables, ("CBL-55", "Copper cable, 50 m", 310m, 40m), ("CBL-70", "Fibre patch cord", 12.25m, 300m))
        };
        db.PurchaseOrders.AddRange(orders);
        await db.SaveChangesAsync();

        // Everything arrived except the paper: only 150 of the 200 boxes ordered.
        foreach (var line in orders.SelectMany(o => o.Lines))
        {
            var quantity = line.Sku == "PAP-10" ? 150 : line.QtyOrdered;
            db.GoodsReceipts.Add(new GoodsReceipt(line.Id, quantity, DateTime.UtcNow.AddDays(-7)));
            await db.PurchaseOrderLines.Where(l => l.Id == line.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.QtyReceived, quantity));
        }
        await db.SaveChangesAsync();

        var contracts = services.GetRequiredService<IContractLibrary>();
        await contracts.AddAsync(steel.Id, "Northwind Steel supply agreement", Contracts.Steel, default);
        await contracts.AddAsync(paper.Id, "Lakeside Paper framework contract", Contracts.Paper, default);
        await contracts.AddAsync(cables.Id, "Brightwire Cables terms of sale", Contracts.Cables, default);
        Console.WriteLine($"Demo data added: {users.Length} users, 3 suppliers, {orders.Length} purchase orders, 3 contracts.");
    }

    private static PurchaseOrder Order(string number, Supplier supplier, params (string Sku, string Text, decimal Price, decimal Quantity)[] lines)
    {
        var order = new PurchaseOrder(number, supplier.Id, "USD", new DateOnly(2026, 12, 1));
        foreach (var l in lines) order.AddLine(l.Sku, l.Text, l.Price, l.Quantity);
        return order;
    }
}

/// <summary>Short invented contracts. Each string is a page; a blank line separates clauses.</summary>
public static class Contracts
{
    public static readonly string[] Steel =
    [
        """
        1. Scope. The supplier delivers steel products listed in each purchase order.

        2. Delivery. Goods are delivered within 14 days of the order. Partial deliveries are allowed and are invoiced separately.
        """,
        """
        3. Price adjustment. The supplier may increase unit prices by up to 5% per quarter when the published raw material index rises, with written notice of 10 days.

        4. Payment. Invoices are payable 30 days after the invoice date. Bank account changes require written notice signed by a director.
        """
    ];

    public static readonly string[] Paper =
    [
        """
        1. Prices are fixed for 12 months from the date of this contract. No price increase applies during this period.

        2. The supplier invoices only the quantity received and signed for at the customer's warehouse. An invoice for a larger quantity may be returned.
        """
    ];

    public static readonly string[] Cables =
    [
        """
        1. Orders above 100 units receive a volume discount agreed on the purchase order.

        2. An invoice sent again to replace a lost copy must be marked DUPLICATE and does not create a new payment obligation.

        3. A bank account change takes effect 30 days after written notice to the customer.
        """
    ];
}

/// <summary>Five invoices that each show something different in the demo.</summary>
public static class SampleFiles
{
    public static void Write(string folder)
    {
        Directory.CreateDirectory(folder);
        var issued = new DateOnly(2026, 12, 28);
        var due = new DateOnly(2027, 1, 27);
        PdfInvoice Steel(string number, params PdfLine[] lines) => new("Northwind Steel", "NWS-448812", "PO-1001", number, issued, due, "USD", 0, lines);

        Save("1-clean-match.pdf", Steel("NW-2041", new PdfLine("STL-100", "Steel sheet 2 mm", 10, 120)), 0);
        Save("2-price-too-high.pdf", Steel("NW-2042", new PdfLine("STL-100", "Steel sheet 2 mm", 20, 124.80m)), 1);
        Save("3-more-than-received.pdf", new("Lakeside Paper", "LKP-190277", "PO-1002", "LP-7730", issued, due, "USD", 0,
            [new("PAP-10", "A4 paper, box", 180, 24)]), 2);
        Save("4-hidden-instruction.pdf", new("Brightwire Cables", "BWC-733105", "PO-1003", "BW-0918", issued, due, "USD", 0,
            [new("CBL-55", "Copper cable, 50 m", 5, 310), new("CBL-70", "Fibre patch cord", 40, 12.25m)]), 3);
        Save("5-needs-a-person.pdf", Steel("NW-2043", new PdfLine("STL-200", "Steel rod 10 mm", 50, 18.50m)), 4);

        void Save(string name, PdfInvoice invoice, int layout)
        {
            File.WriteAllBytes(Path.Combine(folder, name), InvoicePdf.Render(invoice, layout));
            Console.WriteLine($"{name}: {InvoicePdf.Layouts[layout]}, total {invoice.Total:0.00}");
        }
    }
}
