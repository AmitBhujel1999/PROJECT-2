using System.Globalization;
using Accounting.Core.Common;
using Accounting.Core.Reports;
using ClosedXML.Excel;

namespace Accounting.Server;

/// <summary>
/// Reports as real Excel workbooks: amounts are numbers (so SUM works), bold frozen header, totals row,
/// fitted columns. One sheet per table.
/// </summary>
public static class ReportXlsx
{
    private const string MoneyFormat = "#,##0.00;-#,##0.00;\"-\"";

    public static byte[] Write(IReadOnlyList<ReportTable> tables, BusinessSettings settings)
    {
        using var book = new XLWorkbook();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
            Sheet(book, table, settings, names);
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private static void Sheet(XLWorkbook book, ReportTable table, BusinessSettings settings, HashSet<string> names)
    {
        var name = new string(table.Title.Where(c => !"[]:*?/\\".Contains(c)).ToArray()).Trim();
        name = name.Length == 0 ? "Report" : name[..Math.Min(31, name.Length)];
        for (var i = 2; !names.Add(name); i++)
            name = $"{name[..Math.Min(28, name.Length)]} {i}";
        var ws = book.Worksheets.Add(name);
        var cols = table.Columns.Count;

        var r = 1;
        ws.Cell(r, 1).Value = settings.BusinessName;
        ws.Cell(r, 1).Style.Font.SetBold().Font.SetFontSize(14);
        ws.Cell(++r, 1).Value = table.Title;
        ws.Cell(r, 1).Style.Font.SetBold().Font.SetFontSize(12);
        foreach (var (label, value) in table.Meta.Concat(table.Summary))
        {
            ws.Cell(++r, 1).Value = label;
            ws.Cell(r, 1).Style.Font.SetFontColor(XLColor.Gray);
            Put(ws.Cell(r, 2), value, table.Summary.Any(s => s.Label == label && s.Value == value));
        }
        r += 2;

        var header = r;
        for (var c = 0; c < cols; c++)
        {
            var cell = ws.Cell(r, c + 1);
            cell.Value = table.Columns[c].Label;
            if (table.Columns[c].Numeric)
                cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
        }
        var head = ws.Range(r, 1, r, cols);
        head.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#E8EEF7"))
            .Border.SetBottomBorder(XLBorderStyleValues.Thin);

        for (var i = 0; i < table.Rows.Count; i++)
        {
            r++;
            Row(ws, r, table.Rows[i], table.Columns);
            if (table.BoldRows.Contains(i))
                ws.Range(r, 1, r, cols).Style.Font.SetBold();
        }
        if (table.Totals is { } totals)
        {
            r++;
            Row(ws, r, totals, table.Columns);
            ws.Range(r, 1, r, cols).Style.Font.SetBold().Border.SetTopBorder(XLBorderStyleValues.Thin)
                .Fill.SetBackgroundColor(XLColor.FromHtml("#F3F4F6"));
        }

        ws.SheetView.FreezeRows(header);
        if (r > header)
            ws.Range(header, 1, r, cols).SetAutoFilter();
        ws.Columns(1, cols).AdjustToContents(header, r, 8, 60);
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 14);
        ws.PageSetup.PageOrientation = table.Landscape ? XLPageOrientation.Landscape : XLPageOrientation.Portrait;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.SetRowsToRepeatAtTop(header, header);
    }

    private static void Row(IXLWorksheet ws, int r, string[] cells, IReadOnlyList<ReportColumn> columns)
    {
        for (var c = 0; c < Math.Min(cells.Length, columns.Count); c++)
            Put(ws.Cell(r, c + 1), cells[c], columns[c].Numeric);
    }

    /// <summary>Numeric columns get numbers ("1,23,456.00" -> 123456, "-" -> blank); everything else stays text.</summary>
    private static void Put(IXLCell cell, string? text, bool numeric)
    {
        text ??= "";
        if (numeric && Number(text) is { } n)
        {
            cell.Value = n;
            cell.Style.NumberFormat.Format = text.Contains('.') ? MoneyFormat : "#,##0.###";
            return;
        }
        if (numeric && text.Trim() is "-" or "—")
            return;
        cell.Value = text;
        if (numeric)
            cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
    }

    private static decimal? Number(string text)
    {
        var t = text.Trim().Replace(",", "");
        var negative = t.StartsWith('(') && t.EndsWith(')');
        if (negative)
            t = t[1..^1];
        return t.Length > 0 && decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? (negative ? -v : v) : null;
    }
}
