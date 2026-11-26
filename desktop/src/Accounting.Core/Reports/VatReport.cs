using Accounting.Core.Common;
using Accounting.Core.Data;

namespace Accounting.Core.Reports;

/// <summary>One Nepali month (or a whole fiscal year) of VAT figures.</summary>
public sealed record VatPeriod(
    string Label, int BsYear, int BsMonth, DateOnly Start, DateOnly End,
    decimal SalesTaxable, decimal SalesExempt, decimal SalesVat,
    decimal PurchaseTaxable, decimal PurchaseExempt, decimal PurchaseVat,
    decimal ExpenseTaxable, decimal ExpenseVat)
{
    public decimal SalesTotal => Money.Round(SalesTaxable + SalesExempt + SalesVat);
    public decimal CreditVat => Money.Round(PurchaseVat + ExpenseVat);
    /// <summary>Positive: VAT to pay to IRD. Negative: VAT credit to carry forward.</summary>
    public decimal NetVat => Money.Round(SalesVat - CreditVat);
}

/// <summary>A line of the sales or purchase book (बिक्री / खरिद खाता): one invoice, bill or taxed expense.</summary>
public sealed record VatRegisterRow(
    DateOnly Date, string Number, string PartyName, string PartyPan, string Kind, long Id,
    decimal Total, decimal Exempt, decimal Taxable, decimal Vat);

/// <summary>
/// VAT report by Nepali fiscal year (Shrawan 1 to Asar end) and month. Only active documents count,
/// by document date. Purchase VAT credit includes VAT paid on expenses.
/// </summary>
public static class VatReport
{
    /// <summary>Fiscal year order: Shrawan (4) ... Chaitra (12), Baishakh (1), Jestha (2), Asar (3).</summary>
    public static readonly IReadOnlyList<int> FiscalMonths = [4, 5, 6, 7, 8, 9, 10, 11, 12, 1, 2, 3];

    /// <summary>B.S. year a fiscal year starts in (FY 2082/83 = 2082) for an A.D. date.</summary>
    public static int FiscalYearOf(DateOnly ad)
    {
        var (y, m, _) = NepaliDate.FromAd(ad);
        return m >= 4 ? y : y - 1;
    }

    public static string FiscalYearLabel(int startYear) => $"{startYear}/{(startYear + 1) % 100:00}";

    /// <summary>B.S. year of a month inside fiscal year <paramref name="fy"/> (Baishakh–Asar fall in the next B.S. year).</summary>
    public static int YearOfMonth(int fy, int month) => month >= 4 ? fy : fy + 1;

    public static (DateOnly Start, DateOnly End) MonthRange(int fy, int month)
    {
        var y = YearOfMonth(fy, month);
        return (NepaliDate.ToAd(y, month, 1), NepaliDate.ToAd(y, month, NepaliDate.DaysInMonth(y, month)));
    }

    public static (DateOnly Start, DateOnly End) YearRange(int fy) => (MonthRange(fy, 4).Start, MonthRange(fy, 3).End);

    /// <summary>Fiscal years from the first document's year to the current one, newest first.</summary>
    public static List<int> FiscalYears(Tx tx, DateOnly today)
    {
        var first = tx.Row(
            """
            SELECT MIN(d) AS d FROM (
                SELECT MIN(date) AS d FROM sales UNION ALL SELECT MIN(date) FROM purchases UNION ALL SELECT MIN(date) FROM expenses)
            """)?.NullableDate("d");
        var current = FiscalYearOf(today);
        var from = first is { } f && f <= today ? FiscalYearOf(f) : current;
        return Enumerable.Range(from, current - from + 1).Reverse().ToList();
    }

    /// <summary>The 12 months of a fiscal year, Shrawan first, Asar last.</summary>
    public static List<VatPeriod> Months(Tx tx, int fy)
    {
        var (start, end) = YearRange(fy);
        var sales = TradeByDay(tx, "sales", "sale_items", start, end);
        var purchases = TradeByDay(tx, "purchases", "purchase_items", start, end);
        var expenses = tx.Rows(
                """
                SELECT date, SUM(CASE WHEN tax_amount > 0 THEN amount ELSE 0 END) AS taxable, SUM(tax_amount) AS vat
                FROM expenses WHERE status = 'ACTIVE' AND date BETWEEN @start AND @end GROUP BY date
                """, new { start, end })
            .Select(r => (Date: r.Date("date"), Taxable: r.Money("taxable"), Vat: r.Money("vat"))).ToList();

        return FiscalMonths.Select(m =>
        {
            var (s, e) = MonthRange(fy, m);
            bool In(DateOnly d) => d >= s && d <= e;
            var sl = sales.Where(x => In(x.Date)).ToList();
            var pl = purchases.Where(x => In(x.Date)).ToList();
            var el = expenses.Where(x => In(x.Date)).ToList();
            return new VatPeriod(NepaliDate.MonthNames[m - 1], YearOfMonth(fy, m), m, s, e,
                Money.Round(sl.Sum(x => x.Taxable)), Money.Round(sl.Sum(x => x.Exempt)), Money.Round(sl.Sum(x => x.Vat)),
                Money.Round(pl.Sum(x => x.Taxable)), Money.Round(pl.Sum(x => x.Exempt)), Money.Round(pl.Sum(x => x.Vat)),
                Money.Round(el.Sum(x => x.Taxable)), Money.Round(el.Sum(x => x.Vat)));
        }).ToList();
    }

