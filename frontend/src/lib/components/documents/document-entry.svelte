<script lang="ts">
	import { docNumber } from '$lib/utilities/doc-number';
	import { goto } from '$app/navigation';
	import { page } from '$app/state';
	import { Plus, Trash2, Save, Printer, FileDown, TriangleAlert } from '@lucide/svelte';
	import { api, ApiError, fieldErrors } from '$lib/api/client';
	import { auth } from '$lib/stores/auth.svelte';
	import { toast } from '$lib/stores/toast.svelte';
	import { debounce } from '$lib/utilities/debounce';
	import { money, qty as fmtQty, today, addDays, date as fmtDate } from '$lib/utilities/format';
	import AccountSelect from '$lib/components/cashbank/account-select.svelte';
	import type { Paginated, Party, Product, Totals, TradeDoc } from '$lib/types';
	import PageHeader from '$lib/components/ui/page-header.svelte';
	import Card from '$lib/components/ui/card.svelte';
	import Button from '$lib/components/ui/button.svelte';
	import Input from '$lib/components/ui/input.svelte';
	import Select from '$lib/components/ui/select.svelte';
	import Textarea from '$lib/components/ui/textarea.svelte';
	import Field from '$lib/components/ui/field.svelte';
	import Combobox from '$lib/components/ui/combobox.svelte';
	import Spinner from '$lib/components/ui/spinner.svelte';
	import PartyPicker from '$lib/components/parties/party-picker.svelte';
	import ProductFormDialog from '$lib/components/products/product-form-dialog.svelte';
	import { phone } from '$lib/stores/viewport.svelte';
	import { useQueryClient } from '@tanstack/svelte-query';

	/**
	 * Sales invoice / purchase bill entry. The browser only collects inputs;
	 * every amount shown is calculated by Django (/calculate/ preview) and
	 * recalculated again on save. Nothing here is authoritative.
	 */
	let { kind, editId = null }: { kind: 'sale' | 'purchase'; editId?: number | null } = $props();
	// svelte-ignore state_referenced_locally
	const editing = editId !== null;

	const isSale = $derived(kind === 'sale');
	const apiPath = $derived(isSale ? 'sales' : 'purchases');
	const partyType = $derived(isSale ? 'CUSTOMER' : 'VENDOR');
	const canOverrideDue = $derived(auth.can('documents.override_due_date'));
	const queryClient = useQueryClient();

	interface Row {
		key: number;
		product: number | null;
		label: string;
		unit: string;
		stock: string | null;
		quantity: string;
		unit_price: string;
		discount_type: '' | 'PERCENTAGE' | 'FIXED';
		discount_value: string;
		/** Rupees off each unit, from the product's Fixed default; the line discount follows the quantity until edited. */
		per_unit_off: string;
		/** Line amount before VAT typed from the bill (after its discounts, with excise etc.); price and discount follow it. */
		amount_entry: string;
		/** Where the price came from when it was filled from an earlier bill, e.g. "Last bill SB-44, 2026-11-20". */
		price_note: string;
	}

	let nextKey = 1;
	const newRow = (): Row => ({ key: nextKey++, product: null, label: '', unit: '', stock: null, quantity: '1', unit_price: '', discount_type: '', discount_value: '', per_unit_off: '', amount_entry: '', price_note: '' });

	let partyId = $state<number | null>(null);
	let partyLabel = $state('');
	let creditDays = $state(0);
	let date = $state(today());
	let dueDate = $state(today());
	let dueTouched = $state(false);
	let vendorBillNumber = $state('');
	let rows = $state<Row[]>([newRow()]);
	let invDiscountType = $state<'' | 'PERCENTAGE' | 'FIXED'>('');
	let invDiscountValue = $state('');
	/** Purchases: claim from the supplier, taken off before VAT and counted as income. */
	let claimOpen = $state(false);
	let claimValue = $state('');
	let notes = $state('');
	let paymentStatus = $state<'UNPAID' | 'PAID' | 'PARTIAL'>('UNPAID');
	let paidAmount = $state('');
	let paymentAccount = $state<number | null>(null);
	let paymentRef = $state('');

	// Mass entry: after Save, clear the form for the next document instead of opening the saved one.
	// On by default for purchase bills; remembered per kind on this computer.
	let continueEntry = $state(readContinue());
	function readContinue(): boolean {
		try {
			const v = localStorage.getItem(`entry-continue-${kind}`);
			return v === null ? kind === 'purchase' : v === '1';
		} catch {
			return kind === 'purchase';
		}
	}
	function setContinue(v: boolean) {
		continueEntry = v;
		try {
			localStorage.setItem(`entry-continue-${kind}`, v ? '1' : '0');
		} catch {
			/* storage blocked: the choice lasts for this page only */
		}
	}
	let savedCount = $state(0);

	/** Ready for the next document: keeps the date and payment choice, clears everything else. */
	function resetForNext() {
		partyId = null;
		partyLabel = '';
		creditDays = 0;
		dueTouched = false;
		dueDate = date;
		vendorBillNumber = '';
		rows = [newRow()];
		invDiscountType = '';
		invDiscountValue = '';
		claimOpen = false;
		claimValue = '';
		notes = '';
		paidAmount = '';
		paymentRef = '';
		totals = null;
		previewError = '';
		errors = {};
		stockErrorProduct = null;
		setTimeout(() => document.getElementById('party')?.focus());
	}

	let totals = $state<Totals | null>(null);
	let previewError = $state('');
	let previewing = $state(false);
	let saving = $state(false);
	let errors = $state<Record<string, string>>({});
	let stockErrorProduct = $state<number | null>(null);

	// Editing a saved document: load it into the form. Its own quantities count as available stock again.
	let editNumber = $state('');
	/** Number shown in the title: the vendor's bill no. for a purchase when there is one. */
	let editShown = $state('');
	let editPaid = $state('0');
	let editLoaded = $state(!editing);
	let ownQty = $state<Record<number, number>>({});
	async function loadForEdit(id: number) {
		try {
			const d = await api.get<TradeDoc>(`${isSale ? 'sales' : 'purchases'}/${id}/`);
			if (d.status !== 'ACTIVE') {
				toast.error('✕ A cancelled document cannot be edited.');
				await goto(`/${isSale ? 'sales' : 'purchases'}/${id}`, { replaceState: true });
				return;
			}
			editNumber = (isSale ? d.invoice_number : d.bill_number) ?? '';
			editShown = docNumber(d);
			editPaid = d.amount_paid;
			partyId = (isSale ? d.customer : d.vendor) ?? null;
			partyLabel = (isSale ? d.customer_name : d.vendor_name) ?? '';
			date = d.date;
			dueDate = d.due_date;
			dueTouched = true;
			vendorBillNumber = d.vendor_bill_number ?? '';
			invDiscountType = d.discount_type ?? '';
			invDiscountValue = d.discount_type ? String(Number(d.discount_value)) : '';
			claimValue = Number(d.claim_amount ?? 0) > 0 ? String(Number(d.claim_amount)) : '';
			claimOpen = claimValue !== '';
			notes = d.notes ?? '';
			const own: Record<number, number> = {};
			rows = (d.items ?? []).map((l) => {
				own[l.product] = (own[l.product] ?? 0) + Number(l.quantity);
				return {
					...newRow(),
					product: l.product,
					label: `${l.product_name} (${l.sku_code})`,
					unit: l.unit,
					quantity: String(Number(l.quantity)),
					unit_price: (isSale ? l.unit_price : l.unit_cost) ?? '',
					discount_type: l.discount_type ?? '',
					discount_value: l.discount_type ? String(Number(l.discount_value)) : ''
				};
			});
			rows.push(newRow());
			ownQty = own;
			api.get<Party>(`${isSale ? 'customers' : 'vendors'}/${partyId}/`).then((p) => (creditDays = p.credit_days ?? 0)).catch(() => {});
			editLoaded = true;
			preview();
		} catch (err) {
			toast.error(`✕ ${err instanceof ApiError ? err.message : 'Could not open the document.'}`);
		}
	}
	// svelte-ignore state_referenced_locally
	if (editing) loadForEdit(editId!);

	/** Stock that can be used for a row: on an edit the document's own old quantity is given back first. */
	function usable(row: Row, stock: string | null | undefined): string | null {
		if (stock === null || stock === undefined) return null;
		return editing && isSale && row.product ? String(Number(stock) + (ownQty[row.product] ?? 0)) : stock;
	}

	// Preselect a party from ?party=
	$effect(() => {
		const pid = page.url.searchParams.get('party');
		if (pid && !partyId && !editing) {
			api.get<Party>(`${isSale ? 'customers' : 'vendors'}/${pid}/`).then(selectParty).catch(() => {});
		}
	});

	function selectParty(p: Party | null) {
		partyId = p?.id ?? null;
		partyLabel = p?.name ?? '';
		creditDays = p?.credit_days ?? 0;
		if (!dueTouched || !canOverrideDue) dueDate = addDays(date, creditDays);
		schedulePreview();
	}

	function onDateChange() {
		if (!dueTouched || !canOverrideDue) dueDate = addDays(date, creditDays);
		schedulePreview();
	}

	async function loadProducts(q: string) {
		const data = await api.get<Paginated<Product>>('products/', { search: q, is_active: 'true', page_size: 25 });
		return data.results;
	}

	function selectProduct(row: Row, p: Product | null) {
		if (!p) {
			row.product = null;
			row.stock = null;
		} else {
			row.product = p.id;
			row.unit = p.unit_display;
			row.stock = p.current_stock;
			row.unit_price = isSale ? p.selling_price : p.purchase_price;
			row.amount_entry = '';
			row.price_note = '';
			applyProductDiscount(row, p);
			if (!isSale) fillLastPrice(row, p.id);
			if (rows[rows.length - 1] === row) rows.push(newRow());
		}
		schedulePreview();
	}

	// A purchase line starts at the price paid on the latest bill for the item (this vendor's first).
	async function fillLastPrice(row: Row, productId: number) {
		const filled = row.unit_price;
		try {
			const last = await api.get<{ unit_price: string; document_number: string; date: string; same_party: boolean } | null>(
				'purchases/last-price/', { product: productId, ...(partyId ? { party: partyId } : {}) });
			// Only when the user has not changed the line meanwhile.
			if (!last || row.product !== productId || row.unit_price !== filled || row.amount_entry) return;
			row.unit_price = last.unit_price;
			row.price_note = `Last bill ${last.document_number}, ${fmtDate(last.date)}${last.same_party ? '' : ' (other vendor)'}`;
			schedulePreview();
		} catch {
			// No earlier price (or offline phone copy): keep the item's purchase price.
		}
	}

	// The product's own default discount for this side (sale or purchase) fills the line; the user can change it.
	function applyProductDiscount(row: Row, p: Product) {
		const type = isSale ? p.sale_discount_type : p.purchase_discount_type;
		const value = isSale ? p.sale_discount_value : p.purchase_discount_value;
		row.per_unit_off = '';
		if (!type || !Number(value)) {
			row.discount_type = '';
			row.discount_value = '';
		} else if (type === 'PERCENTAGE') {
			row.discount_type = 'PERCENTAGE';
			row.discount_value = String(Number(value));
		} else {
			row.discount_type = 'FIXED';
			row.per_unit_off = value;
			followQuantity(row);
		}
	}

	function followQuantity(row: Row) {
		if (row.per_unit_off) row.discount_value = ((Number(row.per_unit_off) || 0) * (Number(row.quantity) || 0)).toFixed(2);
	}

	function onQuantity(row: Row) {
		if (row.amount_entry !== '') fromAmount(row);
		else followQuantity(row);
		schedulePreview();
	}

	function onDiscountEdit(row: Row) {
		row.per_unit_off = '';
		row.amount_entry = '';
		schedulePreview();
	}

	function onPriceEdit(row: Row) {
		row.amount_entry = '';
		row.price_note = '';
		schedulePreview();
	}

	function onAmountEdit(row: Row, value: string) {
		row.amount_entry = value;
		row.price_note = '';
		fromAmount(row);
		schedulePreview();
	}

	/**
	 * Unit price from the amount typed for the line: price = amount / qty rounded up to the paisa,
	 * and the few paisa that rounding adds come off as a fixed line discount, so the line's amount
	 * is exactly what was typed. All in whole paisa / thousandths of a unit, as the server calculates.
	 */
	function fromAmount(row: Row) {
		const amount = Number(row.amount_entry);
		const q = Math.round((Number(row.quantity) || 0) * 1000);
		if (row.amount_entry === '' || !Number.isFinite(amount) || amount < 0 || q <= 0) return;
		const t = Math.round(amount * 100);
		const price = Math.floor((t * 1000 + q - 1) / q);
		const gross = Math.floor((q * price + 500) / 1000);
		row.unit_price = (price / 100).toFixed(2);
		row.per_unit_off = '';
		if (gross > t) {
			row.discount_type = 'FIXED';
			row.discount_value = ((gross - t) / 100).toFixed(2);
		} else {
			row.discount_type = '';
			row.discount_value = '';
		}
	}

	// "Create new item": make a product without leaving the entry, then put it in a row.
	const canCreateProduct = $derived(auth.can('products.manage'));
	let newItemOpen = $state(false);
	let newItemName = $state('');
	let newItemRow: Row | null = null;

	function createItem(row: Row | null, name = '') {
		newItemRow = row;
		newItemName = name;
		newItemOpen = true;
	}

	function onItemCreated(p: Product) {
		let row = newItemRow && rows.includes(newItemRow) ? newItemRow : rows.find((r) => !r.product);
		if (!row) {
			rows.push(newRow());
			row = rows[rows.length - 1];
		}
		row.label = `${p.name} (${p.sku_code})`;
		selectProduct(row, p);
	}

	function removeRow(i: number) {
		rows.splice(i, 1);
		if (!rows.length) rows.push(newRow());
		schedulePreview();
	}

	const validRows = $derived(rows.filter((r) => r.product && Number(r.quantity) > 0));

	function payload(): Record<string, unknown> {
		const body: Record<string, unknown> = {
			party: partyId,
			date,
			discount_type: invDiscountType || null,
			discount_value: invDiscountType ? invDiscountValue || '0' : '0',
			...(isSale ? {} : { claim_amount: claimOpen ? claimValue || '0' : '0' }),
			notes,
			items: validRows.map((r) => ({
				product: r.product,
				quantity: r.quantity,
				unit_price: r.unit_price === '' ? null : r.unit_price,
				discount_type: r.discount_type || null,
				discount_value: r.discount_type ? r.discount_value || '0' : '0'
			}))
		};
		if (dueDate) body.due_date = dueDate;
		if (!isSale) body.vendor_bill_number = vendorBillNumber;
		if (paymentStatus === 'PAID') body.payment = { pay_in_full: true, account: paymentAccount, reference_number: paymentRef };
		if (paymentStatus === 'PARTIAL') body.payment = { amount: paidAmount, account: paymentAccount, reference_number: paymentRef };
		return body;
	}

	async function preview() {
		if (!validRows.length) {
			totals = null;
			previewError = '';
			return;
		}
		previewing = true;
		try {
			const body = payload();
			delete body.payment;
			delete body.due_date;
			if (!body.party) delete body.party;
			const res = await api.post<Totals>(`${apiPath}/calculate/`, body);
			totals = res.data;
			previewError = '';
		} catch (err) {
			previewError = err instanceof ApiError ? err.message : 'Could not calculate totals.';
		} finally {
			previewing = false;
		}
	}
	const schedulePreview = debounce(preview, 300);

	function lineFor(row: Row) {
		if (!totals || !row.product) return null;
		const idx = validRows.indexOf(row);
		return idx >= 0 ? totals.lines[idx] : null;
	}

	async function save(action: 'save' | 'print' | 'pdf') {
		errors = {};
		stockErrorProduct = null;
		if (!partyId) {
			errors.party = `Select a ${isSale ? 'customer' : 'vendor'}.`;
			return;
		}
		if (!validRows.length) {
			errors.items = 'Add at least one item with a quantity.';
			return;
		}
		saving = true;
		try {
			const body = payload();
			if (editing) delete body.payment;
			const res = editing ? await api.put<TradeDoc>(`${apiPath}/${editId}/`, body) : await api.post<TradeDoc>(`${apiPath}/`, body);
			const doc = res.data;
			for (const w of doc.warnings ?? []) toast.warning(`⚠ ${w}`);
			if (editing) {
				queryClient.setQueryData([apiPath, editId], doc);
				queryClient.setQueryData([apiPath, String(editId)], doc);
				queryClient.invalidateQueries({ queryKey: [apiPath] });
			}
			if (action === 'save' && continueEntry && !editing) {
				savedCount++;
				toast.success(`✓ ${doc.invoice_number ?? (doc.vendor_bill_number?.trim() || doc.bill_number) ?? "Bill"} saved: ${doc.customer_name ?? doc.vendor_name ?? ""}, ${auth.currency} ${money(doc.total_amount)}${doc.pending_status ? ' (on this phone, booked when the computer is next online)' : ''}. Enter the next ${isSale ? 'sale' : 'bill'}.`);
				resetForNext();
				return;
			}
			toast.success(`✓ ${res.message}`);
			// The saved document takes the entry form's place in history, so Esc / Back skips the used form.
			await goto(`/${apiPath}/${doc.id}${action === 'print' ? '?print=1' : action === 'pdf' ? '?pdf=1' : ''}`, { replaceState: true });
		} catch (err) {
			if (err instanceof ApiError) {
				errors = fieldErrors(err);
				if (err.code === 'INSUFFICIENT_STOCK') {
					const d = err.details as { product_id: number };
					stockErrorProduct = d?.product_id ?? null;
					toast.error(`✕ ${err.message} Sale cannot be completed.`);
				} else {
					toast.error(`✕ ${err.message}`);
				}
			} else toast.error('✕ Save failed.');
		} finally {
			saving = false;
		}
	}

	function onKeydown(e: KeyboardEvent) {
		if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
			e.preventDefault();
			save('save');
		} else if (e.altKey && e.key.toLowerCase() === 'n') {
			e.preventDefault();
			rows.push(newRow());
			setTimeout(() => document.getElementById(`item-${rows[rows.length - 1].key}`)?.focus());
		}
	}

	function step(row: Row, delta: number) {
		const next = Math.max(1, Math.floor(Number(row.quantity) || 0) + delta);
		row.quantity = String(next);
		onQuantity(row);
	}

	const paidPreview = $derived(paymentStatus === 'PAID' ? totals?.total_amount : paymentStatus === 'PARTIAL' ? paidAmount : '0');
