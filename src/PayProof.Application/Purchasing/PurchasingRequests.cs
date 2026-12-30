using FluentValidation;

namespace PayProof.Application.Purchasing;

public sealed record SupplierItem(long Id, string Name, string TaxId, decimal PriceTolerancePercent);
public sealed record ListSuppliers : IRequest<IReadOnlyList<SupplierItem>>;

public sealed record OrderLineItem(string Sku, string Description, decimal UnitPrice, decimal QtyOrdered, decimal QtyReceived, decimal QtyInvoiced);
public sealed record OrderDetail(string Number, long SupplierId, string Currency, DateOnly OrderedOn, IReadOnlyList<OrderLineItem> Lines);
public sealed record GetPurchaseOrder(string Number) : IRequest<Result<OrderDetail>>;

public sealed record ReceiveGoods(string PurchaseOrderNumber, string Sku, decimal Quantity) : ICommand<Result<string>>;
public sealed record ChangeSupplierBankAccount(long SupplierId, string NewAccountToken) : ICommand<Result<string>>;

public sealed class ReceiveGoodsValidator : AbstractValidator<ReceiveGoods>
{
    public ReceiveGoodsValidator() => RuleFor(x => x.Quantity).GreaterThan(0).LessThan(1_000_000);
}

public sealed class ChangeSupplierBankAccountValidator : AbstractValidator<ChangeSupplierBankAccount>
{
    public ChangeSupplierBankAccountValidator() => RuleFor(x => x.NewAccountToken).NotEmpty().MaximumLength(64);
}

public sealed class PurchasingHandlers(IPayProofDb db, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<ListSuppliers, IReadOnlyList<SupplierItem>>,
      IRequestHandler<GetPurchaseOrder, Result<OrderDetail>>,
      IRequestHandler<ReceiveGoods, Result<string>>,
      IRequestHandler<ChangeSupplierBankAccount, Result<string>>
{
    public async Task<IReadOnlyList<SupplierItem>> Handle(ListSuppliers q, CancellationToken ct) =>
        await db.Suppliers.OrderBy(s => s.Name).Select(s => new SupplierItem(s.Id, s.Name, s.TaxId, s.PriceTolerancePercent)).ToListAsync(ct);

    public async Task<Result<OrderDetail>> Handle(GetPurchaseOrder q, CancellationToken ct)
    {
        var order = await db.PurchaseOrders.AsNoTracking().Include(p => p.Lines).SingleOrDefaultAsync(p => p.Number == q.Number, ct);
        return order is null
            ? Error.NotFound("The purchase order")
            : new OrderDetail(order.Number, order.SupplierId, order.Currency, order.OrderedOn,
                [.. order.Lines.Select(l => new OrderLineItem(l.Sku, l.Description, l.UnitPrice, l.QtyOrdered, l.QtyReceived, l.QtyInvoiced))]);
    }

    public async Task<Result<string>> Handle(ReceiveGoods r, CancellationToken ct)
    {
        var lineId = await (from p in db.PurchaseOrders
                            join l in db.PurchaseOrderLines on p.Id equals l.PurchaseOrderId
                            where p.Number == r.PurchaseOrderNumber && l.Sku == r.Sku
                            select (long?)l.Id).SingleOrDefaultAsync(ct);
        if (lineId is null) return Error.NotFound("The purchase order line");

        var now = clock.GetUtcNow().UtcDateTime;
        db.GoodsReceipts.Add(new GoodsReceipt(lineId.Value, r.Quantity, now));
        await db.PurchaseOrderLines.Where(l => l.Id == lineId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.QtyReceived, l => l.QtyReceived + r.Quantity), ct);
        db.AuditLog.Add(new AuditEntry(user.Name, "GOODS_RECEIVED", "PurchaseOrder", r.PurchaseOrderNumber, $"{r.Quantity:0.##} x {r.Sku}", now));
        return "Received";
    }

    public async Task<Result<string>> Handle(ChangeSupplierBankAccount r, CancellationToken ct)
    {
        var supplier = await db.Suppliers.SingleOrDefaultAsync(s => s.Id == r.SupplierId, ct);
        if (supplier is null) return Error.NotFound("The supplier");
        var now = clock.GetUtcNow().UtcDateTime;
        supplier.ChangeBankAccount(r.NewAccountToken, now);
        db.AuditLog.Add(new AuditEntry(user.Name, "BANK_ACCOUNT_CHANGED", "Supplier", supplier.Id.ToString(), supplier.Name, now));
        return "Changed";
    }
}
