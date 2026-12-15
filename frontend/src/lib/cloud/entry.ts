/**
 * Entries made on a phone while it uses the online copy (away from the shop Wi-Fi): sales, receipts,
 * purchases, vendor payments, expenses, journal vouchers, contras, and new customers, vendors and items.
 *
 * The phone works out the totals itself (calc.ts, same rules as the PC), gives the entry the next
 * number of its own series and leaves it in Firebase (books/{book}/outbox/{number}). Sales
 * (M1-000001) and receipts (M1-R-000001) keep that number on the PC: it is printed for the customer.
 * Everything else waits under a queue number (M1-Q-000001) and gets its real number when booked.
 * The PC books entries when it is next online, in the order they were made, and lists the outcome
 * (booked / failed) in the book document (older PC programs: books/{book}/results/{number}).
 * Until then the entry is shown here as waiting.
 * A new vendor/customer/item made on the phone can be used at once: its id is "p-<number>", which
 * the PC swaps for the real id when it books the entries that use it.
 */
import { ApiError } from '$lib/api/client';
import { CREDIT_TERMS, UNITS } from '$lib/utilities/format';
import { calculate, fmt, roundDiv, scaled, type DiscountType, type Totals } from './calc';
import { currentBookCache as currentBook, cachedPage, type Book, cloudLink, currentToken, firestore, firestoreBase, loadBook, offlineMode } from './cloud';
import { addToOutbox, outbox } from './lan';

export type Kind = 'sale' | 'receipt' | 'purchase' | 'payment' | 'expense' | 'journal' | 'contra' | 'customer' | 'vendor' | 'product';

/** The API list each kind belongs to (and its detail pages: list + id). */
export const KIND_PATH: Record<Kind, string> = {
	sale: 'sales/', receipt: 'customer-receipts/', purchase: 'purchases/', payment: 'vendor-payments/', expense: 'expenses/',
	journal: 'journal/vouchers/', contra: 'cash-bank/contras/', customer: 'customers/', vendor: 'vendors/', product: 'products/'
};

export interface Pending {
	number: string;
	kind: Kind;
	created: string;
	status: 'waiting' | 'booked' | 'failed';
	message: string;
	realId: number;
	doc: any; // detail, shaped like the PC's answer
	row: any; // list row
}

// ---------------------------------------------------------------- the phone's waiting list

function key(): string {
	return `ml-pending-${cloudLink()?.book ?? ''}`;
}

export function pendingList(): Pending[] {
	try {
		return JSON.parse(localStorage.getItem(key()) ?? '[]') as Pending[];
	} catch {
		return [];
	}
}

function savePending(list: Pending[]) {
	try {
		localStorage.setItem(key(), JSON.stringify(list));
	} catch {
		// Storage full or blocked: the bill is safe in Firebase anyway.
	}
}

export function pendingById(id: string): Pending | undefined {
	return pendingList().find((p) => `p-${p.number}` === id);
}

let lastCheck = 0;
let lastOldCheck = 0;

/**
 * Ask Firebase what happened to bills still waiting (at most every 20 seconds). The PC lists the
 * outcomes in the book document, so this is one read however many entries wait. Every read counts
 * against the free plan's daily limit, shared by all phones and the PC.
 */
export async function refreshPending(force = false, fresh?: Book | null): Promise<Pending[]> {
	const list = pendingList();
	const link = cloudLink();
	if (!link || (!force && Date.now() - lastCheck < 20_000)) return list;
	const open = list.filter((x) => x.status !== 'booked');
	if (open.length === 0) return dropOld(list, false);
	lastCheck = Date.now();
	let changed = false;
	const set = (p: Pending, status: 'booked' | 'failed', message: string, id: number) => {
		if (p.status === status && p.message === message && p.realId === id) return;
		p.status = status;
		p.message = message;
		p.realId = id;
		p.doc.pending_status = status;
		p.row.pending_status = status;
		changed = true;
	};
	const b = fresh !== undefined ? fresh : await loadBook(true).catch(() => null);
	if (b?.results) {
		for (const p of open) {
			const r = b.results[p.number];
			if (r) set(p, r.status, r.message, r.id);
		}
	} else if (b && Date.now() - lastOldCheck > 300_000) {
		// Older PC program: one read per entry, so only every five minutes.
		lastOldCheck = Date.now();
		for (const p of open) {
			const f = await firestore(`books/${link.book}/results/${p.number}`).catch(() => null);
			if (f) set(p, f.status?.stringValue === 'booked' ? 'booked' : 'failed', f.message?.stringValue ?? '', Number(f.id?.integerValue ?? 0));
		}
	}
	return dropOld(list, changed);
}

