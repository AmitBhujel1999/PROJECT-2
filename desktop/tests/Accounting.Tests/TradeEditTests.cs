using Accounting.Core;
using Accounting.Core.Common;
using Accounting.Core.Inventory;
using Accounting.Core.Payments;
using Accounting.Core.Products;
using Accounting.Core.Reports;
using Accounting.Core.Security;
using Accounting.Core.Trade;
using static Accounting.Tests.TestDb;

namespace Accounting.Tests;

/// <summary>Editing saved sales invoices and purchase bills (TradeService.Update).</summary>
public class TradeEditTests : IDisposable
{
    private readonly TestDb _t = new();

    public void Dispose() => _t.Dispose();

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private decimal Stock(Product p) => _t.Read(tx => InventoryService.CalculateStock(tx, p.Id));

    private SaveResult Edit(TradeKind kind, long id, DocumentInput input, Actor? actor = null) =>
        _t.Write(tx => TradeService.Update(tx, actor ?? _t.Admin, kind, id, input));

    private StockRegisterRow Register(Product p) =>
        _t.Read(tx => StockQueries.Register(tx, new StockQueries.RegisterFilter { ProductId = p.Id })).Results.Single();

    [Fact]
    public void EditPurchaseKeepsNumberAndCorrectsStockAndCost()
    {
        var p = _t.Product(stock: 0, cost: 100);
        var bill = _t.MakePurchase(_t.Vendor(), [Item(p, 10, 100)], D(2026, 9, 1));
        Assert.Equal(10m, Stock(p));

        var edited = Edit(TradeKind.Purchase, bill.Id, new DocumentInput
        {
            PartyId = _t.Vendor().Id, Date = D(2026, 9, 2), VendorBillNumber = "VB-1", Notes = "fixed",
            Items = [Item(p, 6, 200)],
        }).Document;

        Assert.Equal(bill.Number, edited.Number);
        Assert.Equal(bill.Id, edited.Id);
        Assert.Equal(1, edited.Revision);
        Assert.Equal(D(2026, 9, 2), edited.Date);
        Assert.Equal(1200.00m, edited.TaxableAmount);
        Assert.Equal(1356.00m, edited.TotalAmount);
        Assert.Equal((6m, 200.00m), (edited.Lines.Single().Quantity, edited.Lines.Single().UnitPrice));
        Assert.Equal(6m, Stock(p));
        var reg = Register(p);
        Assert.Equal(6m, reg.TotalPurchased);
        // Weighted average cost only sees the corrected bill.
        Assert.Equal(200.00m, _t.Read(tx => Statements.AverageCosts(tx, Today))[p.Id]);
        Assert.Equal(1200.00m, _t.Read(tx => Statements.StockValue(tx, Today)));
        // VAT purchase book shows the new amounts once.
        var vat = _t.Read(tx => VatReport.PurchaseRegister(tx, D(2026, 9, 1), D(2026, 9, 30)));
        Assert.Equal(1200.00m, vat.Sum(r => r.Taxable + r.Exempt));
        Assert.Equal(156.00m, vat.Sum(r => r.Vat));
    }

    [Fact]
    public void EditSaleReusesItsOwnStock()
    {
        var p = _t.Product(stock: 5, price: 100);
        var sale = _t.MakeSale(_t.Customer(), [Item(p, 5)], D(2026, 9, 1)).Document;
        Assert.Equal(0m, Stock(p));

        var edited = Edit(TradeKind.Sale, sale.Id, new DocumentInput
        {
            PartyId = _t.Customer().Id, Date = D(2026, 9, 1), Items = [Item(p, 4, 150)],
        }).Document;
        Assert.Equal(sale.Number, edited.Number);
        Assert.Equal(600.00m, edited.TaxableAmount);
        Assert.Equal(1m, Stock(p));
        Assert.Equal(4m, Register(p).TotalSold);

        Assert.Throws<InsufficientStockError>(() => Edit(TradeKind.Sale, sale.Id, new DocumentInput
        {
            PartyId = _t.Customer().Id, Date = D(2026, 9, 1), Items = [Item(p, 6)],
        }));
        Assert.Equal(1m, Stock(p)); // failed edit changed nothing
        Assert.Equal(1, _t.Read(tx => TradeService.Get(tx, TradeKind.Sale, sale.Id)).Revision);
    }

    [Fact]
    public void EditPurchaseCannotRemoveStockAlreadySold()
    {
        var p = _t.Product(stock: 0, cost: 100, price: 200);
        var bill = _t.MakePurchase(_t.Vendor(), [Item(p, 10, 100)], D(2026, 9, 1));
        _t.MakeSale(_t.Customer(), [Item(p, 8)], D(2026, 9, 5));

        Assert.Throws<InsufficientStockError>(() => Edit(TradeKind.Purchase, bill.Id, new DocumentInput
        {
            PartyId = _t.Vendor().Id, Date = D(2026, 9, 1), Items = [Item(p, 5, 100)],
        }));
        Assert.Equal(2m, Stock(p));

        // Lowering only the price (or keeping enough quantity) is fine.
        Edit(TradeKind.Purchase, bill.Id, new DocumentInput { PartyId = _t.Vendor().Id, Date = D(2026, 9, 1), Items = [Item(p, 9, 90)] });
        Assert.Equal(1m, Stock(p));
    }