    /// <summary>Sum of several periods (a whole year, or a range of months).</summary>
    public static VatPeriod Total(string label, IReadOnlyList<VatPeriod> periods) => new(
        label, periods.Count > 0 ? periods[0].BsYear : 0, 0,
        periods.Count > 0 ? periods.Min(p => p.Start) : default, periods.Count > 0 ? periods.Max(p => p.End) : default,
        Money.Round(periods.Sum(p => p.SalesTaxable)), Money.Round(periods.Sum(p => p.SalesExempt)), Money.Round(periods.Sum(p => p.SalesVat)),
        Money.Round(periods.Sum(p => p.PurchaseTaxable)), Money.Round(periods.Sum(p => p.PurchaseExempt)), Money.Round(periods.Sum(p => p.PurchaseVat)),
        Money.Round(periods.Sum(p => p.ExpenseTaxable)), Money.Round(periods.Sum(p => p.ExpenseVat)));

    private static List<(DateOnly Date, decimal Taxable, decimal Exempt, decimal Vat)> TradeByDay(Tx tx, string table, string items, DateOnly start, DateOnly end) =>
        tx.Rows(
                $"""
                SELECT d.date,
                       SUM(CASE WHEN i.tax_rate > 0 THEN i.taxable_amount ELSE 0 END) AS taxable,
                       SUM(CASE WHEN i.tax_rate > 0 THEN 0 ELSE i.taxable_amount END) AS exempt,
                       SUM(i.tax_amount) AS vat
                FROM {table} d JOIN {items} i ON i.document_id = d.id AND i.revision = d.revision
                WHERE d.status = 'ACTIVE' AND d.date BETWEEN @start AND @end
                GROUP BY d.date
                """, new { start, end })
            .Select(r => (r.Date("date"), r.Money("taxable"), r.Money("exempt"), r.Money("vat"))).ToList();

    /// <summary>Sales book: every active sales invoice in the period, oldest first.</summary>
    public static List<VatRegisterRow> SalesRegister(Tx tx, DateOnly start, DateOnly end) => TradeRegister(tx, "sales", "sale_items", "Sale", start, end);

    /// <summary>Purchase book: active purchase bills plus expenses that carry VAT, oldest first.</summary>
    public static List<VatRegisterRow> PurchaseRegister(Tx tx, DateOnly start, DateOnly end)
    {
        var rows = TradeRegister(tx, "purchases", "purchase_items", "Purchase", start, end);
        rows.AddRange(tx.Rows(
                """
                SELECT e.id, e.date, e.number, e.amount, e.tax_amount, e.total_amount,
                       COALESCE(p.name, NULLIF(e.payee, ''), e.description) AS party, COALESCE(p.pan_vat_no, '') AS pan
                FROM expenses e LEFT JOIN parties p ON p.id = e.vendor_id
                WHERE e.status = 'ACTIVE' AND e.tax_amount > 0 AND e.date BETWEEN @start AND @end
                """, new { start, end })
            .Select(r => new VatRegisterRow(r.Date("date"), r.Str("number"), r.Str("party"), r.Str("pan"), "Expense", r.Long("id"),
                r.Money("total_amount"), 0, r.Money("amount"), r.Money("tax_amount"))));
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Number, StringComparer.Ordinal).ToList();
    }

    private static List<VatRegisterRow> TradeRegister(Tx tx, string table, string items, string kind, DateOnly start, DateOnly end)
    {
        var number = table == "purchases" ? "CASE WHEN d.vendor_bill_number <> '' THEN d.vendor_bill_number ELSE d.number END" : "d.number";
        return tx.Rows(
                $"""
                SELECT d.id, d.date, {number} AS number, d.total_amount, p.name AS party, p.pan_vat_no AS pan,
                       SUM(CASE WHEN i.tax_rate > 0 THEN i.taxable_amount ELSE 0 END) AS taxable,
                       SUM(CASE WHEN i.tax_rate > 0 THEN 0 ELSE i.taxable_amount END) AS exempt,
                       SUM(i.tax_amount) AS vat
                FROM {table} d JOIN parties p ON p.id = d.party_id JOIN {items} i ON i.document_id = d.id AND i.revision = d.revision
                WHERE d.status = 'ACTIVE' AND d.date BETWEEN @start AND @end
                GROUP BY d.id ORDER BY d.date, d.id
                """, new { start, end })
            .Select(r => new VatRegisterRow(r.Date("date"), r.Str("number"), r.Str("party"), r.Str("pan"), kind, r.Long("id"),
                r.Money("total_amount"), r.Money("exempt"), r.Money("taxable"), r.Money("vat")))
            .ToList();
    }
}