function dropOld(list: Pending[], changed: boolean): Pending[] {
	// Booked bills are in the online copy itself after the next upload; keep them a day for reference.
	const kept = list.filter((p) => p.status !== 'booked' || Date.now() - new Date(p.created).getTime() < 86_400_000);
	if (changed || kept.length !== list.length) savePending(kept);
	return kept;
}

// ---------------------------------------------------------------- numbering

async function nextNumber(kind: Kind, body: any): Promise<string> {
	const b = await loadBook(true);
	const link = cloudLink();
	if (!b || !link) throw new ApiError(401, 'NOT_LINKED', 'This phone is not linked.');
	if (!b.entry) throw new ApiError(403, 'PHONE_ENTRY_OFF', 'Entries on phones are switched off on the computer.');
	if (!b.prefix) throw new ApiError(403, 'NO_SERIES', 'Link this phone again on the shop Wi-Fi to get its own bill numbers.');
	const tag = kind === 'sale' ? '' : kind === 'receipt' ? 'R-' : 'Q-';
	const counter = `ml-next-${link.book}-${kind === 'sale' || kind === 'receipt' ? kind : 'queue'}`;
	let n = Math.max(Number(localStorage.getItem(counter) ?? 0), kind === 'sale' ? b.nextSale : kind === 'receipt' ? b.nextReceipt : b.nextQueue);
	if (offlineMode) {
		// Tablet copy: the entry waits on the tablet until the next sync with the computer.
		const used = new Set([...outbox().map((e) => e.number), ...pendingList().map((p) => p.number)]);
		let number = `${b.prefix}-${tag}${String(n).padStart(6, '0')}`;
		while (used.has(number)) number = `${b.prefix}-${tag}${String(++n).padStart(6, '0')}`;
		addToOutbox({ number, kind, body: JSON.stringify(body), created: new Date().toISOString() });
		localStorage.setItem(counter, String(n + 1));
		return number;
	}
	for (let tries = 0; tries < 50; tries++, n++) {
		const number = `${b.prefix}-${tag}${String(n).padStart(6, '0')}`;
		const r = await fetch(`${firestoreBase()}/books/${link.book}/outbox?documentId=${number}`, {
			method: 'POST',
			headers: { Authorization: `Bearer ${await currentToken()}`, 'Content-Type': 'application/json' },
			body: JSON.stringify({
				fields: {
					uid: { stringValue: link.uid },
					kind: { stringValue: kind },
					body: { stringValue: JSON.stringify(body) },
					device: { stringValue: navigator.userAgent.slice(0, 120) },
					created: { timestampValue: new Date().toISOString() }
				}
			})
		}).catch(() => null);
		if (!r) throw new ApiError(0, 'NETWORK_ERROR', 'No internet connection. Nothing was saved.');
		if (r.status === 409) continue; // number already used: take the next one
		if (r.status === 403) throw new ApiError(403, 'PERMISSION_DENIED', 'You are not allowed to do this from a phone.');
		if (!r.ok) throw new ApiError(r.status, 'CLOUD_ERROR', `Could not save (${r.status}). Try again.`);
		localStorage.setItem(counter, String(n + 1));
		return number;
	}
	throw new ApiError(409, 'NO_NUMBER', 'Could not find a free number. Open the books on the shop Wi-Fi.');
}

// ---------------------------------------------------------------- data from the online copy

/** Rows the list in the online copy has, plus (for customers, vendors, items) the ones made on this phone. */
async function rows(path: string): Promise<any[]> {
	const page = await cachedPage(path).catch(() => null);
	return mergePending(path, page?.results ?? []);
}

/** Entries made on this phone that are not in the online copy yet, first in their list. */
export function mergePending(path: string, results: any[]): any[] {
	const kind = (Object.keys(KIND_PATH) as Kind[]).find((k) => KIND_PATH[k] === path);
	if (!kind) return results;
	const ids = new Set(results.map((r) => r.id));
	const numbers = new Set(results.map((r) => r.invoice_number ?? r.number));
	const extra = pendingList()
		.filter((p) => p.kind === kind && !numbers.has(p.number) && !(p.status === 'booked' && ids.has(p.realId)))
		.map((p) => ({ ...p.row, pending_status: p.status }));
	return [...extra, ...results];
}

const same = (a: unknown, b: unknown) => a !== undefined && a !== null && a !== '' && String(a) === String(b);

function can(perm: string): boolean {
	return (currentBook()?.me?.permissions ?? []).includes(perm);
}

function need(perm: string) {
	if (!can(perm)) throw new ApiError(403, 'PERMISSION_DENIED', 'You do not have permission to perform this action.');
}

