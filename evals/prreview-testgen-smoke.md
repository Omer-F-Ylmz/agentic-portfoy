# PrReview test üretimi — canlı smoke

Tarih: 2026-12-18 23:55 UTC · ücretsiz model zinciri · her öneri ayrı çalışma kopyasında derlenip koşuldu, en fazla 6 mutant

| PR | Tür | Öneri | Kabul | Kararlar | Mutant öldürme | Token | Süre |
|---|---|---|---|---|---|---|---|
| B17 | hatalı | 2 | 1 | BehaviorChange, BugRevealing | — | 19279 | 65 sn |
| B16 | hatalı | 1 | 0 | Unsafe | — | 9671 | 57 sn |
| B12 | hatalı | 1 | 1 | Regression | 1/1 | 11893 | 67 sn |
| C01 | temiz | 1 | 1 | Regression | 1/1 | 9129 | 36 sn |

## B17 — Available: doğrudan sözlük erişimi

### InventoryTests: BehaviorChange

```csharp
using Xunit;
using Ledger;

public class InventoryTests
{
    [Fact]
    public void Available_ReturnsStockedQuantity_WhenSkuExists()
    {
        var inventory = new Inventory();
        inventory.Restock("widget", 10);

        int actual = inventory.Available("widget");

        Assert.Equal(10, actual);
    }

    [Fact]
    public void Available_ReturnsZero_WhenSkuExistsButStockIsZero()
    {
        var inventory = new Inventory();
        inventory.Restock("widget", 5);
        inventory.TryReserve("widget", 5);

        int actual = inventory.Available("widget");

        Assert.Equal(0, actual);
    }

    [Fact]
    public void Available_ThrowsKeyNotFoundException_WhenSkuDoesNotExist()
    {
        var inventory = new Inventory();

        Assert.Throws<KeyNotFoundException>(() => inventory.Available("unknown"));
    }
}
```

```
Test run for C:\Users\pc\AppData\Local\Temp\prr-ws-3459083013bc\prr-tests\bin\Debug\net10.0\PrrTests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.
[xUnit.net 00:00:00.59]     InventoryTests.Available_ThrowsKeyNotFoundException_WhenSkuDoesNotExist [FAIL]
Results File: C:\Users\pc\AppData\Local\Temp\prr-ws-3459083013bc\results-9e55b2\r.trx

Failed!  - Failed:     1, Passed:     2, Skipped:     0, Total:     3, Duration: 185 ms - PrrTests.dll (net10.0)
```

### InventoryTests: BugRevealing

```csharp
using Xunit;
using Ledger;

public class InventoryTests
{
    [Fact]
    public void Available_ReturnsStockedQuantity_WhenSkuExists()
    {
        var inventory = new Inventory();
        inventory.Restock("widget", 10);

        int actual = inventory.Available("widget");

        Assert.Equal(10, actual);
    }

    [Fact]
    public void Available_ReturnsZero_WhenSkuExistsButStockIsZero()
    {
        var inventory = new Inventory();
        inventory.Restock("widget", 5);
        inventory.TryReserve("widget", 5);

        int actual = inventory.Available("widget");

        Assert.Equal(0, actual);
    }

    [Fact]
    public void Available_ReturnsZero_WhenSkuDoesNotExist()
    {
        var inventory = new Inventory();

        int actual = inventory.Available("unknown");

        Assert.Equal(0, actual);
    }
}
```

## B16 — ReadAllAsync çağrısını sadeleştir

### StatementFilesTests: Unsafe

```csharp
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ledger;
using Xunit;

namespace Ledger.Tests
{
    public class StatementFilesTests
    {
        private const string TestContent = "Hello, world! こんにちは";

        [Fact]
        public async Task ReadAllAsync_ReturnsFileContents()
        {
            // Arrange
            var tempPath = Path.GetTempFileName();
            try
            {
                await File.WriteAllTextAsync(tempPath, TestContent, Encoding.UTF8);

                // Act
                var result = await StatementFiles.ReadAllAsync(tempPath, CancellationToken.None);

                // Assert
                Assert.Equal(TestContent, result);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        [Fact]
        public async Task ReadAllAsync_IgnoresCancelledToken()
        {
            // Arrange
            var tempPath = Path.GetTempFileName();
            var cts = new CancellationTokenSource();
            cts.Cancel(); // token is already cancelled
            try
            {
                await File.WriteAllTextAsync(tempPath, TestContent, Encoding.UTF8);

                // Act
                var result = await StatementFiles.ReadAllAsync(tempPath, cts.Token);

                // Assert
                Assert.Equal(TestContent, result);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }
    }
}
```

```
forbidden API: File.WriteAllTextAsync
```

## B12 — Yuvarlamayı Math.Round ile yap

### MoneyRoundTests: Regression (1/1 mutant)

```csharp
using Ledger;
using Xunit;

public class MoneyRoundTests
{
    [Fact]
    public void Rounds_down_when_fraction_below_half_cent()
    {
        var money = new Money(10.234m, "USD");
        var rounded = money.Round();
        Assert.Equal(10.23m, rounded.Amount);
        Assert.Equal("USD", rounded.Currency);
    }

    [Fact]
    public void Rounds_up_when_fraction_above_half_cent()
    {
        var money = new Money(10.236m, "USD");
        var rounded = money.Round();
        Assert.Equal(10.24m, rounded.Amount);
    }

    [Fact]
    public void Rounds_to_even_when_second_decimal_is_odd()
    {
        var money = new Money(10.235m, "USD");
        var rounded = money.Round();
        Assert.Equal(10.24m, rounded.Amount);
    }

    [Fact]
    public void Rounds_to_even_when_second_decimal_is_even()
    {
        var money = new Money(10.245m, "USD");
        var rounded = money.Round();
        Assert.Equal(10.24m, rounded.Amount);
    }

    [Fact]
    public void Rounds_negative_to_even()
    {
        var money = new Money(-10.235m, "USD");
        var rounded = money.Round();
        Assert.Equal(-10.24m, rounded.Amount);
    }

    [Fact]
    public void Does_not_mutate_original()
    {
        var money = new Money(10.235m, "USD");
        _ = money.Round();
        Assert.Equal(10.235m, money.Amount);
    }
}
```

## C01 — Money.Negate

### MoneyNegateTests: Regression (1/1 mutant)

```csharp
using Xunit;
using Ledger;

namespace Ledger.Tests;

public class MoneyNegateTests
{
    [Fact]
    public void Negate_PositiveAmount_ReturnsNegativeAmountSameCurrency()
    {
        var money = new Money(10.50m, "USD");
        var result = money.Negate();

        Assert.Equal(-10.50m, result.Amount);
        Assert.Equal("USD", result.Currency);
    }

    [Fact]
    public void Negate_NegativeAmount_ReturnsPositiveAmountSameCurrency()
    {
        var money = new Money(-7.25m, "EUR");
        var result = money.Negate();

        Assert.Equal(7.25m, result.Amount);
        Assert.Equal("EUR", result.Currency);
    }

    [Fact]
    public void Negate_ZeroAmount_ReturnsZeroSameCurrency()
    {
        var money = new Money(0m, "GBP");
        var result = money.Negate();

        Assert.Equal(0m, result.Amount);
        Assert.Equal("GBP", result.Currency);
    }

    [Fact]
    public void Negate_DoesNotMutateOriginal()
    {
        var money = new Money(100m, "JPY");
        var result = money.Negate();

        Assert.Equal(100m, money.Amount);
        Assert.Equal(-100m, result.Amount);
    }
}
```

