using Accounting.Core.Common;
using Accounting.Core.Data;

namespace Accounting.Core.Reports;

/// <summary>
/// A line of the IRD sales register (बिक्री खाता, VAT Rules 2053 rule 23(1)(ज)): one sales invoice.
/// Export columns stay empty: the program has no export sales.
/// </summary>
public sealed record IrdSalesRow(
    long Id, DateOnly Date, string InvoiceNo, string Buyer, string BuyerPan, string Items, decimal? Quantity, string Unit,
    decimal Total, decimal LocalExempt, decimal Taxable, decimal Vat);

/// <summary>
/// A line of the IRD purchase register (खरिद खाता, rule 23(1)(छ)): one purchase bill or an expense that carries VAT.
/// Import and capital columns stay empty: the program does not mark imports or capital goods.
/// </summary>
public sealed record IrdPurchaseRow(
    long Id, string Kind, DateOnly Date, string BillNo, string Supplier, string SupplierPan, string Items, decimal? Quantity, string Unit,
    decimal Total, decimal Exempt, decimal Taxable, decimal Vat);

/// <summary>Figures for the VAT return form (मूल्य अभिवृद्धि कर विवरण) of a tax period.</summary>
public sealed record IrdReturnFigures(
    decimal TaxableSales, decimal SalesVat, decimal ExemptSales, decimal ExportSales,
    decimal TaxablePurchases, decimal PurchaseVat, decimal TaxableImports, decimal ImportVat, decimal ExemptPurchases,
    decimal CreditBroughtForward)
{
    public decimal TotalSales => Money.Round(TaxableSales + ExemptSales + ExportSales);
    public decimal TotalPurchases => Money.Round(TaxablePurchases + TaxableImports + ExemptPurchases);
    public decimal CreditVat => Money.Round(PurchaseVat + ImportVat);
    /// <summary>Sales VAT minus this period's credit minus credit brought forward.</summary>
    public decimal Net => Money.Round(SalesVat - CreditVat - CreditBroughtForward);
    public decimal Payable => Net > 0 ? Net : 0;
    public decimal CarryForward => Net < 0 ? -Net : 0;
}

/// <summary>
/// Nepal VAT return in the Inland Revenue Department's own register layouts, for downloading and
/// uploading with the monthly return. Same rules as <see cref="VatReport"/>: active documents by date,
/// expense VAT counted as purchase credit.
/// </summary>
public static class IrdVatReturn
{
    public static List<IrdSalesRow> Sales(Tx tx, DateOnly start, DateOnly end) =>
        Lines(tx, "sales", "sale_items", start, end)
            .Select(r => new IrdSalesRow(r.Long("id"), r.Date("date"), r.Str("number"), r.Str("party"), r.Str("pan"), r.Str("items"),
                Qty(r), Unit(r), r.Money("total_amount"), r.Money("exempt"), r.Money("taxable"), r.Money("vat")))
            .ToList();