function required(field: string, value: unknown) {
	if (value === undefined || value === null || value === '') throw new ApiError(400, 'VALIDATION_ERROR', `${field}: This field is required.`, { [field]: ['This field is required.'] });
}

const money = (v: bigint) => fmt(v, 2);
const today = () => new Date(Date.now() - new Date().getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
const me = () => currentBook()?.me?.username ?? '';

/** Keep the entry on this phone's waiting list and give the screen its answer. */
function keep(kind: Kind, number: string, doc: any, row: any, message: string) {
	savePending([{ number, kind, created: new Date().toISOString(), status: 'waiting', message: '', realId: 0, doc, row }, ...pendingList()]);
	return { data: doc, message };
}

const WAIT = offlineMode
	? 'It is sent to the computer at the next sync (shop Wi-Fi).'
	: 'It is booked when the computer is next online.';

// ---------------------------------------------------------------- sales and purchases

interface TradeBody {
	party?: number | string;
	date: string;
	due_date?: string;
	vendor_bill_number?: string;
	discount_type?: string | null;
	discount_value?: string;
	claim_amount?: string;
	notes?: string;
	items: { product: number | string; quantity: string; unit_price: string | null; discount_type: string | null; discount_value: string }[];
	payment?: { pay_in_full?: boolean; amount?: string; account?: number; reference_number?: string };
}

type Trade = 'sale' | 'purchase';

const dtype = (v: string | null | undefined): DiscountType => (v === 'PERCENTAGE' || v === 'FIXED' ? v : null);

async function tradeTotals(kind: Trade, body: TradeBody): Promise<{ totals: Totals; products: any[] }> {
	if (!body.items?.length) throw new ApiError(400, 'VALIDATION_ERROR', 'Items: Add at least one item.', { items: ['Add at least one item.'] });
	const all = await rows('products/');
	const products = body.items.map((i) => {
		const p = all.find((x) => same(x.id, i.product));
		if (!p) throw new ApiError(400, 'PRODUCT_NOT_FOUND', 'An item on this bill is not in the online copy.');
		if (!p.is_active) throw new ApiError(400, 'PRODUCT_INACTIVE', `${p.name} is inactive.`);
		return p;
	});
	const totals = calculate(
		body.items.map((i, n) => ({
			quantity: i.quantity,
			unitPrice: i.unit_price ?? (kind === 'sale' ? products[n].selling_price : products[n].purchase_price),
			taxRate: products[n].tax_rate,
			discountType: dtype(i.discount_type),
			discountValue: i.discount_value ?? '0'
		})),
		dtype(body.discount_type),
		body.discount_value ?? '0',
		kind === 'purchase' ? (body.claim_amount ?? '0') : '0'
	);
	return { totals, products };
}

/** POST sales/calculate/ or purchases/calculate/ on the phone. */
export async function calculateTrade(kind: Trade, body: TradeBody) {
	const { totals: t, products } = await tradeTotals(kind, body);
	return {
		subtotal: money(t.subtotal),
		item_discount_total: money(t.itemDiscounts),
		net_subtotal: money(t.netSubtotal),
		discount_type: t.discountType,
		discount_value: money(t.discountValue / 10_000n),
		discount_amount: money(t.discount),
		total_discount: money(t.totalDiscount),
		claim_amount: money(t.claim),
		taxable_amount: money(t.taxable),
		tax_amount: money(t.tax),
		total_amount: money(t.total),
		lines: t.lines.map((l, i) => ({
			quantity: fmt(l.quantity, 3),
			unit_price: money(l.unitPrice),
			gross_amount: money(l.gross),
			discount_type: l.discountType,
			discount_value: money(l.discountValue / 10_000n),
			discount_amount: money(l.discount),
			net_amount: money(l.net),
			invoice_discount_share: money(l.share),
			claim_share: money(l.claimShare),
			taxable_amount: money(l.taxable),
			tax_rate: fmt(l.taxRate, 2),
			tax_amount: money(l.tax),
			total: money(l.total),
			product: products[i].id,
			product_name: products[i].name,
			sku_code: products[i].sku_code,
			unit: products[i].unit_display,
			available_stock: products[i].current_stock
		}))
	};
}

/** Stock of an item as of the last upload, with what this phone bought or sold that is not booked yet. */
function stockOnPhone(p: any): bigint {
	let qty = scaled(p.current_stock ?? '0', 3);
	for (const w of pendingList().filter((x) => (x.kind === 'sale' || x.kind === 'purchase') && x.status !== 'booked'))
		for (const i of w.doc.items ?? [])
			if (same(i.product, p.id)) qty += (w.kind === 'purchase' ? 1n : -1n) * scaled(i.quantity, 3);
	return qty;
}

/** POST sales/ or purchases/ on the phone: a bill that waits for the computer. */
export async function createTrade(kind: Trade, body: TradeBody) {
	const isSale = kind === 'sale';
	need(isSale ? 'sales.create' : 'purchases.create');
	required('party', body.party);
	const parties = await rows(isSale ? 'customers/' : 'vendors/');
	const party = parties.find((c) => same(c.id, body.party));
	if (!party) throw new ApiError(400, 'PARTY_NOT_FOUND', `${isSale ? 'Customer' : 'Vendor'} not found in the online copy.`);
	if (!party.is_active) throw new ApiError(400, 'PARTY_INACTIVE', `${party.name} is inactive.`);
	const { totals: t, products } = await tradeTotals(kind, body);

	if (isSale)
		for (const p of products) {
			const wanted = body.items.filter((i) => same(i.product, p.id)).reduce((a, i) => a + scaled(i.quantity, 3), 0n);
			const available = stockOnPhone(p);
			if (wanted > available)
				throw new ApiError(409, 'INSUFFICIENT_STOCK', `Insufficient stock for ${p.name}. Available: ${fmt(available, 3).replace(/\.?0+$/, '')} ${p.unit_display}, requested: ${fmt(wanted, 3).replace(/\.?0+$/, '')} ${p.unit_display}.`, { product_id: p.id });
		}
	else {
		// Same vendor bill number twice is refused on the PC too; catch it here while the bill is in hand.
		const vb = (body.vendor_bill_number ?? '').trim().toLowerCase().replace(/\s+/g, '');
		if (vb) {
			const bills = await rows('purchases/');
			const dup = bills.find((b) => same(b.vendor, party.id) && b.status === 'ACTIVE' && String(b.vendor_bill_number ?? '').trim().toLowerCase().replace(/\s+/g, '') === vb);
			if (dup) throw new ApiError(400, 'VALIDATION_ERROR', `Vendor bill no.: ${body.vendor_bill_number} is already entered as ${dup.bill_number}.`, { vendor_bill_number: [`Already entered as ${dup.bill_number}.`] });
		}
	}

	let paid = 0n;
	if (body.payment?.pay_in_full) paid = t.total;
	else if (body.payment?.amount) {
		paid = scaled(body.payment.amount, 2);
		if (paid <= 0n) throw new ApiError(400, 'VALIDATION_ERROR', 'Amount: Enter the amount paid.', { amount: ['Enter the amount paid.'] });
		if (paid > t.total) throw new ApiError(400, 'OVERPAYMENT', `The amount paid cannot exceed the ${isSale ? 'invoice' : 'bill'} total (${money(t.total)}).`);
	}
	const date = body.date || today();
	const due = body.due_date || new Date(new Date(date).getTime() + Number(party.credit_days ?? 0) * 86_400_000).toISOString().slice(0, 10);

	const number = await nextNumber(kind, body);
	const status = paid === 0n ? 'UNPAID' : paid >= t.total ? 'PAID' : 'PARTIAL';
	const row = {
		id: `p-${number}`, date, due_date: due,
		...(isSale
			? { invoice_number: number, customer: party.id, customer_name: party.name }
			: { bill_number: number, vendor_bill_number: body.vendor_bill_number ?? '', vendor: party.id, vendor_name: party.name, claim_amount: money(t.claim) }),
		subtotal: money(t.subtotal), item_discount_total: money(t.itemDiscounts), discount_type: t.discountType,
		discount_value: money(t.discountValue / 10_000n), discount_amount: money(t.discount), total_discount: money(t.totalDiscount),
		taxable_amount: money(t.taxable), tax_amount: money(t.tax), total_amount: money(t.total), amount_paid: money(paid),
		balance_due: money(t.total - paid), payment_status: status, status: 'ACTIVE', item_count: t.lines.length,
		total_quantity: fmt(t.lines.reduce((a, l) => a + l.quantity, 0n), 3), created_at: new Date().toISOString(),
		pending_status: 'waiting'
	};
	const doc = {
		...row,
		items: t.lines.map((l, i) => ({
			id: i + 1, product: products[i].id, product_name: products[i].name, sku_code: products[i].sku_code, unit: products[i].unit_display,
			quantity: fmt(l.quantity, 3), unit_price: money(l.unitPrice), gross_amount: money(l.gross), discount_type: l.discountType,
			discount_value: money(l.discountValue / 10_000n), discount_amount: money(l.discount), invoice_discount_share: money(l.share),
			claim_share: money(l.claimShare), taxable_amount: money(l.taxable), tax_rate: fmt(l.taxRate, 2), tax_amount: money(l.tax), total_price: money(l.total)
		})),
		...(isSale
			? { customer_pan_vat_no: party.pan_vat_no, customer_address: party.address, customer_phone: party.phone }
			: { vendor_pan_vat_no: party.pan_vat_no, vendor_address: party.address, vendor_phone: party.phone }),
		notes: body.notes ?? '', created_by_name: me(), allocations: [], warnings: []
	};
	const shown = isSale ? number : body.vendor_bill_number || number;
	return keep(kind, number, doc, row, isSale ? `Invoice ${number} saved on this phone. ${WAIT}` : `Purchase ${shown} saved on this phone. ${WAIT}`);
}

// ---------------------------------------------------------------- receipts and vendor payments

interface MoneyBody {
	party?: number | string;
	date: string;
	amount: string;
	account?: number;
	reference_number?: string;
	notes?: string;
	allocations?: { document: number | string; amount: string }[];
	auto_allocate?: boolean;
}

type Side = 'receipt' | 'payment';

/** GET customer-receipts/open-documents/ or vendor-payments/open-documents/ from the online copy. */
export async function openDocuments(side: Side, party: number | string) {
	const isReceipt = side === 'receipt';
	const docs = await rows(isReceipt ? 'sales/' : 'purchases/');
	const now = Date.now();
	return docs
		.filter((s) => same(isReceipt ? s.customer : s.vendor, party) && s.status === 'ACTIVE' && Number(s.balance_due) > 0 && !String(s.id).startsWith('p-'))
		.sort((a, b) => String(a.date).localeCompare(String(b.date)))
		.map((s) => ({
			id: s.id, number: isReceipt ? s.invoice_number : s.vendor_bill_number || s.bill_number, date: s.date, due_date: s.due_date, total_amount: s.total_amount,
			amount_paid: s.amount_paid, balance_due: s.balance_due, payment_status: s.payment_status,
			days_overdue: Math.max(0, Math.floor((now - new Date(s.due_date).getTime()) / 86_400_000))
		}));
}

/** Kept for the sale screens (receipts). */
export const openInvoices = (party: number) => openDocuments('receipt', party);

async function moneyAccount(id: unknown) {
	const accounts = await rows('cash-bank/accounts/');
	return accounts.find((a) => same(a.id, id)) ?? accounts.find((a) => a.kind === 'CASH') ?? accounts[0];
}

export async function createMoney(side: Side, body: MoneyBody) {
	const isReceipt = side === 'receipt';
	need(isReceipt ? 'receipts.create' : 'payments.create');
	required('party', body.party);
	const party = (await rows(isReceipt ? 'customers/' : 'vendors/')).find((c) => same(c.id, body.party));
	if (!party) throw new ApiError(400, 'PARTY_NOT_FOUND', `${isReceipt ? 'Customer' : 'Vendor'} not found in the online copy.`);
	const amount = scaled(body.amount, 2);
	if (amount < 1n) throw new ApiError(400, 'VALIDATION_ERROR', 'Amount: Ensure this value is greater than or equal to 0.01.', { amount: ['Ensure this value is greater than or equal to 0.01.'] });
	const open = await openDocuments(side, party.id);
	const allocations = (body.allocations ?? []).map((a) => {
		const inv = open.find((o) => same(o.id, a.document));
		if (!inv) throw new ApiError(400, 'INVALID_ALLOCATION', `A ${isReceipt ? 'invoice' : 'bill'} in this ${isReceipt ? 'receipt' : 'payment'} is not open any more.`);
		const amt = scaled(a.amount, 2);
		if (amt > scaled(inv.balance_due, 2)) throw new ApiError(400, 'INVALID_ALLOCATION', `${inv.number}: more than its balance due (${inv.balance_due}).`);
		return { inv, amt };
	});
	const allocated = allocations.reduce((a, x) => a + x.amt, 0n);
	if (allocated > amount) throw new ApiError(400, 'INVALID_ALLOCATION', `The allocations are more than the amount ${isReceipt ? 'received' : 'paid'}.`);
	const account = await moneyAccount(body.account);

	const number = await nextNumber(side, body);
	const row = {
		id: `p-${number}`, number, [isReceipt ? 'receipt_number' : 'payment_number']: number, party: party.id, party_name: party.name, date: body.date || today(),
		amount: money(amount), allocated_amount: money(allocated), unallocated_amount: money(amount - allocated),
		payment_method: account?.kind ?? 'CASH', payment_method_display: account?.name ?? 'Cash', account: account?.id ?? null,
		account_name: account?.name ?? '', reference_number: body.reference_number ?? '', notes: body.notes ?? '', status: 'ACTIVE',
		created_at: new Date().toISOString(), created_by_name: me(), pending_status: 'waiting'
	};
	const doc = {
		...row, party_pan_vat_no: party.pan_vat_no, party_address: party.address,
		allocations: allocations.map((a, i) => ({
			id: i + 1, document_id: a.inv.id, document_number: a.inv.number, document_date: a.inv.date, document_total: a.inv.total_amount,
			amount: money(a.amt), date: row.date, is_active: true
		}))
	};
	const note = body.auto_allocate && !allocations.length ? ` It is matched to open ${isReceipt ? 'invoices' : 'bills'} when booked.` : '';
	return keep(side, number, doc, row, `${isReceipt ? 'Receipt' : 'Payment'} ${number} saved on this phone. ${WAIT}${note}`);
}

// ---------------------------------------------------------------- expenses

/** POST expenses/calculate/ on the phone (same rule as ExpenseService.Calculate). */
export function calculateExpense(body: { amount: string; tax_rate?: string }) {
	const amount = scaled(body.amount, 2);
	if (amount < 1n) throw new ApiError(400, 'VALIDATION_ERROR', 'Amount: Ensure this value is greater than or equal to 0.01.', { amount: ['Ensure this value is greater than or equal to 0.01.'] });
	const rate = scaled(body.tax_rate || '0', 2);
	if (rate < 0n || rate > 10_000n) throw new ApiError(400, 'VALIDATION_ERROR', 'Tax rate: Ensure this value is less than or equal to 100.', { tax_rate: ['Ensure this value is less than or equal to 100.'] });
	const tax = roundDiv(amount * rate, 10_000n);
	return { amount: money(amount), tax_rate: fmt(rate, 2), tax_amount: money(tax), total_amount: money(amount + tax) };
}

export async function createExpense(body: any) {
	need('expenses.create');
	required('date', body.date);
	required('category', body.category);
	const t = calculateExpense(body);
	const category = (await rows('expense-categories/')).find((c) => same(c.id, body.category));
	if (!category) throw new ApiError(400, 'VALIDATION_ERROR', 'Category: Not found in the online copy.', { category: ['Not found in the online copy.'] });
	const vendor = body.vendor ? (await rows('vendors/')).find((v) => same(v.id, body.vendor)) : null;
	if (body.vendor && !vendor) throw new ApiError(400, 'PARTY_NOT_FOUND', 'Vendor not found in the online copy.');
	const account = await moneyAccount(body.account);
	const number = await nextNumber('expense', body);
	const paidTo = vendor?.name ?? body.payee ?? '';
	const row = {
		id: `p-${number}`, expense_number: number, date: body.date, category: category.id, category_name: category.name,
		vendor: vendor?.id ?? null, vendor_name: vendor?.name ?? null, payee: body.payee ?? '', paid_to: paidTo, description: body.description ?? '',
		amount: t.amount, tax_rate: t.tax_rate, tax_amount: t.tax_amount, total_amount: t.total_amount,
		payment_method: account?.kind ?? 'CASH', payment_method_display: account?.name ?? 'Cash', account: account?.id ?? null, account_name: account?.name ?? '',
		reference_number: body.reference_number ?? '', status: 'ACTIVE', created_at: new Date().toISOString(), pending_status: 'waiting'
	};
	const doc = {
		...row, notes: body.notes ?? '', created_by_name: me(),
		summary: summary('Expense', number, [
			['Date', body.date], ['Category', category.name], ['Paid to', paidTo], ['Description', body.description], ['Amount', t.amount],
			[`Tax (${t.tax_rate}%)`, t.tax_amount], ['Total', t.total_amount], ['Paid from', account?.name], ['Reference', body.reference_number], ['Notes', body.notes]
		])
	};
	return keep('expense', number, doc, row, `Expense saved on this phone. ${WAIT}`);
}

// ---------------------------------------------------------------- journal vouchers

/** GET journal/vouchers/accounts/ from the lists in the online copy (ledgers, cash/bank, parties, expense categories). */
export async function journalAccounts(search: string) {
	const [ledgers, cash, customers, vendors, categories] = await Promise.all(
		['journal/ledgers/', 'cash-bank/accounts/', 'customers/', 'vendors/', 'expense-categories/'].map((p) => rows(p))
	);
	const q = search.trim().toLowerCase();
	const pick = (list: any[]) => list.filter((r) => r.is_active !== false && (!q || String(r.name).toLowerCase().includes(q))).sort((a, b) => String(a.name).localeCompare(String(b.name))).slice(0, 20);
	return [
		...pick(ledgers).map((r) => ({ key: `ledger:${r.id}`, name: r.name, group: r.group_display ?? r.group_label ?? r.group ?? 'Ledger' })),
		...pick(cash).map((r) => ({ key: `cash:${r.id}`, name: r.name, group: `Cash/Bank · ${r.kind_display ?? r.kind ?? ''}` })),
		...pick(customers).map((r) => ({ key: `party:${r.id}`, name: r.name, group: 'Customer' })),
		...pick(vendors).map((r) => ({ key: `party:${r.id}`, name: r.name, group: 'Vendor' })),
		...pick(categories).map((r) => ({ key: `expense:${r.id}`, name: r.name, group: 'Expense category' }))
	];
}

export async function createJournal(body: any) {
	need('journal.create');
	required('date', body.date);
	const lines = (body.lines ?? []) as { account: string; debit: string; credit: string; narration?: string }[];
	if (lines.length < 2) throw new ApiError(400, 'VALIDATION_ERROR', 'A voucher needs at least two lines.');
	const all = await journalAccounts('');
	let dr = 0n;
	let cr = 0n;
	const shown = lines.map((l, i) => {
		if (!l.account) throw new ApiError(400, 'ACCOUNT_REQUIRED', 'Choose an account for every line.');
		const d = scaled(l.debit || '0', 2);
		const c = scaled(l.credit || '0', 2);
		if (d < 0n || c < 0n || (d > 0n) === (c > 0n)) throw new ApiError(400, 'VALIDATION_ERROR', `Line ${i + 1}: enter either a debit or a credit.`);
		dr += d;
		cr += c;
		const acc = all.find((a) => a.key === l.account);
		return { line_no: i + 1, account: acc ?? { key: l.account, name: l.account, group: '' }, debit: money(d), credit: money(c), narration: l.narration ?? '' };
	});
	if (dr !== cr) throw new ApiError(400, 'UNBALANCED', `Debit (${money(dr)}) and credit (${money(cr)}) must be equal.`);
	const number = await nextNumber('journal', body);
	const row = {
		id: `p-${number}`, voucher_number: number, date: body.date, narration: body.narration ?? '', total_amount: money(dr), status: 'ACTIVE',
		cancelled_at: null, cancel_reason: '', created_at: new Date().toISOString(), created_by_name: me(), cancelled_by_name: null, pending_status: 'waiting'
	};
	const doc = {
		...row, lines: shown,
		summary: summary('Journal voucher', number, [['Date', body.date], ['Narration', body.narration], ['Total', money(dr)]], {
			head: ['Account', 'Debit', 'Credit'],
			rows: shown.map((l) => [l.account.name, Number(l.debit) ? l.debit : '', Number(l.credit) ? l.credit : ''])
		})
	};
	return keep('journal', number, doc, row, `Journal voucher saved on this phone. ${WAIT}`);
}

// ---------------------------------------------------------------- contras

export async function createContra(body: any) {
	need('contra.create');
	required('date', body.date);
	required('from_account', body.from_account);
	required('to_account', body.to_account);
	if (same(body.from_account, body.to_account)) throw new ApiError(400, 'VALIDATION_ERROR', 'To: Choose a different account.', { to_account: ['Choose a different account.'] });
	const amount = scaled(body.amount, 2);
	if (amount < 1n) throw new ApiError(400, 'VALIDATION_ERROR', 'Amount: Ensure this value is greater than or equal to 0.01.', { amount: ['Ensure this value is greater than or equal to 0.01.'] });
	const accounts = await rows('cash-bank/accounts/');
	const from = accounts.find((a) => same(a.id, body.from_account));
	const to = accounts.find((a) => same(a.id, body.to_account));
	if (!from || !to) throw new ApiError(400, 'VALIDATION_ERROR', 'Account not found in the online copy.');
	const number = await nextNumber('contra', body);
	const row = {
		id: `p-${number}`, contra_number: number, date: body.date, from_account: from.id, from_account_name: from.name, to_account: to.id,
		to_account_name: to.name, amount: money(amount), reference_number: body.reference_number ?? '', notes: body.notes ?? '', status: 'ACTIVE',
		cancelled_at: null, cancel_reason: '', created_at: new Date().toISOString(), created_by_name: me(), cancelled_by_name: null, pending_status: 'waiting'
	};
	const doc = {
		...row,
		summary: summary('Contra', number, [['Date', body.date], ['From', from.name], ['To', to.name], ['Amount', money(amount)], ['Reference', body.reference_number], ['Notes', body.notes]])
	};
	return keep('contra', number, doc, row, `Contra saved on this phone. ${WAIT}`);
}

// ---------------------------------------------------------------- new customers, vendors and items

export async function createParty(type: 'customer' | 'vendor', body: any) {
	need('parties.create');
	const name = String(body.name ?? '').trim();
	required('name', name);
	const list = await rows(type === 'customer' ? 'customers/' : 'vendors/');
	if (list.some((p) => String(p.name).trim().toLowerCase() === name.toLowerCase()))
		throw new ApiError(400, 'VALIDATION_ERROR', `Name: ${name} already exists.`, { name: [`${name} already exists.`] });
	const number = await nextNumber(type, body);
	const terms = Object.fromEntries(CREDIT_TERMS.map((o) => [o.value, o.label])) as Record<string, string>;
	const row = {
		id: `p-${number}`, type: type.toUpperCase(), type_display: type === 'customer' ? 'Customer' : 'Vendor', name,
		pan_vat_no: body.pan_vat_no ?? '', phone: body.phone ?? '', email: body.email ?? '', address: body.address ?? '',
		credit_terms: body.credit_terms ?? 'DAYS_30', credit_terms_display: terms[body.credit_terms] ?? body.credit_terms ?? '', credit_days: Number(body.credit_days ?? 0),
		credit_limit: money(scaled(body.credit_limit ?? '0', 2)), opening_balance: money(scaled(body.opening_balance ?? '0', 2)), opening_side: body.opening_side ?? 'DR',
		notes: body.notes ?? '', is_active: true, created_at: new Date().toISOString(), updated_at: new Date().toISOString(), pending_status: 'waiting'
	};
	const doc = {
		...row,
		summary: summary(type === 'customer' ? 'New customer' : 'New vendor', number, [
			['Name', name], ['PAN/VAT', body.pan_vat_no], ['Phone', body.phone], ['Email', body.email], ['Address', body.address],
			['Credit terms', row.credit_terms_display], ['Opening balance', Number(row.opening_balance) ? `${row.opening_balance} ${row.opening_side}` : ''], ['Notes', body.notes]
		])
	};
	return keep(type, number, doc, row, `${name} saved on this phone. It can be used in entries now; ${WAIT.charAt(0).toLowerCase() + WAIT.slice(1)}`);
}

export async function createProduct(body: any) {
	need('products.manage');
	const name = String(body.name ?? '').trim();
	required('name', name);
	const list = await rows('products/');
	const sku = String(body.sku_code ?? '').trim();
	if (sku && list.some((p) => String(p.sku_code).toLowerCase() === sku.toLowerCase()))
		throw new ApiError(400, 'VALIDATION_ERROR', `Item code: ${sku} already exists.`, { sku_code: [`${sku} already exists.`] });
	const number = await nextNumber('product', body);
	const units = Object.fromEntries(UNITS.map((o) => [o.value, o.label])) as Record<string, string>;
	const opening = fmt(scaled(body.opening_stock ?? '0', 3), 3);
	const row = {
		id: `p-${number}`, name, sku_code: sku || '(on booking)', unit: body.unit ?? 'PCS', unit_display: units[body.unit] ?? body.unit ?? 'Pcs',
		description: body.description ?? '', hs_code: body.hs_code ?? '', opening_stock: opening, opening_rate: money(scaled(body.opening_rate ?? '0', 2)),
		reorder_level: fmt(scaled(body.reorder_level ?? '0', 3), 3), purchase_price: money(scaled(body.purchase_price ?? '0', 2)),
		selling_price: money(scaled(body.selling_price ?? '0', 2)), tax_rate: fmt(scaled(body.tax_rate ?? '0', 2), 2),
		sale_discount_type: body.sale_discount_type || null, sale_discount_value: money(scaled(body.sale_discount_value ?? '0', 2)),
		purchase_discount_type: body.purchase_discount_type || null, purchase_discount_value: money(scaled(body.purchase_discount_value ?? '0', 2)),
		is_active: true, current_stock: opening, created_at: new Date().toISOString(), updated_at: new Date().toISOString(), pending_status: 'waiting'
	};
	const doc = {
		...row,
		summary: summary('New item', number, [
			['Name', name], ['Item code', sku || 'Given when booked'], ['Unit', row.unit_display], ['Purchase price', row.purchase_price],
			['Selling price', row.selling_price], ['VAT rate', `${row.tax_rate}%`], ['Opening stock', Number(opening) ? opening : '']
		])
	};
	return keep('product', number, doc, row, `${name} saved on this phone. It can be used in entries now; ${WAIT.charAt(0).toLowerCase() + WAIT.slice(1)}`);
}

// ---------------------------------------------------------------- shown on the waiting-entry page

export interface Summary {
	title: string;
	number: string;
	fields: [string, string][];
	table?: { head: string[]; rows: string[][] };
}

function summary(title: string, number: string, fields: [string, unknown][], table?: Summary['table']): Summary {
	return { title, number, fields: fields.filter(([, v]) => v !== undefined && v !== null && v !== '').map(([k, v]) => [k, String(v)]), table };
}
