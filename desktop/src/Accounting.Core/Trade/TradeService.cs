using Accounting.Core.Audit;
using Accounting.Core.Common;
using Accounting.Core.Data;
using Accounting.Core.Inventory;
using Accounting.Core.Parties;
using Accounting.Core.Payments;
using Accounting.Core.Products;
using Accounting.Core.Security;

namespace Accounting.Core.Trade;

/// <summary>
/// Sales and purchases engine, ported from backend/apps/sales/services.py and purchases/services.py.
///
/// Sale:     validate stock -> invoice + lines -> stock ledger OUT -> optional payment.
/// Purchase: bill + lines -> stock ledger IN -> optional payment.
/// Everything runs in the caller's write transaction, so any failure (not enough stock,
/// bad discount, ...) saves nothing and does not use up a document number.
/// </summary>
public static class TradeService
{
    // ------------------------------------------------------------------ input

    private static void Validate(DocumentInput input, bool preview)
    {
        if (!preview && input.PartyId is null)
            throw new ValidationError("party", "This field is required.");
        if (input.Items.Count == 0)
            throw new ValidationError("items", "Add at least one item.");
        if (input.Items.Count > DocumentInput.MaxLines)
            throw new ValidationError("items", $"A document can contain at most {DocumentInput.MaxLines} lines.");
        if (input.DueDate is { } due && due < input.Date)
            throw new ValidationError("due_date", "Due date cannot be before the document date.");
        if (input.DiscountValue < 0)
            throw new ValidationError("discount_value", "Ensure this value is greater than or equal to 0.");
        if (input.ClaimAmount < 0)
            throw new ValidationError("claim_amount", "Ensure this value is greater than or equal to 0.");
        if (input.Notes.Length > 2000)
            throw new ValidationError("notes", "Ensure this field has no more than 2000 characters.");
        if (input.VendorBillNumber.Length > 60)
            throw new ValidationError("vendor_bill_number", "Ensure this field has no more than 60 characters.");
        foreach (var item in input.Items)
        {
            if (Money.Qty(item.Quantity) < 0.001m)
                throw new ValidationError("items", "Quantity must be at least 0.001.");
            if (item.UnitPrice < 0)
                throw new ValidationError("items", "Price cannot be negative.");
            if (item.DiscountValue < 0)
                throw new ValidationError("items", "Discount cannot be negative.");
        }
        if (input.Payment is { PayInFull: false } p && (p.Amount ?? 0) <= 0)
            throw new ValidationError("amount", "Enter the amount paid.");
    }

    private static Party ActiveParty(Tx tx, TradeKind kind, long partyId)
    {
        var party = tx.Rows("SELECT * FROM parties WHERE id = @partyId AND type = @type", new { partyId, type = kind.PartyType.ToCode() })
            .Select(PartyService.Map).FirstOrDefault()
            ?? throw new BusinessError($"{kind.PartyLabel} not found.", kind.IsSale ? "CUSTOMER_NOT_FOUND" : "VENDOR_NOT_FOUND");
        if (!party.IsActive)
            throw new BusinessError($"{kind.PartyLabel} {party.Name} is inactive.", "PARTY_INACTIVE");
        return party;
    }

    private static Dictionary<long, Product> ActiveProducts(Tx tx, TradeKind kind, IEnumerable<LineItemInput> items)
    {
        var ids = items.Select(i => i.ProductId).Distinct().Order().ToList();
        var products = ids.Select(id => ProductService.Find(tx, id)).OfType<Product>().ToDictionary(p => p.Id);
        var missing = ids.Where(id => !products.ContainsKey(id)).ToList();
        if (missing.Count > 0)
            throw new BusinessError($"Product(s) not found: [{string.Join(", ", missing)}]", "PRODUCT_NOT_FOUND", 404);
        var inactive = products.Values.Where(p => !p.IsActive).Select(p => p.Name).ToList();
        if (inactive.Count > 0)
            throw new BusinessError($"Inactive product(s) cannot be {(kind.IsSale ? "sold" : "used")}: {string.Join(", ", inactive)}", "PRODUCT_INACTIVE");
        return products;
    }