    [Fact]
    public void PaymentsStayUpToTheNewTotalAndTheRestBecomesAdvance()
    {
        var p = _t.Product(stock: 0);
        var bill = _t.MakePurchase(_t.Vendor(), [Item(p, 10, 100)], D(2026, 9, 1), new PaymentInput { PayInFull = true, PaymentMethod = "CASH" });
        Assert.Equal(1130.00m, bill.AmountPaid);

        // Bigger total: still all paid amount stays, now partly paid.
        var up = Edit(TradeKind.Purchase, bill.Id, new DocumentInput { PartyId = _t.Vendor().Id, Date = D(2026, 9, 1), Items = [Item(p, 20, 100)] });
        Assert.Empty(up.Warnings);
        Assert.Equal((1130.00m, PaymentStatus.Partial), (up.Document.AmountPaid, up.Document.PaymentStatus));

        // Smaller total: 565 stays on the bill, 565 becomes an advance on the payment.
        var down = Edit(TradeKind.Purchase, bill.Id, new DocumentInput { PartyId = _t.Vendor().Id, Date = D(2026, 9, 1), Items = [Item(p, 5, 100)] });
        Assert.Equal((565.00m, PaymentStatus.Paid), (down.Document.AmountPaid, down.Document.PaymentStatus));
        Assert.Contains("565.00", down.Warnings.Single());
        var payment = _t.Read(tx => PartyAccounts.ListPayments(tx, AccountConfig.Payable, new PaymentFilter())).Results.Single();
        Assert.Equal((1130.00m, 565.00m), (payment.Amount, payment.AllocatedAmount));
    }

    [Fact]
    public void ChangingVendorReleasesPaymentsAndChecksDuplicateBills()
    {
        var p = _t.Product(stock: 0);
        var vendor = _t.Vendor();
        var other = _t.Write(tx => Accounting.Core.Parties.PartyService.Create(tx, _t.Admin, Accounting.Core.Parties.PartyType.Vendor,
            new Accounting.Core.Parties.PartyInput { Name = "XYZ Traders" }));
        _t.Write(tx => TradeService.Create(tx, _t.Admin, TradeKind.Purchase, new DocumentInput
        {
            PartyId = other.Id, Date = D(2026, 9, 1), VendorBillNumber = "A-9", Items = [Item(p, 1, 100)],
        }));
        var bill = _t.Write(tx => TradeService.Create(tx, _t.Admin, TradeKind.Purchase, new DocumentInput
        {
            PartyId = vendor.Id, Date = D(2026, 9, 1), VendorBillNumber = "A-9", Items = [Item(p, 1, 100)],
            Payment = new PaymentInput { PayInFull = true, PaymentMethod = "CASH" },
        })).Document;

        // Its own number does not count as a duplicate.
        Edit(TradeKind.Purchase, bill.Id, new DocumentInput { PartyId = _t.Vendor().Id, Date = D(2026, 9, 1), VendorBillNumber = "A-9", Items = [Item(p, 2, 100)] });
        // Moving it to the vendor who already has A-9 is refused.
        var dup = Assert.Throws<ValidationError>(() => Edit(TradeKind.Purchase, bill.Id,
            new DocumentInput { PartyId = other.Id, Date = D(2026, 9, 1), VendorBillNumber = "A-9", Items = [Item(p, 2, 100)] }));
        Assert.Equal("vendor_bill_number", dup.Field);

        var moved = Edit(TradeKind.Purchase, bill.Id, new DocumentInput { PartyId = other.Id, Date = D(2026, 9, 1), VendorBillNumber = "A-10", Items = [Item(p, 2, 100)] });
        Assert.Equal((other.Id, 0m, PaymentStatus.Unpaid), (moved.Document.PartyId, moved.Document.AmountPaid, moved.Document.PaymentStatus));
        Assert.Single(moved.Warnings);
    }

    [Fact]
    public void CancelledCannotBeEditedAndStaffCannotEdit()
    {
        var p = _t.Product();
        var sale = _t.MakeSale(_t.Customer(), [Item(p, 1)], D(2026, 9, 1)).Document;
        var input = new DocumentInput { PartyId = _t.Customer().Id, Date = D(2026, 9, 1), Items = [Item(p, 2)] };
        Assert.Throws<PermissionDeniedError>(() => Edit(TradeKind.Sale, sale.Id, input, _t.MakeUser(Role.Staff)));
        _t.Write(tx => TradeService.Cancel(tx, _t.Admin, TradeKind.Sale, sale.Id, "wrong"));
        Assert.Equal("CANCELLED", Assert.Throws<BusinessError>(() => Edit(TradeKind.Sale, sale.Id, input)).Code);
    }

    [Fact]
    public void CancelAfterEditReversesOnlyTheCurrentLines()
    {
        var p = _t.Product(stock: 0);
        var bill = _t.MakePurchase(_t.Vendor(), [Item(p, 10, 100)], D(2026, 9, 1));
        Edit(TradeKind.Purchase, bill.Id, new DocumentInput { PartyId = _t.Vendor().Id, Date = D(2026, 9, 1), Items = [Item(p, 7, 100)] });
        _t.Write(tx => TradeService.Cancel(tx, _t.Admin, TradeKind.Purchase, bill.Id, "Not ours"));
        Assert.Equal(0m, Stock(p));
    }
}