</script>

<svelte:window onkeydown={onKeydown} />

<PageHeader
	title={editing ? `Edit ${isSale ? 'invoice' : 'bill'} ${editShown}` : isSale ? 'New sale' : 'New purchase'}
	description={editing ? 'Change anything and save. The number and payments stay; stock is corrected.' : 'Invoice number is assigned when saved. Shortcuts: Ctrl+S save · Alt+N new row.'}
	back={editing ? { href: `/${apiPath}/${editId}`, label: editShown || 'Back' } : { href: `/${apiPath}`, label: isSale ? 'Sales' : 'Purchases' }}
/>

{#if !editLoaded}
	<div class="flex justify-center p-10"><Spinner /></div>
{:else}

<div class="grid grid-cols-1 gap-4 xl:grid-cols-[minmax(0,1fr)_22rem] [&>*]:min-w-0">
	<div class="grid gap-4 [&>*]:min-w-0">
		<Card>
			<div class="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
				<Field label={isSale ? 'Customer' : 'Vendor'} for="party" required error={errors.party} class="sm:col-span-2">
					<PartyPicker type={partyType} id="party" bind:value={partyId} bind:label={partyLabel} invalid={!!errors.party} onSelect={selectParty} />
				</Field>
				<Field label={isSale ? 'Invoice no.' : 'Bill no.'} for="doc-no">
					<Input id="doc-no" value={editing ? editNumber : isSale ? 'INV-auto' : 'BILL-auto'} disabled />
				</Field>
				{#if !isSale}
					<Field label="Vendor's bill no." for="vendor-bill" error={errors.vendor_bill_number}>
						<Input id="vendor-bill" bind:value={vendorBillNumber} maxlength={60} />
					</Field>
				{/if}
				<Field label="Date" for="doc-date" required error={errors.date}>
					<Input id="doc-date" type="date" bind:value={date} onchange={onDateChange} required />
				</Field>
				<Field label="Due date" for="due-date" error={errors.due_date} hint={canOverrideDue ? `Default: ${creditDays} day credit terms` : 'From credit terms'}>
					<Input id="due-date" type="date" bind:value={dueDate} min={date} disabled={!canOverrideDue} onchange={() => (dueTouched = true)} />
				</Field>
			</div>
		</Card>

		<Card title="Items" bodyClass="p-0">
			{#snippet actions()}
				<div class="flex items-center gap-2">
					{#if previewing}<Spinner class="text-muted-foreground" />{/if}
					{#if canCreateProduct}<Button variant="outline" size="sm" onclick={() => createItem(null)} data-testid="create-item"><Plus />Create new item</Button>{/if}
				</div>
			{/snippet}
			{#if phone.current}
				<div class="grid gap-2 bg-muted/50 p-2" data-testid="entry-items">
					{#each rows as row, i (row.key)}
						{@const ln = lineFor(row)}
						{@const stock = usable(row, ln?.available_stock ?? row.stock)}
						{@const short = isSale && row.product && stock !== null && Number(row.quantity) > Number(stock)}
						<div class="rounded-xl border bg-background p-2.5 shadow-xs" class:border-red-400={stockErrorProduct === row.product && row.product !== null}>
							<div class="flex items-start gap-2">
								<div class="min-w-0 flex-1">
									<Combobox id="item-{row.key}" bind:value={row.product} bind:label={row.label} load={loadProducts}
										getLabel={(p: Product) => `${p.name} (${p.sku_code})`} placeholder="Search item or SKU…" onSelect={(p) => selectProduct(row, p)}>
										{#snippet item(p: Product)}
											<div class="grid">
												<span class="font-medium">{p.name}</span>
												<span class="text-xs tabular-nums text-muted-foreground">{p.sku_code} · Stock {fmtQty(p.current_stock)} · {money(isSale ? p.selling_price : p.purchase_price)}</span>
											</div>
										{/snippet}
										{#snippet footer(q: string)}
											{#if canCreateProduct}
												<button type="button" class="flex w-full items-center gap-2 rounded px-2 py-1.5 text-left text-primary hover:bg-muted"
													onmousedown={(e) => { e.preventDefault(); createItem(row, q); }}>
													<Plus class="size-4" /> Create new item{q ? ` "${q}"` : ''}
												</button>
											{/if}
										{/snippet}
									</Combobox>
								</div>
								<button type="button" class="rounded p-2 text-muted-foreground" onclick={() => removeRow(i)} aria-label="Remove row {i + 1}"><Trash2 class="size-4" /></button>
							</div>
							{#if row.product}
								<div class="mt-2 grid grid-cols-2 gap-2">
									<div>
										<p class="mb-1 text-[11px] text-muted-foreground">Qty {#if stock !== null}<span class:text-red-600={short}>· {fmtQty(stock)} {row.unit} in stock</span>{/if}</p>
										<div class="flex h-9 overflow-hidden rounded-md border">
											<button type="button" class="w-9 bg-muted font-bold" onclick={() => step(row, -1)} aria-label="Less">−</button>
											<input type="number" min="0.001" step="any" bind:value={row.quantity} oninput={() => onQuantity(row)} class="w-full min-w-0 text-center text-sm font-semibold outline-none" aria-label="Quantity row {i + 1}" aria-invalid={!!short} />
											<button type="button" class="w-9 bg-muted font-bold" onclick={() => step(row, 1)} aria-label="More">+</button>
										</div>
									</div>
									<div>
										<p class="mb-1 text-[11px] text-muted-foreground">{isSale ? 'Price' : 'Unit cost'}</p>
										<Input type="number" min="0" step="0.01" bind:value={row.unit_price} oninput={() => onPriceEdit(row)} class="h-9 text-right" aria-label="Price row {i + 1}" />
										{#if row.price_note}<span class="text-[11px] text-muted-foreground" data-testid="price-note">{row.price_note}</span>{/if}
									</div>
									<div class="col-span-2 flex items-center gap-2">
										<select class="h-9 w-24 rounded-md border bg-background px-1.5 text-sm" bind:value={row.discount_type} onchange={() => onDiscountEdit(row)} aria-label="Discount type row {i + 1}">
											<option value="">No disc.</option><option value="PERCENTAGE">%</option><option value="FIXED">Fixed</option>
										</select>
										{#if row.discount_type}
											<Input type="number" min="0" step="0.01" bind:value={row.discount_value} oninput={() => onDiscountEdit(row)} class="h-9 w-24 text-right" aria-label="Discount value row {i + 1}" />
										{/if}
										<div class="ml-auto w-32 text-right">
											<Input type="number" min="0" step="0.01" value={row.amount_entry !== '' ? row.amount_entry : (ln?.net_amount ?? '')}
												oninput={(e) => onAmountEdit(row, e.currentTarget.value)} class="h-9 text-right font-semibold" aria-label="Amount row {i + 1}"
												title="Amount before {auth.taxLabel} from the bill; the unit price is worked out from it" />
											{#if ln}<p class="mt-0.5 text-[11px] text-muted-foreground">{auth.taxLabel} {ln.tax_rate}%{Number(ln.discount_amount) > 0 && row.amount_entry === '' ? ` · −${money(ln.discount_amount)}` : ''}</p>{/if}
										</div>
									</div>
								</div>
							{/if}
						</div>
					{/each}
				</div>
			{:else}
			<div class="overflow-x-auto">
				<table class="table-base min-w-[980px]" data-testid="entry-items">
					<thead>
						<tr>
							<th class="w-8">#</th>
							<th class="min-w-52">Item</th>
							<th class="num">Stock</th>
							<th class="num w-24">Qty</th>
							<th class="num w-28">{isSale ? 'Price' : 'Unit cost'}</th>
							<th class="w-28">Discount</th>
							<th class="num w-24">Value</th>
							<th class="num">Tax %</th>
							<th class="num w-24" title="Type the line amount before {auth.taxLabel} from the bill (after discounts, with excise or other duties); the unit price is worked out from it">Amount<div class="text-[10px] font-normal normal-case text-muted-foreground">excl. {auth.taxLabel}</div></th>
							<th class="w-10" aria-label="Remove"></th>
						</tr>
					</thead>
					<tbody>
						{#each rows as row, i (row.key)}
							{@const ln = lineFor(row)}
							{@const stock = usable(row, ln?.available_stock ?? row.stock)}
							{@const short = isSale && row.product && stock !== null && Number(row.quantity) > Number(stock)}
							<tr class:bg-red-50={stockErrorProduct === row.product && row.product !== null}>
								<td class="text-muted-foreground">{i + 1}</td>
								<td>
									<Combobox id="item-{row.key}" bind:value={row.product} bind:label={row.label} load={loadProducts}
										getLabel={(p: Product) => `${p.name} (${p.sku_code})`} placeholder="Search item or SKU…" onSelect={(p) => selectProduct(row, p)}>
										{#snippet item(p: Product)}
											<div class="flex items-center justify-between gap-3">
												<span><span class="font-medium">{p.name}</span> <span class="text-xs text-muted-foreground">{p.sku_code}</span></span>
												<span class="text-xs tabular-nums text-muted-foreground">Stock {fmtQty(p.current_stock)} {p.unit_display} · {money(isSale ? p.selling_price : p.purchase_price)}</span>
											</div>
										{/snippet}
										{#snippet footer(q: string)}
											{#if canCreateProduct}
												<button type="button" class="flex w-full items-center gap-2 rounded px-2 py-1.5 text-left text-primary hover:bg-muted"
													onmousedown={(e) => { e.preventDefault(); createItem(row, q); }}>
													<Plus class="size-4" /> Create new item{q ? ` "${q}"` : ''}
												</button>
											{/if}
										{/snippet}
									</Combobox>
								</td>
								<td class="num" class:text-red-600={short}>
									{#if row.product}{fmtQty(stock)} <span class="text-xs text-muted-foreground">{row.unit}</span>{/if}
								</td>
								<td>
									<Input type="number" min="0.001" step="any" bind:value={row.quantity} oninput={() => onQuantity(row)} class="h-8 w-24 text-right" aria-label="Quantity row {i + 1}" aria-invalid={!!short} />
								</td>
								<td>
									<Input type="number" min="0" step="0.01" bind:value={row.unit_price} oninput={() => onPriceEdit(row)} class="h-8 w-28 text-right" aria-label="Price row {i + 1}" title={row.price_note || undefined} />
									{#if row.price_note}<div class="w-28 truncate text-[10px] leading-tight text-muted-foreground" title={row.price_note} data-testid="price-note">{row.price_note}</div>{/if}
								</td>
								<td>
									<select class="h-8 w-24 rounded-md border bg-background px-1.5 text-sm" bind:value={row.discount_type} onchange={() => onDiscountEdit(row)} aria-label="Discount type row {i + 1}">
										<option value="">None</option><option value="PERCENTAGE">%</option><option value="FIXED">Fixed</option>
									</select>
								</td>
								<td><Input type="number" min="0" step="0.01" bind:value={row.discount_value} oninput={() => onDiscountEdit(row)} disabled={!row.discount_type} class="h-8 w-24 text-right" aria-label="Discount value row {i + 1}" /></td>
								<td class="num text-muted-foreground">{ln?.tax_rate ?? ''}</td>
								<td class="num font-medium">
									<Input type="number" min="0" step="0.01" value={row.amount_entry !== '' ? row.amount_entry : (ln?.net_amount ?? '')}
										oninput={(e) => onAmountEdit(row, e.currentTarget.value)} disabled={!row.product} class="h-8 w-24 text-right font-medium"
										aria-label="Amount row {i + 1}" data-testid="amount-row-{i + 1}"
										title="Amount before {auth.taxLabel} from the bill; the unit price is worked out from it" />
									{#if ln && row.amount_entry === '' && Number(ln.discount_amount) > 0}<div class="text-[11px] font-normal text-muted-foreground">−{money(ln.discount_amount)}</div>{/if}
									{#if row.amount_entry !== ''}<div class="text-[11px] font-normal text-muted-foreground">from bill</div>{/if}
								</td>
								<td>
									<button type="button" class="rounded p-1.5 text-muted-foreground hover:bg-red-50 hover:text-red-600" onclick={() => removeRow(i)} aria-label="Remove row {i + 1}"><Trash2 class="size-4" /></button>
								</td>
							</tr>
						{/each}
					</tbody>
				</table>
			</div>
			{/if}
			<div class="flex items-center justify-between border-t p-3">
				<Button variant="outline" size="sm" onclick={() => rows.push(newRow())}><Plus />{phone.current ? 'Add item' : 'Add row'}</Button>
				{#if errors.items}<p class="text-sm text-destructive">{errors.items}</p>{/if}
			</div>
		</Card>

		<Card>
			<Field label="Notes" for="notes"><Textarea id="notes" bind:value={notes} rows={2} maxlength={2000} /></Field>
		</Card>
	</div>

	<div class="grid content-start gap-4">
		<Card title="Summary">
			<div class="mb-3 grid grid-cols-[1fr_7rem] gap-2">
				<Field label="Invoice discount" for="inv-dtype">
					<Select id="inv-dtype" bind:value={invDiscountType} onchange={schedulePreview}
						options={[{ value: 'PERCENTAGE', label: 'Percentage (%)' }, { value: 'FIXED', label: `Fixed (${auth.currency})` }]} placeholder="No discount" />
				</Field>
				<Field label="Value" for="inv-dval">
					<Input id="inv-dval" type="number" min="0" step="0.01" bind:value={invDiscountValue} oninput={schedulePreview} disabled={!invDiscountType} class="text-right" />
				</Field>
			</div>
			{#if !isSale}
				{#if claimOpen}
					<div class="mb-3 rounded-lg border border-dashed border-primary/40 bg-accent/40 p-2.5">
						<Field label="Claim ({auth.currency}) — added to income" for="claim">
							<div class="flex gap-2">
								<Input id="claim" type="number" min="0" step="0.01" bind:value={claimValue} oninput={schedulePreview} class="text-right" placeholder="0.00" data-testid="claim-amount" />
								<Button variant="ghost" size="sm" class="h-9 shrink-0" onclick={() => { claimOpen = false; claimValue = ''; schedulePreview(); }} aria-label="Remove claim">Remove</Button>
							</div>
						</Field>
						<p class="mt-1 text-[11px] text-muted-foreground">Taken off the bill before {auth.taxLabel}. Shown as income in Profit &amp; Loss, not as a lower purchase cost.</p>
					</div>
				{:else}
					<Button variant="outline" size="sm" class="mb-3 w-full border-dashed" onclick={() => { claimOpen = true; setTimeout(() => document.getElementById('claim')?.focus(), 0); }} data-testid="add-claim">+ Claim (scheme / supplier claim)</Button>
				{/if}
			{/if}
			<dl class="grid grid-cols-2 gap-y-1.5 text-sm" data-testid="entry-totals">
				<dt class="text-muted-foreground">Subtotal</dt><dd class="num" data-testid="t-subtotal">{money(totals?.subtotal ?? '0')}</dd>
				<dt class="text-muted-foreground">Item discounts</dt><dd class="num" data-testid="t-item-discount">{money(totals?.item_discount_total ?? '0')}</dd>
				<dt class="text-muted-foreground">Invoice discount</dt><dd class="num" data-testid="t-invoice-discount">{money(totals?.discount_amount ?? '0')}</dd>
				{#if !isSale && Number(totals?.claim_amount ?? 0) > 0}
					<dt class="text-muted-foreground">Claim (to income)</dt><dd class="num text-emerald-700" data-testid="t-claim">−{money(totals?.claim_amount ?? '0')}</dd>
				{/if}
				<dt class="text-muted-foreground">Taxable amount</dt><dd class="num" data-testid="t-taxable">{money(totals?.taxable_amount ?? '0')}</dd>
				<dt class="text-muted-foreground">{auth.taxLabel}</dt><dd class="num" data-testid="t-tax">{money(totals?.tax_amount ?? '0')}</dd>
				<dt class="mt-1 border-t pt-2 font-semibold">GRAND TOTAL</dt>
				<dd class="num mt-1 border-t pt-2 text-lg font-bold" data-testid="t-total">{auth.currency} {money(totals?.total_amount ?? '0')}</dd>
			</dl>
			{#if previewError}<p class="mt-2 flex gap-1.5 text-xs text-destructive" role="alert"><TriangleAlert class="size-4 shrink-0" />{previewError}</p>{/if}
			<p class="mt-2 text-[11px] text-muted-foreground">Calculated by the server; recalculated again when saved.</p>
		</Card>

		{#if editing}
		<Card title="Payment">
			<p class="text-sm">Paid so far: <span class="font-semibold tabular-nums">{auth.currency} {money(editPaid)}</span></p>
			<p class="mt-1 text-xs text-muted-foreground">Payments stay on this {isSale ? 'invoice' : 'bill'} up to the new total; anything above it becomes an advance. Record more from the {isSale ? 'invoice' : 'bill'} page.</p>
		</Card>
		{:else}
		<Card title="Payment">
			<div class="grid gap-3">
				<Field label="Payment status" for="pay-status">
					<Select id="pay-status" bind:value={paymentStatus}
						options={[{ value: 'UNPAID', label: 'Unpaid (on credit)' }, { value: 'PAID', label: 'Paid in full' }, { value: 'PARTIAL', label: 'Partially paid' }]} />
				</Field>
				{#if paymentStatus !== 'UNPAID'}
					{#if paymentStatus === 'PARTIAL'}
						<Field label="Amount paid" for="pay-amount" error={errors.payment}>
							<Input id="pay-amount" type="number" min="0.01" step="0.01" bind:value={paidAmount} class="text-right" />
						</Field>
					{/if}
					<Field label={isSale ? 'Received in' : 'Paid from'} for="pay-account"><AccountSelect id="pay-account" bind:value={paymentAccount} /></Field>
					<Field label="Reference" for="pay-ref"><Input id="pay-ref" bind:value={paymentRef} maxlength={60} placeholder="Cheque / txn no." /></Field>
					<p class="text-xs text-muted-foreground">A {isSale ? 'receipt' : 'payment'} of {money(paidPreview)} will be recorded and allocated to this {isSale ? 'invoice' : 'bill'}.</p>
				{/if}
			</div>
		</Card>
		{/if}

		{#if phone.current}
			<label class="flex items-center gap-2 px-1 text-sm" class:hidden={editing}>
				<input type="checkbox" checked={continueEntry} onchange={(e) => setContinue(e.currentTarget.checked)} />After saving, start the next {isSale ? 'sale' : 'bill'}
			</label>
			<!-- Phone: total and save stay at the bottom of the screen -->
			<div class="h-20"></div>
			<div class="no-print fixed inset-x-0 bottom-0 z-40 flex items-center gap-3 border-t bg-background px-3 pt-2 shadow-[0_-4px_12px_rgba(0,0,0,0.06)]" style="padding-bottom: calc(10px + env(safe-area-inset-bottom))">
				<div class="min-w-0 flex-1">
					<p class="text-[11px] text-muted-foreground">Total ({auth.currency}){#if previewing} · updating…{/if}</p>
					<p class="text-lg font-bold tabular-nums">{money(totals?.total_amount ?? '0')}</p>
				</div>
				<Button size="lg" loading={saving} onclick={() => save('save')} data-testid="save-doc" data-shortcut="save" data-ask={editing ? `Save the changes to this ${isSale ? 'sale' : 'purchase'}?` : `Save this ${isSale ? 'sale' : 'purchase'}?`}><Save />{editing ? 'Save changes' : `Save ${isSale ? 'sale' : 'purchase'}`}</Button>
			</div>
		{:else}
		<div class="grid gap-2">
			<Button size="lg" loading={saving} onclick={() => save('save')} data-testid="save-doc" data-shortcut="save" data-ask={editing ? `Save the changes to this ${isSale ? 'sale' : 'purchase'}?` : `Save this ${isSale ? 'sale' : 'purchase'}?`}><Save />{editing ? 'Save changes' : `Save ${isSale ? 'sale' : 'purchase'}`} <span class="text-xs opacity-70">(F2)</span></Button>
			<div class="grid grid-cols-2 gap-2">
				<Button variant="outline" disabled={saving} onclick={() => save('print')} data-testid="save-print"><Printer />Save & Print</Button>
				<Button variant="outline" disabled={saving} onclick={() => save('pdf')} data-testid="save-pdf"><FileDown />Save & PDF</Button>
			</div>
			<label class="flex items-start gap-2 rounded-md border bg-card px-3 py-2 text-sm" class:hidden={editing}>
				<input type="checkbox" checked={continueEntry} onchange={(e) => setContinue(e.currentTarget.checked)} class="mt-0.5" data-testid="continue-entry" />
				<span>After saving, start the next {isSale ? 'sale' : 'bill'}
					<span class="block text-xs text-muted-foreground">For entering many {isSale ? 'sales' : 'bills'} quickly.{#if savedCount}&nbsp;{savedCount} saved so far.{/if}</span></span>
			</label>
		</div>
		{/if}
	</div>
</div>
{/if}

<ProductFormDialog bind:open={newItemOpen} initialName={newItemName} onSaved={onItemCreated} />
