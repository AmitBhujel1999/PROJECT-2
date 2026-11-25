<script lang="ts">
	import { api, ApiError } from '$lib/api/client';
	import { money, toCents, fromCents } from '$lib/utilities/format';
	import { adToBs, bsIso } from '$lib/utilities/nepali-date';
	import PageHeader from '$lib/components/ui/page-header.svelte';
	import Card from '$lib/components/ui/card.svelte';
	import Select from '$lib/components/ui/select.svelte';
	import Button from '$lib/components/ui/button.svelte';
	import ExportButtons from '$lib/components/ui/export-buttons.svelte';
	import TableState from '$lib/components/ui/table-state.svelte';

	interface Period {
		label: string;
		bs_year: number;
		bs_month: number;
		start_date: string;
		end_date: string;
		sales_taxable: string;
		sales_exempt: string;
		sales_vat: string;
		sales_total: string;
		purchase_taxable: string;
		purchase_exempt: string;
		purchase_vat: string;
		expense_taxable: string;
		expense_vat: string;
		credit_vat: string;
		net_vat: string;
	}
	interface RegisterRow {
		id: number;
		kind: 'Sale' | 'Purchase' | 'Expense';
		date: string;
		number: string;
		party_name: string;
		party_pan: string;
		total: string;
		exempt: string;
		taxable: string;
		vat: string;
	}
	interface VatData {
		fiscal_year: number;
		fiscal_year_label: string;
		fiscal_years: { value: number; label: string }[];
		from_month: number;
		to_month: number;
		months: Period[];
		selected: Period[];
		total: Period;
		view: string;
		register: RegisterRow[] | null;
	}

	// Nepali fiscal year order: Shrawan (4) ... Chaitra (12), Baishakh (1), Jestha (2), Asar (3)
	const FISCAL_MONTHS = [4, 5, 6, 7, 8, 9, 10, 11, 12, 1, 2, 3];
	const NAMES: Record<number, string> = {
		1: 'Baishakh (बैशाख)', 2: 'Jestha (जेठ)', 3: 'Asar (असार)', 4: 'Shrawan (साउन)', 5: 'Bhadra (भदौ)', 6: 'Ashwin / Asoj (असोज)',
		7: 'Kartik (कात्तिक)', 8: 'Mangsir (मंसिर)', 9: 'Poush (पुस)', 10: 'Magh (माघ)', 11: 'Falgun (फागुन)', 12: 'Chaitra (चैत)'
	};
	const MONTH_OPTIONS = FISCAL_MONTHS.map((m) => ({ value: String(m), label: NAMES[m] }));
	const VIEWS = [
		{ value: 'summary', label: 'Monthly summary' },
		{ value: 'sales', label: 'Sales book (बिक्री खाता)' },
		{ value: 'purchases', label: 'Purchase book (खरिद खाता)' }
	];

	let fiscalYear = $state('');
	let fromMonth = $state('4');
	let toMonth = $state('3');
	let view = $state('summary');
	let d = $state<VatData | null>(null);
	let error = $state<string | null>(null);
	let loading = $state(false);

	const query = $derived({ fiscal_year: fiscalYear || undefined, from_month: fromMonth, to_month: toMonth, view });
	const pos = (m: string) => FISCAL_MONTHS.indexOf(Number(m));

	$effect(() => {
		load(query);
	});

	async function load(q: Record<string, string | undefined>) {
		loading = true;
		error = null;
		try {
			d = await api.get<VatData>('reports/vat/', q);
			if (!fiscalYear) fiscalYear = String(d.fiscal_year);
		} catch (err) {
			error = err instanceof ApiError ? err.message : 'Could not load the VAT report.';
		} finally {
			loading = false;
		}
	}

	function setFrom(m: string) {
		fromMonth = m;
		if (pos(toMonth) < pos(m)) toMonth = m;
	}
	function setTo(m: string) {
		toMonth = m;
		if (pos(fromMonth) > pos(m)) fromMonth = m;
	}
	function onlyMonth(m: number) {
		fromMonth = toMonth = String(m);
	}
	function wholeYear() {
		fromMonth = '4';
		toMonth = '3';
	}

	const bs = (iso: string) => bsIso(adToBs(iso)).replaceAll('-', '/');
	const neg = (v: string) => Number(v) < 0;
	const abs = (v: string) => (v.startsWith('-') ? v.slice(1) : v);
	const href = (r: RegisterRow) => (r.kind === 'Sale' ? `/sales/${r.id}` : r.kind === 'Purchase' ? `/purchases/${r.id}` : `/expenses/${r.id}`);
	const sum = (rows: RegisterRow[], k: 'total' | 'exempt' | 'taxable' | 'vat') => fromCents(rows.reduce((s, r) => s + toCents(r[k]), 0n));
	const t = $derived(d?.total);
	const rangeText = $derived(
		d && d.selected.length
			? d.selected.length === 12
				? `Whole fiscal year ${d.fiscal_year_label} (Shrawan ${d.selected[0].bs_year} – Asar ${d.selected[11].bs_year})`
				: d.selected.length === 1
					? `${d.selected[0].label} ${d.selected[0].bs_year}`
					: `${d.selected[0].label} ${d.selected[0].bs_year} – ${d.selected[d.selected.length - 1].label} ${d.selected[d.selected.length - 1].bs_year}`
			: ''
	);
