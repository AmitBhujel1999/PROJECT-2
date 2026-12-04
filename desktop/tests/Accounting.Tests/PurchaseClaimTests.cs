using Accounting.Core;
using Accounting.Core.Reports;
using Accounting.Core.Trade;
using static Accounting.Tests.TestDb;

namespace Accounting.Tests;

/// <summary>A claim on a purchase bill comes off before VAT, but counts as income rather than a lower cost.</summary>
public class PurchaseClaimTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    [Fact]
    public void ClaimLowersTaxableAndIsIncome()
    {
        var a = _t.Product("Claim A", stock: 0, price: 200, cost: 100);
        var b = _t.Product("Claim B", stock: 0, price: 200, cost: 100);
        var date = new DateOnly(2026, 9, 1);
        var vendor = _t.Vendor();
        // 10 x 100 + 30 x 100 = 4,000; claim 400 -> taxable 3,600; VAT 13% = 468; total 4,068.
        var bill = _t.Write(tx => TradeService.Create(tx, _t.Admin, TradeKind.Purchase, new DocumentInput
        {
            PartyId = vendor.Id, Date = date, ClaimAmount = 400,
            Items = [Item(a, 10, 100), Item(b, 30, 100)],
        })).Document;
        Assert.Equal((400m, 3600m, 468m, 4068m), (bill.ClaimAmount, bill.TaxableAmount, bill.TaxAmount, bill.TotalAmount));
        Assert.Equal([100m, 300m], bill.Lines.Select(l => l.ClaimShare));

        // Stock keeps the cost before the claim (the claim is income, not counted twice).
        var costs = _t.Read(tx => Statements.AverageCosts(tx, date));
        Assert.Equal(100m, costs[a.Id]);

        var pl = _t.Read(tx => Statements.ProfitAndLoss(tx, null, date));
        Assert.Equal(4000m, pl.Purchases);
        var claim = Assert.Single(pl.IndirectIncome, r => r.Name == Statements.ClaimIncomeName);
        Assert.Equal(400m, claim.Amount);
        Assert.Equal(400m, pl.NetProfit);   // nothing sold: closing stock 4,000 = purchases, so profit is the claim

        // VAT counts the bill's own taxable value.
        var month = _t.Read(tx => VatReport.Months(tx, 2083))[1];
        Assert.Equal((3600m, 468m), (month.PurchaseTaxable, month.PurchaseVat));

        // Claim larger than the bill is refused.
        Assert.ThrowsAny<Exception>(() => _t.Write(tx => TradeService.Create(tx, _t.Admin, TradeKind.Purchase, new DocumentInput
        {
            PartyId = vendor.Id, Date = date, ClaimAmount = 5000, Items = [Item(a, 1, 100)],
        })));
    }
}
