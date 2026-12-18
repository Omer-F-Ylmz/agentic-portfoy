namespace Ledger;

public sealed class Account
{
    public Account(string id, string owner, string currency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        Id = id;
        Owner = owner.Trim();
        Balance = Money.Zero(currency);
    }

    public string Id { get; }
    public string Owner { get; }
    public Money Balance { get; private set; }

    public void Deposit(decimal amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        Balance = Balance.Add(new Money(amount, Balance.Currency));
    }

    public void Withdraw(decimal amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        if (Balance.Amount < amount)
            throw new InvalidOperationException("Insufficient funds");
        Balance = Balance.Subtract(new Money(amount, Balance.Currency));
    }

    public static void Transfer(Account from, Account to, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (!from.Balance.SameCurrency(to.Balance))
            throw new InvalidOperationException("Currency mismatch");
        from.Withdraw(amount);
        to.Deposit(amount);
    }
}
