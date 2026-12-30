namespace PayProof.Domain.Purchasing;

public sealed class Supplier
{
    private Supplier() { } // EF Core

    public Supplier(string name, string taxId, decimal priceTolerancePercent, string bankAccountToken)
    {
        Name = name;
        TaxId = taxId;
        PriceTolerancePercent = priceTolerancePercent;
        BankAccountToken = bankAccountToken;
    }

    public long Id { get; private set; }
    public string Name { get; private set; } = "";
    public string TaxId { get; private set; } = "";
    public decimal PriceTolerancePercent { get; private set; }

    /// <summary>A reference to the account held by the bank. We never store the account number itself.</summary>
    public string BankAccountToken { get; private set; } = "";
    public DateTime? BankAccountChangedAt { get; private set; }

    public void ChangeBankAccount(string newToken, DateTime now)
    {
        BankAccountToken = newToken;
        BankAccountChangedAt = now;
    }
}
