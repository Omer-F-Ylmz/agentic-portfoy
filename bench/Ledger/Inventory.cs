namespace Ledger;

public sealed class Inventory
{
    private readonly Dictionary<string, int> _stock = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public void Restock(string sku, int quantity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        lock (_gate)
        {
            _stock[sku] = _stock.GetValueOrDefault(sku) + quantity;
        }
    }

    public bool TryReserve(string sku, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        lock (_gate)
        {
            if (!_stock.TryGetValue(sku, out var available) || available < quantity)
                return false;
            _stock[sku] = available - quantity;
            return true;
        }
    }

    public void Release(string sku, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        lock (_gate)
        {
            _stock[sku] = _stock.GetValueOrDefault(sku) + quantity;
        }
    }

    public int Available(string sku)
    {
        lock (_gate)
        {
            return _stock.GetValueOrDefault(sku);
        }
    }
}
