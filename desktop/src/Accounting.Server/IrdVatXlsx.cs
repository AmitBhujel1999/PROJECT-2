using Accounting.Core.Common;
using Accounting.Core.Reports;
using ClosedXML.Excel;

namespace Accounting.Server;

/// <summary>
/// The VAT return as an Excel workbook in the Inland Revenue Department's own layouts: the sales
/// register (बिक्री खाता) and purchase register (खरिद खाता) of VAT Rules 2053 rule 23(1), same columns,
/// headings and order as IRD's templates, plus a sheet with the return form figures.
/// Amounts are numbers with two decimals; dates are B.S. (yyyy.mm.dd).
/// </summary>
public static class IrdVatXlsx
{
    private const string MoneyFormat = "0.00";

    public sealed record Header(string Pan, string Name, string FiscalYear, string Period);

    public static byte[] Write(Header h, List<IrdSalesRow>? sales, List<IrdPurchaseRow>? purchases, IrdReturnFigures? figures)
    {
        using var book = new XLWorkbook();
        if (sales is not null)
            SalesSheet(book, h, sales);
        if (purchases is not null)
            PurchaseSheet(book, h, purchases);
        if (figures is not null)
            ReturnSheet(book, h, figures);
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    public static string BsDate(DateOnly ad) => NepaliDate.Format(ad).Replace('-', '.');

    private static void Top(IXLWorksheet ws, string title, string rule, int lastCol, Header h)
    {
        ws.Cell(1, 1).Value = title;
        ws.Cell(2, 1).Value = rule;
        ws.Cell(4, 1).Value =
            $"करदाता दर्ता नं (PAN) : {h.Pan}        करदाताको नाम: {h.Name}         साल    {h.FiscalYear}      कर अवधि: {h.Period}";
        for (var r = 1; r <= 4; r++)
            ws.Range(r, 1, r, lastCol).Merge().Style.Alignment.SetHorizontal(r == 4 ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Center);
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
    }

    private static void Head(IXLWorksheet ws, int lastCol)
    {
        var head = ws.Range(5, 1, 6, lastCol);
        head.Style.Font.SetBold().Alignment.SetWrapText().Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
            .Alignment.SetVertical(XLAlignmentVerticalValues.Center).Fill.SetBackgroundColor(XLColor.FromHtml("#E8F1EC"));
        head.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        ws.Row(6).Height = 60;
    }

    private static void Body(IXLWorksheet ws, int firstRow, int lastRow, int lastCol, int[] moneyCols)
    {
        if (lastRow < firstRow)
            return;
        var body = ws.Range(firstRow, 1, lastRow, lastCol);
        body.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        foreach (var c in moneyCols)
            ws.Range(firstRow, c, lastRow, c).Style.NumberFormat.Format = MoneyFormat;
    }

    private static void Set(IXLCell cell, decimal value) => cell.Value = value;
    private static void Set(IXLCell cell, decimal? value)
    {
        if (value is { } v)
            cell.Value = v;
    }

    // ----------------------------------------------------------------- बिक्री खाता (A..O)

    private static void SalesSheet(XLWorkbook book, Header h, List<IrdSalesRow> rows)
    {
        var ws = book.Worksheets.Add("बिक्री खाता");
        const int last = 15;
        Top(ws, "बिक्री खाता", "(नियम २३ को उपनियम (१) को खण्ड  (ज) संग सम्बन्धित )", last, h);
        ws.Cell(5, 1).Value = "बीजक";
        ws.Range(5, 1, 5, 7).Merge();
        ws.Cell(5, 8).Value = "जम्मा बिक्री / निकासी (रु)";
        ws.Range(5, 8, 6, 8).Merge();
        ws.Cell(5, 9).Value = "स्थानीय कर छुटको बिक्री  मूल्य (रु)";
        ws.Range(5, 9, 6, 9).Merge();
        ws.Cell(5, 10).Value = "करयोग्य बिक्री";
        ws.Range(5, 10, 5, 11).Merge();
        ws.Cell(5, 12).Value = "निकासी";
        ws.Range(5, 12, 5, 15).Merge();
        string[] sub = ["मिति", "बीजक नम्बर", "खरिदकर्ताको नाम", "खरिदकर्ताको स्थायी लेखा नम्बर", "वस्तु वा सेवाको नाम", "वस्तु वा सेवाको परिमाण",
            "वस्तु वा सेवाको परिमाण मापन गर्ने इकाइ"];
        for (var i = 0; i < sub.Length; i++)
            ws.Cell(6, i + 1).Value = sub[i];
        ws.Cell(6, 10).Value = "मूल्य (रु)";
        ws.Cell(6, 11).Value = "कर (रु)";
        ws.Cell(6, 12).Value = "निकासी गरेको वस्तु वा सेवाको मूल्य (रु)";
        ws.Cell(6, 13).Value = "निकासी गरेको देश";
        ws.Cell(6, 14).Value = "निकासी प्रज्ञापनपत्र नम्बर";
        ws.Cell(6, 15).Value = "निकासी प्रज्ञापनपत्र मिति";
        Head(ws, last);

        var r = 7;
        foreach (var s in rows)
        {
            ws.Cell(r, 1).Value = BsDate(s.Date);
            ws.Cell(r, 2).Value = s.InvoiceNo;
            ws.Cell(r, 3).Value = s.Buyer;
            ws.Cell(r, 4).Value = s.BuyerPan;
            ws.Cell(r, 5).Value = s.Items;
            Set(ws.Cell(r, 6), s.Quantity);
            ws.Cell(r, 7).Value = s.Unit;
            Set(ws.Cell(r, 8), s.Total);
            Set(ws.Cell(r, 9), s.LocalExempt);
            Set(ws.Cell(r, 10), s.Taxable);
            Set(ws.Cell(r, 11), s.Vat);
            r++;
        }
        ws.Cell(r, 1).Value = "जम्मा";
        ws.Range(r, 1, r, 7).Merge();
        Set(ws.Cell(r, 8), rows.Sum(x => x.Total));
        Set(ws.Cell(r, 9), rows.Sum(x => x.LocalExempt));
        Set(ws.Cell(r, 10), rows.Sum(x => x.Taxable));
        Set(ws.Cell(r, 11), rows.Sum(x => x.Vat));
        ws.Row(r).Style.Font.SetBold();
        Body(ws, 7, r, last, [8, 9, 10, 11, 12]);
        Widths(ws, [11, 14, 26, 13, 30, 10, 10, 14, 14, 14, 12, 14, 12, 14, 12]);
        ws.Range(7, 4, r, 4).Style.NumberFormat.Format = "@";
        ws.SheetView.FreezeRows(6);
    }

    // ----------------------------------------------------------------- खरिद खाता (A..P)

    private static void PurchaseSheet(XLWorkbook book, Header h, List<IrdPurchaseRow> rows)
    {
        var ws = book.Worksheets.Add("खरिद खाता");
        const int last = 16;
        Top(ws, "खरिद खाता", "(नियम २३ को उपनियम (१) को खण्ड  (छ) संग सम्बन्धित )", last, h);
        ws.Cell(5, 1).Value = "बीजक / प्रज्ञापनपत्र नम्बर";
        ws.Range(5, 1, 5, 8).Merge();
        ws.Cell(5, 9).Value = "जम्मा खरिद मूल्य (रु)";
        ws.Range(5, 9, 6, 9).Merge();
        ws.Cell(5, 10).Value = "कर छुट हुने वस्तु वा सेवाको खरिद / पैठारी मूल्य (रु)";
        ws.Range(5, 10, 6, 10).Merge();
        ws.Cell(5, 11).Value = "करयोग्य खरिद (पूंजीगत बाहेक)";
        ws.Range(5, 11, 5, 12).Merge();
        ws.Cell(5, 13).Value = "करयोग्य पैठारी (पूंजीगत बाहेक)";
        ws.Range(5, 13, 5, 14).Merge();
        ws.Cell(5, 15).Value = "पूंजीगत करयोग्य खरिद / पैठारी";
        ws.Range(5, 15, 5, 16).Merge();
        string[] sub = ["मिति", "बीजक नं.", "प्रज्ञापनपत्र नं.", "आपूर्तिकर्ताको नाम", "आपूर्तिकर्ताको स्थायी लेखा नम्बर",
            "खरिद/पैठारी गरिएका वस्तु वा सेवाको विवरण", "खरिद/पैठारी गरिएका वस्तु वा सेवाको परिमाण", "खरिद/पैठारी गरिएका वस्तु वा सेवा मापन गर्ने इकाइ"];
        for (var i = 0; i < sub.Length; i++)
            ws.Cell(6, i + 1).Value = sub[i];
        for (var c = 11; c <= 16; c += 2)
        {
            ws.Cell(6, c).Value = "मूल्य (रु)";
            ws.Cell(6, c + 1).Value = "कर (रु)";
        }
        Head(ws, last);

        var r = 7;
        foreach (var p in rows)
        {
            ws.Cell(r, 1).Value = BsDate(p.Date);
            ws.Cell(r, 2).Value = p.BillNo;
            ws.Cell(r, 4).Value = p.Supplier;
            ws.Cell(r, 5).Value = p.SupplierPan;
            ws.Cell(r, 6).Value = p.Items;
            Set(ws.Cell(r, 7), p.Quantity);
            ws.Cell(r, 8).Value = p.Unit;
            Set(ws.Cell(r, 9), p.Total);
            Set(ws.Cell(r, 10), p.Exempt);
            Set(ws.Cell(r, 11), p.Taxable);
            Set(ws.Cell(r, 12), p.Vat);
            r++;
        }
        ws.Cell(r, 1).Value = "जम्मा";
        ws.Range(r, 1, r, 8).Merge();
        Set(ws.Cell(r, 9), rows.Sum(x => x.Total));
        Set(ws.Cell(r, 10), rows.Sum(x => x.Exempt));
        Set(ws.Cell(r, 11), rows.Sum(x => x.Taxable));
        Set(ws.Cell(r, 12), rows.Sum(x => x.Vat));
        ws.Row(r).Style.Font.SetBold();
        Body(ws, 7, r, last, [9, 10, 11, 12, 13, 14, 15, 16]);
        Widths(ws, [11, 14, 12, 26, 13, 30, 10, 10, 14, 14, 14, 12, 12, 10, 12, 10]);
        ws.Range(7, 5, r, 5).Style.NumberFormat.Format = "@";
        ws.SheetView.FreezeRows(6);
    }

    // ----------------------------------------------------------------- return figures

    private static void ReturnSheet(XLWorkbook book, Header h, IrdReturnFigures f)
    {
        var ws = book.Worksheets.Add("मू.अ.कर विवरण");
        ws.Cell(1, 1).Value = "मूल्य अभिवृद्धि कर विवरण (VAT return figures)";
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        ws.Range(1, 1, 1, 4).Merge();
        ws.Cell(2, 1).Value = $"करदाता दर्ता नं (PAN) : {h.Pan}    करदाताको नाम: {h.Name}    साल {h.FiscalYear}    कर अवधि: {h.Period}";
        ws.Range(2, 1, 2, 4).Merge();
        ws.Cell(4, 1).Value = "विवरण";
        ws.Cell(4, 2).Value = "Description";
        ws.Cell(4, 3).Value = "मूल्य (रु) / Value";
        ws.Cell(4, 4).Value = "कर (रु) / VAT";
        ws.Range(4, 1, 4, 4).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E8F1EC"));

        (string Np, string En, decimal? Value, decimal? Vat, bool Bold)[] lines =
        [
            ("करयोग्य बिक्री", "Taxable sales", f.TaxableSales, f.SalesVat, false),
            ("निकासी", "Export", f.ExportSales, null, false),
            ("कर छुट बिक्री", "Exempt sales", f.ExemptSales, null, false),
            ("जम्मा बिक्री", "Total sales", f.TotalSales, f.SalesVat, true),
            ("करयोग्य खरिद", "Taxable purchases (incl. expenses with VAT)", f.TaxablePurchases, f.PurchaseVat, false),
            ("करयोग्य पैठारी", "Taxable imports", f.TaxableImports, f.ImportVat, false),
            ("कर छुट खरिद / पैठारी", "Exempt purchases / imports", f.ExemptPurchases, null, false),
            ("जम्मा खरिद", "Total purchases", f.TotalPurchases, f.CreditVat, true),
            ("अघिल्लो महिनाबाट सारिएको मिलान गर्न बाँकी कर", "Credit brought forward from earlier months", null, f.CreditBroughtForward, false),
            ("तिर्नुपर्ने कर", "VAT payable", null, f.Payable, true),
            ("अर्को महिनामा सार्ने कर", "Credit to carry forward", null, f.CarryForward, true),
        ];
        var r = 5;
        foreach (var l in lines)
        {
            ws.Cell(r, 1).Value = l.Np;
            ws.Cell(r, 2).Value = l.En;
            Set(ws.Cell(r, 3), l.Value);
            Set(ws.Cell(r, 4), l.Vat);
            if (l.Bold)
                ws.Row(r).Style.Font.SetBold();
            r++;
        }
        var body = ws.Range(4, 1, r - 1, 4);
        body.Style.Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorder(XLBorderStyleValues.Thin);
        ws.Range(5, 3, r - 1, 4).Style.NumberFormat.Format = MoneyFormat;
        ws.Cell(r + 1, 1).Value = "Prepared by Mero Lekhapal. Check the figures before entering them in the IRD taxpayer portal.";
        ws.Cell(r + 1, 1).Style.Font.SetItalic();
        Widths(ws, [40, 44, 18, 16]);
    }

    private static void Widths(IXLWorksheet ws, int[] widths)
    {
        for (var i = 0; i < widths.Length; i++)
            ws.Column(i + 1).Width = widths[i];
    }
}