    public static List<IrdPurchaseRow> Purchases(Tx tx, DateOnly start, DateOnly end)
    {
        var rows = Lines(tx, "purchases", "purchase_items", start, end)
            .Select(r => new IrdPurchaseRow(r.Long("id"), "Purchase", r.Date("date"), r.Str("number"), r.Str("party"), r.Str("pan"), r.Str("items"),
                Qty(r), Unit(r), r.Money("total_amount"), r.Money("exempt"), r.Money("taxable"), r.Money("vat")))
            .ToList();
        rows.AddRange(tx.Rows(
                """
                SELECT e.id, e.date, CASE WHEN e.reference_number <> '' THEN e.reference_number ELSE e.number END AS number,
                       e.amount, e.tax_amount, e.total_amount, e.description, c.name AS category,
                       COALESCE(p.name, NULLIF(e.payee, ''), e.description) AS party, COALESCE(p.pan_vat_no, '') AS pan
                FROM expenses e JOIN expense_categories c ON c.id = e.category_id LEFT JOIN parties p ON p.id = e.vendor_id
                WHERE e.status = 'ACTIVE' AND e.tax_amount > 0 AND e.date BETWEEN @start AND @end
                """, new { start, end })
            .Select(r => new IrdPurchaseRow(r.Long("id"), "Expense", r.Date("date"), r.Str("number"), r.Str("party"), r.Str("pan"),
                $"{r.Str("category")}: {r.Str("description")}", null, "", r.Money("total_amount"), 0, r.Money("amount"), r.Money("tax_amount"))));
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Kind).ThenBy(r => r.Id).ToList();
    }

    /// <summary>
    /// Return figures for the months from..to (fiscal order) of fiscal year <paramref name="fy"/>. Credit brought
    /// forward is worked out month by month from the first month that has any document.
    /// </summary>
    public static IrdReturnFigures Figures(Tx tx, int fy, int fromPos, int toPos, DateOnly today)
    {
        decimal carry = 0;
        foreach (var year in VatReport.FiscalYears(tx, today).Where(y => y <= fy).Order())
        {
            var months = VatReport.Months(tx, year);
            var stop = year == fy ? fromPos : months.Count;
            for (var i = 0; i < stop; i++)
            {
                var due = months[i].NetVat - carry;
                carry = due < 0 ? -due : 0;
            }
        }
        var selected = VatReport.Months(tx, fy).GetRange(fromPos, toPos - fromPos + 1);
        var t = VatReport.Total("", selected);
        return new IrdReturnFigures(
            TaxableSales: t.SalesTaxable, SalesVat: t.SalesVat, ExemptSales: t.SalesExempt, ExportSales: 0,
            TaxablePurchases: Money.Round(t.PurchaseTaxable + t.ExpenseTaxable), PurchaseVat: t.CreditVat,
            TaxableImports: 0, ImportVat: 0, ExemptPurchases: t.PurchaseExempt, CreditBroughtForward: Money.Round(carry));
    }

    private static IEnumerable<Row> Lines(Tx tx, string table, string items, DateOnly start, DateOnly end)
    {
        var number = table == "purchases" ? "CASE WHEN d.vendor_bill_number <> '' THEN d.vendor_bill_number ELSE d.number END" : "d.number";
        return tx.Rows(
            $"""
            SELECT d.id, d.date, {number} AS number, d.total_amount, p.name AS party, p.pan_vat_no AS pan,
                   SUM(CASE WHEN i.tax_rate > 0 THEN i.taxable_amount ELSE 0 END) AS taxable,
                   SUM(CASE WHEN i.tax_rate > 0 THEN 0 ELSE i.taxable_amount END) AS exempt,
                   SUM(i.tax_amount) AS vat,
                   GROUP_CONCAT(pr.name, ', ') AS items,
                   SUM(i.quantity) AS qty, COUNT(DISTINCT pr.unit) AS units, MIN(pr.unit) AS unit
            FROM {table} d JOIN parties p ON p.id = d.party_id
                 JOIN {items} i ON i.document_id = d.id AND i.revision = d.revision
                 JOIN products pr ON pr.id = i.product_id
            WHERE d.status = 'ACTIVE' AND d.date BETWEEN @start AND @end
            GROUP BY d.id ORDER BY d.date, d.id
            """, new { start, end });
    }

    /// <summary>Total quantity only when every line uses the same unit; adding kg to boxes means nothing.</summary>
    private static decimal? Qty(Row r) => r.Long("units") == 1 ? r.Qty("qty") : null;
    private static string Unit(Row r) => r.Long("units") == 1 ? UnitName(r.Str("unit")) : "";

    public static string UnitName(string unit) => unit switch
    {
        "PCS" => "Pcs", "KG" => "Kg", "BOX" => "Box", "LTR" => "Ltr", "METER" => "Meter", "SET" => "Set", "PACK" => "Pack", "DOZEN" => "Dozen",
        _ => unit
    };
}
