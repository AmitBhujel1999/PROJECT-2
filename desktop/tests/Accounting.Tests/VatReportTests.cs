using Accounting.Core;
using Accounting.Core.Reports;
using Accounting.Core.Trade;
using static Accounting.Tests.TestDb;

namespace Accounting.Tests;

public class VatReportTests : IDisposable
{
    private readonly TestDb _t = new();

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    public VatReportTests()
    {
        var p = _t.Product("VAT Item", stock: 1000, price: 100, cost: 50);
        _t.MakePurchase(_t.Vendor(), [Item(p, 10, 50, DiscountType.Percentage, 10)], D(2026, 8, 1)); // Shrawan 2083: 450 + 58.50
        _t.MakePurchase(_t.Vendor(), [Item(p, 10, 50)], D(2026, 9, 1));                             // Bhadra 2083: 500 + 65
        _t.MakeSale(_t.Customer(), [Item(p, 2, null, DiscountType.Fixed, 20)], D(2026, 8, 5));       // Shrawan: 180 + 23.40
        _t.MakeSale(_t.Customer(), [Item(p, 3)], D(2026, 9, 5));                                     // Bhadra: 300 + 39
    }

    public void Dispose() => _t.Dispose();

    [Fact]
    public void FiscalYearRunsShrawanToAsar()
    {
        Assert.Equal(2083, VatReport.FiscalYearOf(D(2026, 8, 1)));
        Assert.Equal(2082, VatReport.FiscalYearOf(D(2026, 7, 1)));   // Asar 2083 belongs to FY 2082/83
        Assert.Equal("2082/83", VatReport.FiscalYearLabel(2082));
        var (start, end) = VatReport.YearRange(2082);
        Assert.Equal((2082, 4, 1), Accounting.Core.Common.NepaliDate.FromAd(start));
        Assert.Equal(3, Accounting.Core.Common.NepaliDate.FromAd(end).Month);
        Assert.Equal(2083, Accounting.Core.Common.NepaliDate.FromAd(end).Year);
        Assert.Equal(start.AddDays(-1), VatReport.YearRange(2081).End);
    }

    [Fact]
    public void MonthsAreInFiscalOrderWithNetVat()
    {
        var months = _t.Read(tx => VatReport.Months(tx, 2083));
        Assert.Equal(["Shrawan", "Bhadra", "Ashwin", "Kartik", "Mangsir", "Poush", "Magh", "Falgun", "Chaitra", "Baishakh", "Jestha", "Asar"],
            months.Select(m => m.Label));
        Assert.Equal(2084, months[^1].BsYear);
        Assert.Equal((180.00m, 23.40m, 450.00m, 58.50m, -35.10m), (months[0].SalesTaxable, months[0].SalesVat, months[0].PurchaseTaxable, months[0].PurchaseVat, months[0].NetVat));
        Assert.Equal((39.00m, 65.00m, -26.00m), (months[1].SalesVat, months[1].PurchaseVat, months[1].NetVat));
        var total = VatReport.Total("Year", months);
        Assert.Equal((62.40m, 123.50m, -61.10m), (total.SalesVat, total.CreditVat, total.NetVat));
    }

    [Fact]
    public void RegistersListActiveDocuments()
    {
        var (start, end) = VatReport.YearRange(2083);
        var sales = _t.Read(tx => VatReport.SalesRegister(tx, start, end));
        Assert.Equal(2, sales.Count);
        Assert.Equal((203.40m, 180.00m, 23.40m), (sales[0].Total, sales[0].Taxable, sales[0].Vat));
        Assert.Equal(2, _t.Read(tx => VatReport.PurchaseRegister(tx, start, end)).Count);

        _t.Write(tx => TradeService.Cancel(tx, _t.Admin, TradeKind.Sale, sales[0].Id, "Mistake"));
        Assert.Single(_t.Read(tx => VatReport.SalesRegister(tx, start, end)));
        Assert.Equal(0m, _t.Read(tx => VatReport.Months(tx, 2083))[0].SalesVat);
    }
}

public class StockValueTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    [Fact]
    public void StockRegisterValuesAtCostFromBillsNotItemPrice()
    {
        // Item made with no purchase price and no opening stock, then bought: 10 for 1,000 (net of 10% discount).
        var p = _t.Product("No Price Item", stock: 0, cost: 0, price: 0);
        _t.MakePurchase(_t.Vendor(), [TestDb.Item(p, 10, 111.11m, DiscountType.Percentage, 10)], new DateOnly(2026, 8, 1));
        var row = Assert.Single(_t.Read(tx => Accounting.Core.Inventory.StockQueries.Register(tx,
            new Accounting.Core.Inventory.StockQueries.RegisterFilter { ProductId = p.Id })).Results);
        Assert.Equal(10m, row.CurrentStock);
        Assert.Equal(100.00m, row.AverageCost);
        Assert.Equal(1000.00m, row.CostValue);
        Assert.Equal(0m, row.PurchasePrice);
        Assert.Equal(1000.00m, _t.Read(tx => Accounting.Core.Inventory.StockQueries.Summary(tx,
            new Accounting.Core.Inventory.StockQueries.RegisterFilter { ProductId = p.Id })).TotalCostValue);
    }
}