</script>

<svelte:head><title>VAT Report · Mero Lekhapal</title></svelte:head>

<PageHeader title="VAT Report" description="By Nepali fiscal year (Shrawan to Asar). Sales VAT minus VAT paid on purchases and expenses. Cancelled documents are left out.">
	{#snippet actions()}<ExportButtons path="reports/vat/" {query} title="VAT Report" />{/snippet}
</PageHeader>

<Card class="no-print mb-4">
	<div class="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
		<label class="grid gap-1 text-xs text-muted-foreground"
			>Fiscal year (आर्थिक वर्ष)<Select bind:value={fiscalYear} options={(d?.fiscal_years ?? []).map((y) => ({ value: String(y.value), label: y.label }))} data-testid="vat-fy" /></label
		>
		<label class="grid gap-1 text-xs text-muted-foreground"
			>From month<Select value={fromMonth} onchange={(e) => setFrom(e.currentTarget.value)} options={MONTH_OPTIONS} data-testid="vat-from" /></label
		>
		<label class="grid gap-1 text-xs text-muted-foreground"
			>To month<Select value={toMonth} onchange={(e) => setTo(e.currentTarget.value)} options={MONTH_OPTIONS} data-testid="vat-to" /></label
		>
		<label class="grid gap-1 text-xs text-muted-foreground">Show<Select bind:value={view} options={VIEWS} data-testid="vat-view" /></label>
	</div>
	<div class="mt-3 flex flex-wrap items-center gap-2">
		<Button variant="outline" size="sm" onclick={wholeYear}>Whole year (Shrawan – Asar)</Button>
		{#if rangeText}<span class="text-xs text-muted-foreground">Period: {rangeText}{#if d && d.selected.length}&nbsp;· {bs(d.total.start_date)} to {bs(d.total.end_date)}{/if}</span>{/if}
	</div>
</Card>

{#if error}<p class="mb-4 rounded-md bg-red-50 px-3 py-2 text-sm text-red-800">{error}</p>{/if}

{#if t}
	<div class="mb-4 grid grid-cols-2 gap-3 md:grid-cols-4" data-testid="vat-summary">
		<div class="rounded-xl border bg-card p-3 shadow-xs">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">Taxable sales</p>
			<p class="mt-1 font-semibold tabular-nums">{money(t.sales_taxable)}</p>
		</div>
		<div class="rounded-xl border bg-card p-3 shadow-xs">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">Sales VAT (output)</p>
			<p class="mt-1 font-semibold tabular-nums">{money(t.sales_vat)}</p>
		</div>
		<div class="rounded-xl border bg-card p-3 shadow-xs">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">Purchase + expense VAT (input)</p>
			<p class="mt-1 font-semibold tabular-nums">{money(t.credit_vat)}</p>
		</div>
		<div class="rounded-xl border p-3 shadow-xs {neg(t.net_vat) ? 'bg-green-50' : 'bg-amber-50'}">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">{neg(t.net_vat) ? 'VAT credit (carry forward)' : 'VAT payable to IRD'}</p>
			<p class="mt-1 font-semibold tabular-nums {neg(t.net_vat) ? 'text-green-700' : 'text-amber-800'}">{money(abs(t.net_vat))}</p>
		</div>
	</div>
{/if}

<Card bodyClass="p-0">
	<div class="overflow-x-auto">
		{#if view === 'summary'}
			<table class="table-base" data-testid="vat-table">
				<thead>
					<tr>
						<th>Month</th><th class="num">Taxable sales</th><th class="num">Exempt sales</th><th class="num">Sales VAT</th>
						<th class="num">Taxable purchases</th><th class="num">Exempt purchases</th><th class="num">Purchase VAT</th><th class="num">Expense VAT</th><th class="num">Net VAT</th>
					</tr>
				</thead>
				<tbody>
					<TableState loading={loading && !d} error={null} empty={!!d && !d.selected.length} colspan={9} />
					{#each d?.selected ?? [] as p (p.bs_month)}
						<tr>
							<td>
								<button class="font-medium text-primary hover:underline" title="Show only this month" onclick={() => onlyMonth(p.bs_month)}>{p.label} {p.bs_year}</button>
							</td>
							<td class="num">{money(p.sales_taxable, true)}</td>
							<td class="num">{money(p.sales_exempt, true)}</td>
							<td class="num">{money(p.sales_vat, true)}</td>
							<td class="num">{money(p.purchase_taxable, true)}</td>
							<td class="num">{money(p.purchase_exempt, true)}</td>
							<td class="num">{money(p.purchase_vat, true)}</td>
							<td class="num">{money(p.expense_vat, true)}</td>
							<td class="num font-medium" class:text-green-700={neg(p.net_vat)}>{money(p.net_vat, true)}</td>
						</tr>
					{/each}
				</tbody>
				{#if t && d?.selected.length}
					<tfoot>
						<tr>
							<td>TOTAL</td>
							<td class="num">{money(t.sales_taxable)}</td>
							<td class="num">{money(t.sales_exempt)}</td>
							<td class="num">{money(t.sales_vat)}</td>
							<td class="num">{money(t.purchase_taxable)}</td>
							<td class="num">{money(t.purchase_exempt)}</td>
							<td class="num">{money(t.purchase_vat)}</td>
							<td class="num">{money(t.expense_vat)}</td>
							<td class="num" class:text-green-700={neg(t.net_vat)}>{money(t.net_vat)}</td>
						</tr>
					</tfoot>
				{/if}
			</table>
			<p class="px-3 py-2 text-xs text-muted-foreground">Net VAT = Sales VAT − Purchase VAT − Expense VAT. A minus figure is a credit to carry to the next month. Click a month to see only that month.</p>
		{:else}
			{@const rows = d?.register ?? []}
			<table class="table-base" data-testid="vat-register">
				<thead>
					<tr>
						<th>Date (B.S.)</th><th>{view === 'sales' ? 'Invoice #' : 'Bill #'}</th><th>{view === 'sales' ? 'Buyer' : 'Supplier'}</th><th>PAN</th>
						<th class="num">Total</th><th class="num">Exempt</th><th class="num">Taxable</th><th class="num">VAT</th>
					</tr>
				</thead>
				<tbody>
					<TableState {loading} error={null} empty={!rows.length} colspan={8} />
					{#if !loading}
						{#each rows as r (r.kind + r.id)}
							<tr>
								<td class="tabular-nums">{bs(r.date)}</td>
								<td><a class="font-medium text-primary hover:underline" href={href(r)}>{r.number}</a></td>
								<td>{r.party_name}{#if r.kind === 'Expense'} <span class="text-xs text-muted-foreground">(expense)</span>{/if}</td>
								<td class="text-muted-foreground">{r.party_pan}</td>
								<td class="num">{money(r.total)}</td>
								<td class="num">{money(r.exempt, true)}</td>
								<td class="num">{money(r.taxable, true)}</td>
								<td class="num">{money(r.vat, true)}</td>
							</tr>
						{/each}
					{/if}
				</tbody>
				{#if rows.length && !loading}
					<tfoot>
						<tr>
							<td colspan="4">TOTAL ({rows.length})</td>
							<td class="num">{money(sum(rows, 'total'))}</td>
							<td class="num">{money(sum(rows, 'exempt'))}</td>
							<td class="num">{money(sum(rows, 'taxable'))}</td>
							<td class="num">{money(sum(rows, 'vat'))}</td>
						</tr>
					</tfoot>
				{/if}
			</table>
		{/if}
	</div>
</Card>