    /// <summary>The unit price defaults to the product's price; the tax rate always comes from the product master.</summary>
    private static DocumentTotals BuildTotals(TradeKind kind, DocumentInput input, Dictionary<long, Product> products) =>
        Calculations.CalculateDocument(
            input.Items.Select(i => new LineInput(i.Quantity, i.UnitPrice ?? kind.DefaultPrice(products[i.ProductId]),
                products[i.ProductId].TaxRate, i.DiscountType, i.DiscountValue, products[i.ProductId])).ToList(),
            input.DiscountType, input.DiscountValue, kind.IsSale ? 0m : input.ClaimAmount);

    private static DateOnly ResolveDueDate(Actor actor, DateOnly date, DateOnly? requested, int creditDays)
    {
        var standard = date.AddDays(creditDays);
        if (requested is null || requested == standard)
            return standard;
        if (!Permissions.Has(actor, "documents.override_due_date"))
            throw new BusinessError("You are not allowed to override the due date calculated from the credit terms.",
                "DUE_DATE_OVERRIDE_DENIED", 403);
        return requested.Value;
    }

    private static Dictionary<long, decimal> Requirements(DocumentInput input) =>
        input.Items.GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => g.Sum(i => Money.Qty(i.Quantity)));

    // ------------------------------------------------------------------ commands

    /// <summary>Totals for a document being entered (party may be missing). Sales also return available stock.</summary>
    public static TradePreview Calculate(Tx tx, Actor actor, TradeKind kind, DocumentInput input)
    {
        Permissions.Require(actor, kind.Permission + ".create");
        Validate(input with { Payment = null }, preview: true);
        var products = ActiveProducts(tx, kind, input.Items);
        var totals = BuildTotals(kind, input, products);
        var stock = kind.IsSale
            ? products.Keys.ToDictionary(id => id, id => Math.Min(InventoryService.CalculateStock(tx, id), InventoryService.AvailableOn(tx, id, input.Date)))
            : null;
        return new TradePreview(totals, products.Values.ToList(), stock);
    }

    /// <summary>A number from a phone's own series ("M1-000001"), checked so it is used only once.</summary>
    public static string PhoneNumber(Tx tx, string table, string number, string label)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(number, "^M[0-9]{1,3}-(R-)?[0-9]{6}$"))
            throw new ValidationError("number", "Not a phone number series (M1-000001).");
        if (tx.Scalar<long>($"SELECT COUNT(*) FROM {table} WHERE number = @number", new { number }) > 0)
            throw new BusinessError($"{label} {number} is already booked.", "ALREADY_BOOKED", 409);
        return number;
    }

    /// <summary>
    /// A vendor's bill number may be entered only once per vendor (ignoring case and spaces at the ends),
    /// so the same paper bill cannot be booked twice. Cancelled bills do not count, so a bill can be re-entered
    /// after cancelling a wrong entry. A blank number is not checked.
    /// </summary>
    private static void RejectDuplicateVendorBill(Tx tx, Party vendor, string vendorBillNumber, long? exceptId = null)
    {
        var billNo = vendorBillNumber.Trim();
        if (billNo.Length == 0)
            return;
        var existing = tx.Rows(
            """
            SELECT number, date FROM purchases
            WHERE party_id = @partyId AND status = 'ACTIVE' AND lower(trim(vendor_bill_number)) = lower(@billNo)
              AND (@exceptId IS NULL OR id <> @exceptId)
            ORDER BY id LIMIT 1
            """, new { partyId = vendor.Id, billNo, exceptId }).FirstOrDefault();
        if (existing is not null)
            throw new ValidationError("vendor_bill_number",
                $"Bill {billNo} from {vendor.Name} is already entered as {existing.Str("number")}.");
    }

    /// <summary>Save an invoice or bill. Warnings list products that sank to or below their reorder level (sales).</summary>
    public static SaveResult Create(Tx tx, Actor actor, TradeKind kind, DocumentInput input)
    {
        Permissions.Require(actor, kind.Permission + ".create");
        tx.RequireWrite();
        Validate(input, preview: false);
        var party = ActiveParty(tx, kind, input.PartyId!.Value);
        if (!kind.IsSale)
            RejectDuplicateVendorBill(tx, party, input.VendorBillNumber);
        var products = ActiveProducts(tx, kind, input.Items);
        if (kind.IsSale)
            InventoryService.CheckAvailability(tx, Requirements(input), input.Date);
        var totals = BuildTotals(kind, input, products);
        var dueDate = ResolveDueDate(actor, input.Date, input.DueDate, party.CreditDays);
        var number = input.Number is { } given ? PhoneNumber(tx, kind.Table, given, kind.Label) : Sequences.Next(tx, kind.SequenceKey);
        var id = tx.Insert(
            $"""
            INSERT INTO {kind.Table} (number, party_id, {(kind.IsSale ? "" : "vendor_bill_number, ")}date, due_date, subtotal, item_discount_total,
                discount_type, discount_value, discount_amount, {(kind.IsSale ? "" : "claim_amount, ")}taxable_amount, tax_amount, total_amount, notes, created_by)
            VALUES (@number, @partyId, {(kind.IsSale ? "" : "@vendorBillNumber, ")}@date, @dueDate, @subtotal, @itemDiscounts,
                @discountType, @discountValue, @discountAmount, {(kind.IsSale ? "" : "@claim, ")}@taxable, @tax, @total, @notes, @UserId)
            """, new
            {
                number, partyId = party.Id, vendorBillNumber = input.VendorBillNumber.Trim(), date = input.Date, dueDate,
                subtotal = Money.ToPaisa(totals.Subtotal), itemDiscounts = Money.ToPaisa(totals.ItemDiscountTotal),
                discountType = totals.DiscountType.ToCode(), discountValue = Money.ToPaisa(totals.DiscountValue),
                discountAmount = Money.ToPaisa(totals.DiscountAmount), claim = Money.ToPaisa(totals.ClaimAmount), taxable = Money.ToPaisa(totals.TaxableAmount),
                tax = Money.ToPaisa(totals.TaxAmount), total = Money.ToPaisa(totals.TotalAmount), notes = input.Notes.Trim(), actor.UserId,
            });
        InsertLines(tx, actor, kind, id, number, party, input.Date, totals, revision: 0);
        if (input.Payment is { } payment)
            PartyAccounts.PayOnCreation(tx, actor, AccountConfig.For(kind), Get(tx, kind, id), payment);
        var doc = Get(tx, kind, id);
        AuditLog.Record(tx, actor, AuditAction.Create, kind.ModelName, id, number, after: AuditLog.Snapshot(doc));
        return new SaveResult(doc, kind.IsSale ? StockWarnings(tx, products.Values) : []);
    }

    /// <summary>Lines of one revision, each posting its stock movement.</summary>
    private static void InsertLines(Tx tx, Actor actor, TradeKind kind, long id, string number, Party party, DateOnly date,
        DocumentTotals totals, int revision)
    {
        foreach (var line in totals.Lines)
        {
            var product = (Product)line.Ref!;
            tx.Execute(
                $"""
                INSERT INTO {kind.ItemsTable} (document_id, revision, product_id, quantity, unit_price, gross_amount, discount_type, discount_value,
                    discount_amount, invoice_discount_share, {(kind.IsSale ? "" : "claim_share, ")}taxable_amount, tax_rate, tax_amount, line_total)
                VALUES (@id, @revision, @productId, @quantity, @unitPrice, @gross, @discountType, @discountValue, @discountAmount, @share,
                    {(kind.IsSale ? "" : "@claimShare, ")}@taxable, @taxRate, @tax, @total)
                """, new
                {
                    id, revision, productId = product.Id, quantity = Money.ToMilli(line.Quantity), unitPrice = Money.ToPaisa(line.UnitPrice),
                    gross = Money.ToPaisa(line.GrossAmount), discountType = line.DiscountType.ToCode(),
                    discountValue = Money.ToPaisa(line.DiscountValue), discountAmount = Money.ToPaisa(line.DiscountAmount),
                    share = Money.ToPaisa(line.InvoiceDiscountShare), claimShare = Money.ToPaisa(line.ClaimShare), taxable = Money.ToPaisa(line.TaxableAmount),
                    taxRate = Money.ToPaisa(line.TaxRate), tax = Money.ToPaisa(line.TaxAmount), total = Money.ToPaisa(line.Total),
                });
            // Purchases carry the net landed cost per unit (after all discounts, excluding recoverable VAT). A claim is
            // counted as income, not as a lower cost, so it is added back here.
            InventoryService.PostMovement(tx, actor, product, date, kind.Movement,
                quantityIn: kind.IsSale ? 0 : line.Quantity, quantityOut: kind.IsSale ? line.Quantity : 0,
                referenceType: kind.ReferenceType, referenceId: id, referenceNumber: number,
                unitCost: kind.IsSale ? product.PurchasePrice : Money.Round((line.TaxableAmount + line.ClaimShare) / line.Quantity),
                notes: kind.IsSale ? $"Sale to {party.Name}" : $"Purchase from {party.Name}");
        }
    }

    /// <summary>
    /// Change a saved invoice or bill (party, date, lines, discount, notes) keeping its number and payments.
    /// The old lines stay in the database as history (an earlier revision); their stock is taken back with
    /// ledger rows on the old date and the new lines post on the new date, so stock and cost reports show only
    /// the corrected bill. Payments stay allocated as far as the new total allows; the rest, or all of it when
    /// the party changes, becomes an advance. A payment sent with the edit is ignored (record a payment instead).
    /// </summary>
    public static SaveResult Update(Tx tx, Actor actor, TradeKind kind, long id, DocumentInput input)
    {
        Permissions.Require(actor, kind.Permission + ".edit");
        tx.RequireWrite();
        var before = Get(tx, kind, id);
        if (before.IsCancelled)
            throw new BusinessError($"{before.Number} is cancelled and cannot be edited.", "CANCELLED");
        input = input with { Payment = null, Number = null };
        Validate(input, preview: false);
        var party = ActiveParty(tx, kind, input.PartyId!.Value);
        if (!kind.IsSale)
            RejectDuplicateVendorBill(tx, party, input.VendorBillNumber, exceptId: id);
        var products = ActiveProducts(tx, kind, input.Items);
        var totals = BuildTotals(kind, input, products);
        var dueDate = input.DueDate == before.DueDate && input.Date == before.Date && party.Id == before.PartyId
            ? before.DueDate
            : ResolveDueDate(actor, input.Date, input.DueDate, party.CreditDays);
        var revision = before.Revision + 1;

        // A sale gives its old stock back first; a purchase takes its new stock in first, so a bill whose goods
        // were partly sold can still be corrected as long as the new quantities cover them.
        if (kind.IsSale)
        {
            ReverseLines(tx, actor, kind, before);
            InventoryService.CheckAvailability(tx, Requirements(input), input.Date);
        }
        tx.Execute(
            $"""
            UPDATE {kind.Table} SET party_id = @partyId, {(kind.IsSale ? "" : "vendor_bill_number = @vendorBillNumber, ")}date = @date,
                due_date = @dueDate, subtotal = @subtotal, item_discount_total = @itemDiscounts, discount_type = @discountType,
                discount_value = @discountValue, discount_amount = @discountAmount, {(kind.IsSale ? "" : "claim_amount = @claim, ")}taxable_amount = @taxable, tax_amount = @tax,
                total_amount = @total, amount_paid = MIN(amount_paid, @total), notes = @notes, revision = @revision,
                edited_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE id = @id
            """, new
            {
                id, partyId = party.Id, vendorBillNumber = input.VendorBillNumber.Trim(), date = input.Date, dueDate,
                subtotal = Money.ToPaisa(totals.Subtotal), itemDiscounts = Money.ToPaisa(totals.ItemDiscountTotal),
                discountType = totals.DiscountType.ToCode(), discountValue = Money.ToPaisa(totals.DiscountValue),
                discountAmount = Money.ToPaisa(totals.DiscountAmount), claim = Money.ToPaisa(totals.ClaimAmount), taxable = Money.ToPaisa(totals.TaxableAmount),
                tax = Money.ToPaisa(totals.TaxAmount), total = Money.ToPaisa(totals.TotalAmount), notes = input.Notes.Trim(), revision,
            });
        InsertLines(tx, actor, kind, id, before.Number, party, input.Date, totals, revision);
        if (!kind.IsSale)
            ReverseLines(tx, actor, kind, before);

        var released = PartyAccounts.DocumentEdited(tx, actor, AccountConfig.For(kind), Get(tx, kind, id), partyChanged: party.Id != before.PartyId);
        var after = Get(tx, kind, id);
        AuditLog.Record(tx, actor, AuditAction.Update, kind.ModelName, id, after.Number, AuditLog.Snapshot(before), AuditLog.Snapshot(after));
        var warnings = kind.IsSale ? StockWarnings(tx, products.Values) : [];
        if (released > 0)
            warnings.Insert(0, $"{released:0.00} already paid on {after.Number} is now an advance of {before.PartyName}.");
        return new SaveResult(after, warnings);
    }

    /// <summary>Take back the stock of a document's current lines, on the document's own date (used by edits).</summary>
    private static void ReverseLines(Tx tx, Actor actor, TradeKind kind, TradeDocument doc)
    {
        foreach (var line in doc.Lines)
        {
            var product = ProductService.Get(tx, line.ProductId);
            try
            {
                InventoryService.PostMovement(tx, actor, product, doc.Date, kind.Movement,
                    quantityIn: kind.IsSale ? line.Quantity : 0, quantityOut: kind.IsSale ? 0 : line.Quantity,
                    referenceType: kind.ReferenceType, referenceId: doc.Id, referenceNumber: doc.Number,
                    unitCost: kind.IsSale ? product.PurchasePrice : Money.Round(line.TaxableAmount / line.Quantity),
                    notes: $"Edit of {doc.Number}: earlier line removed");
            }
            catch (InsufficientStockError err) when (!kind.IsSale)
            {
                throw new InsufficientStockError(
                    $"Cannot reduce {product.Name} on {doc.Number}: that stock has already been used. {err.Message}", err.Details);
            }
        }
    }

    private static List<string> StockWarnings(Tx tx, IEnumerable<Product> products)
    {
        var warnings = new List<string>();
        foreach (var product in products)
        {
            var stock = InventoryService.CalculateStock(tx, product.Id);
            if (stock <= product.ReorderLevel)
                warnings.Add(stock > 0
                    ? $"{product.Name} is below reorder level ({stock.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} {product.Unit.Display()} left)."
                    : $"{product.Name} is now out of stock.");
        }
        return warnings;
    }

    /// <summary>
    /// Cancel an invoice or bill: stock is reversed with new ledger rows dated today and any
    /// payments against it become unallocated advances. Nothing is deleted.
    /// </summary>
    public static TradeDocument Cancel(Tx tx, Actor actor, TradeKind kind, long id, string reason)
    {
        Permissions.Require(actor, kind.Permission + ".cancel");
        tx.RequireWrite();
        var before = Get(tx, kind, id);
        if (before.IsCancelled)
            throw new BusinessError($"{before.Number} is already cancelled.", "ALREADY_CANCELLED");
        if (string.IsNullOrWhiteSpace(reason))
            throw new BusinessError("A cancellation reason is required.", "REASON_REQUIRED");
        foreach (var line in before.Lines)
        {
            var product = ProductService.Get(tx, line.ProductId);
            try
            {
                InventoryService.PostMovement(tx, actor, product, tx.Today, kind.CancelMovement,
                    quantityIn: kind.IsSale ? line.Quantity : 0, quantityOut: kind.IsSale ? 0 : line.Quantity,
                    referenceType: kind.ReferenceType, referenceId: id, referenceNumber: before.Number,
                    unitCost: kind.IsSale ? product.PurchasePrice : line.UnitPrice, notes: $"Cancellation of {before.Number}");
            }
            catch (InsufficientStockError err) when (!kind.IsSale)
            {
                throw new InsufficientStockError(
                    $"Cannot cancel {before.Number}: stock of {product.Name} has already been used. {err.Message}", err.Details);
            }
        }
        PartyAccounts.ReleaseDocumentAllocations(tx, actor, AccountConfig.For(kind), before);
        tx.Execute(
            $"""
            UPDATE {kind.Table} SET status = 'CANCELLED', cancelled_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), cancelled_on = @today,
                cancelled_by = @UserId, cancel_reason = @reason, updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE id = @id
            """, new { id, today = tx.Today, actor.UserId, reason = reason.Trim()[..Math.Min(reason.Trim().Length, 255)] });
        var after = Get(tx, kind, id);
        AuditLog.Record(tx, actor, AuditAction.Cancel, kind.ModelName, id, after.Number, AuditLog.Snapshot(before), AuditLog.Snapshot(after));
        return after;
    }

    // ------------------------------------------------------------------ queries

    private static string Select(TradeKind kind) =>
        $"""
        SELECT d.*, p.name AS party_name, u.username AS created_by_name {(kind.IsSale ? ", '' AS vendor_bill_number" : "")}
        FROM {kind.Table} d
        JOIN parties p ON p.id = d.party_id
        JOIN users u ON u.id = d.created_by
        """;

    /// <summary>
    /// Unit price of the product on the latest active document: the same party's first, else anyone's.
    /// Null when the product was never on one. Used to fill the price on a new line.
    /// </summary>
    public static LastPrice? LastPriceFor(Tx tx, TradeKind kind, long productId, long? partyId)
    {
        var rows = tx.Rows($"""
            SELECT i.unit_price, d.id, d.number, d.date, d.party_id {(kind.IsSale ? "" : ", d.vendor_bill_number")}
            FROM {kind.ItemsTable} i JOIN {kind.Table} d ON d.id = i.document_id AND i.revision = d.revision
            WHERE i.product_id = @productId AND d.status = 'ACTIVE'
            ORDER BY (CASE WHEN d.party_id = @partyId THEN 0 ELSE 1 END), d.date DESC, d.id DESC, i.id DESC
            LIMIT 1
            """, new { productId, partyId }).ToList();
        if (rows.Count == 0)
            return null;
        var r = rows[0];
        var number = !kind.IsSale && r.Str("vendor_bill_number").Trim() is { Length: > 0 } vb ? vb : r.Str("number");
        return new LastPrice(r.Money("unit_price"), r.Long("id"), number, r.Date("date"), partyId is { } p && r.Long("party_id") == p);
    }

    public static TradeDocument Get(Tx tx, TradeKind kind, long id) =>
        Find(tx, kind, id) ?? throw new NotFoundError($"{kind.Label} not found.");

    public static TradeDocument? Find(Tx tx, TradeKind kind, long id)
    {
        var doc = tx.Rows(Select(kind) + " WHERE d.id = @id", new { id }).Select(r => Map(kind, r)).FirstOrDefault();
        return doc is null ? null : doc with { Lines = Lines(tx, kind, id) };
    }

    private static IReadOnlyList<TradeLine> Lines(Tx tx, TradeKind kind, long documentId) =>
        tx.Rows($"""
                 SELECT i.*, p.name AS product_name, p.sku_code, p.hs_code, p.unit FROM {kind.ItemsTable} i
                 JOIN products p ON p.id = i.product_id
                 WHERE i.document_id = @documentId AND i.revision = (SELECT revision FROM {kind.Table} WHERE id = @documentId)
                 ORDER BY i.id
                 """, new { documentId })
            .Select(r => new TradeLine
            {
                Id = r.Long("id"),
                ProductId = r.Long("product_id"),
                ProductName = r.Str("product_name"),
                SkuCode = r.Str("sku_code"),
                HsCode = r.Str("hs_code"),
                Unit = Units.Parse(r.Str("unit")).Display(),
                Quantity = r.Qty("quantity"),
                UnitPrice = r.Money("unit_price"),
                GrossAmount = r.Money("gross_amount"),
                DiscountType = DiscountTypes.Parse(r.NullableStr("discount_type")),
                DiscountValue = r.Money("discount_value"),
                DiscountAmount = r.Money("discount_amount"),
                InvoiceDiscountShare = r.Money("invoice_discount_share"),
                ClaimShare = r.Has("claim_share") ? r.Money("claim_share") : 0,
                TaxableAmount = r.Money("taxable_amount"),
                TaxRate = r.Rate("tax_rate"),
                TaxAmount = r.Money("tax_amount"),
                LineTotal = r.Money("line_total"),
            }).ToList();

    /// <summary>Documents newest first, without their lines.</summary>
    public static Page<TradeDocument> List(Tx tx, TradeKind kind, TradeFilter filter, PageRequest? page = null)
    {
        page ??= PageRequest.First;
        var where =
            $"""
            WHERE (@start IS NULL OR d.date >= @start) AND (@end IS NULL OR d.date <= @end)
              AND (@partyId IS NULL OR d.party_id = @partyId) AND (@number IS NULL OR d.number LIKE @number)
              AND (@paymentStatus IS NULL OR d.payment_status = @paymentStatus) AND (@status IS NULL OR d.status = @status)
              AND (@search IS NULL OR d.number LIKE @search OR p.name LIKE @search OR p.pan_vat_no LIKE @search
                   OR {(kind.IsSale ? "p.phone" : "d.vendor_bill_number")} LIKE @search)
            """;
        var args = new
        {
            start = filter.Start, end = filter.End, partyId = filter.PartyId, number = ProductService.LikePattern(filter.Number),
            paymentStatus = filter.PaymentStatus, status = filter.Status, search = ProductService.LikePattern(filter.Search),
            limit = page.Size, offset = page.Offset,
        };
        var count = tx.Scalar<long>($"SELECT COUNT(*) FROM {kind.Table} d JOIN parties p ON p.id = d.party_id {where}", args);
        var rows = tx.Rows($"{Select(kind)} {where} ORDER BY {OrderBy(filter.Ordering)} LIMIT @limit OFFSET @offset", args)
            .Select(r => Map(kind, r)).ToList();
        return new Page<TradeDocument>(rows, (int)count, page.Page, page.Size);
    }

    private static readonly Dictionary<string, string> Orderings = new()
    {
        ["date"] = "d.date", ["number"] = "d.number", ["invoice_number"] = "d.number", ["bill_number"] = "d.number",
        ["total_amount"] = "d.total_amount", ["due_date"] = "d.due_date",
    };

    private static string OrderBy(string? ordering) =>
        ordering is { } o && Orderings.TryGetValue(o.TrimStart('-'), out var column)
            ? $"{column}{(o.StartsWith('-') ? " DESC" : "")}, d.id{(o.StartsWith('-') ? " DESC" : "")}"
            : "d.date DESC, d.id DESC";

    private static TradeDocument Map(TradeKind kind, Row r) => new()
    {
        Id = r.Long("id"),
        Kind = kind,
        Number = r.Str("number"),
        PartyId = r.Long("party_id"),
        PartyName = r.Str("party_name"),
        VendorBillNumber = r.Str("vendor_bill_number"),
        Date = r.Date("date"),
        DueDate = r.Date("due_date"),
        Subtotal = r.Money("subtotal"),
        ItemDiscountTotal = r.Money("item_discount_total"),
        DiscountType = DiscountTypes.Parse(r.NullableStr("discount_type")),
        DiscountValue = r.Money("discount_value"),
        DiscountAmount = r.Money("discount_amount"),
        ClaimAmount = r.Has("claim_amount") ? r.Money("claim_amount") : 0,
        TaxableAmount = r.Money("taxable_amount"),
        TaxAmount = r.Money("tax_amount"),
        TotalAmount = r.Money("total_amount"),
        AmountPaid = r.Money("amount_paid"),
        PaymentStatus = r.Str("payment_status"),
        Status = r.Str("status"),
        Notes = r.Str("notes"),
        CancelledAt = r.NullableStr("cancelled_at") is null ? null : r.Timestamp("cancelled_at"),
        CancelledOn = r.NullableDate("cancelled_on"),
        CancelReason = r.Str("cancel_reason"),
        CreatedBy = r.Long("created_by"),
        CreatedByName = r.Str("created_by_name"),
        CancelledBy = r.NullableLong("cancelled_by"),
        CreatedAt = r.Timestamp("created_at"),
        Revision = (int)r.Long("revision"),
        EditedAt = r.NullableStr("edited_at") is null ? null : r.Timestamp("edited_at"),
    };
}
