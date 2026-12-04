<script lang="ts">
	import { api, ApiError, exportUrl } from '$lib/api/client';
	import { money } from '$lib/utilities/format';
	import PageHeader from '$lib/components/ui/page-header.svelte';
	import Card from '$lib/components/ui/card.svelte';
	import Select from '$lib/components/ui/select.svelte';
	import Button from '$lib/components/ui/button.svelte';
	import TableState from '$lib/components/ui/table-state.svelte';
	import { FileSpreadsheet } from '@lucide/svelte';

	interface Line {
		id: number;
		kind?: 'Purchase' | 'Expense';
		bs_date: string;
		number: string;
		party_name: string;
		party_pan: string;
		items: string;
		quantity: string | null;
		unit: string;
		total: string;
		exempt: string;
		taxable: string;
		vat: string;
	}
	interface Figures {
		taxable_sales: string;
		sales_vat: string;
		exempt_sales: string;
		export_sales: string;
		total_sales: string;
		taxable_purchases: string;
		purchase_vat: string;
		taxable_imports: string;
		import_vat: string;
		exempt_purchases: string;
		total_purchases: string;
		credit_vat: string;
		credit_brought_forward: string;
		payable: string;
		carry_forward: string;
	}
	interface ReturnData {
		fiscal_year: number;
		fiscal_year_label: string;
		fiscal_years: { value: number; label: string }[];
		from_month: number;
		to_month: number;
		period: string;
		pan: string;
		business_name: string;
		figures: Figures;
		sales: Line[];
		purchases: Line[];
	}

	const FISCAL_MONTHS = [4, 5, 6, 7, 8, 9, 10, 11, 12, 1, 2, 3];
	const NAMES: Record<number, string> = {
		1: 'Baishakh (बैशाख)', 2: 'Jestha (जेठ)', 3: 'Asar (असार)', 4: 'Shrawan (साउन)', 5: 'Bhadra (भदौ)', 6: 'Ashwin / Asoj (असोज)',
		7: 'Kartik (कात्तिक)', 8: 'Mangsir (मंसिर)', 9: 'Poush (पुस)', 10: 'Magh (माघ)', 11: 'Falgun (फागुन)', 12: 'Chaitra (चैत)'
	};
	const MONTH_OPTIONS = FISCAL_MONTHS.map((m) => ({ value: String(m), label: NAMES[m] }));
	const TABS = [
		{ value: 'return', label: 'Return figures (विवरण)' },
		{ value: 'sales', label: 'बिक्री खाता (Sales register)' },
		{ value: 'purchases', label: 'खरिद खाता (Purchase register)' }
	];

	let fiscalYear = $state('');
	let fromMonth = $state('');
	let toMonth = $state('');
	let tab = $state('return');
	let d = $state<ReturnData | null>(null);
	let error = $state<string | null>(null);
	let loading = $state(false);

	const query = $derived({ fiscal_year: fiscalYear || undefined, from_month: fromMonth || undefined, to_month: toMonth || undefined });
	const pos = (m: string) => FISCAL_MONTHS.indexOf(Number(m));

	$effect(() => {
		load(query);
	});

	async function load(q: Record<string, string | undefined>) {
		loading = true;
		error = null;
		try {
			d = await api.get<ReturnData>('reports/vat-return/', q);
			if (!fiscalYear) fiscalYear = String(d.fiscal_year);
			if (!fromMonth) fromMonth = String(d.from_month);
			if (!toMonth) toMonth = String(d.to_month);
		} catch (err) {
			error = err instanceof ApiError ? err.message : 'Could not load the VAT return.';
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
	const file = (part: string) => exportUrl('reports/vat-return/', { ...query, part }, 'xlsx');
	const f = $derived(d?.figures);
	const lines = $derived(tab === 'sales' ? (d?.sales ?? []) : (d?.purchases ?? []));
	const href = (r: Line) => (tab === 'sales' ? `/sales/${r.id}` : r.kind === 'Expense' ? `/expenses/${r.id}` : `/purchases/${r.id}`);
	const zero = (v: string | undefined) => !v || Number(v) === 0;
</script>

<svelte:head><title>VAT Return (IRD format) · Mero Lekhapal</title></svelte:head>

<PageHeader title="VAT Return (IRD format)" description="Sales register (बिक्री खाता), purchase register (खरिद खाता) and return figures in the Inland Revenue Department's layout, ready to download for the taxpayer portal.">
	{#snippet actions()}
		<Button size="sm" href={file('all')} download data-testid="ird-download-all"><FileSpreadsheet />Download all (Excel)</Button>
	{/snippet}
</PageHeader>

<Card class="no-print mb-4">
	<div class="grid gap-3 sm:grid-cols-3">
		<label class="grid gap-1 text-xs text-muted-foreground"
			>Fiscal year (आर्थिक वर्ष)<Select bind:value={fiscalYear} options={(d?.fiscal_years ?? []).map((y) => ({ value: String(y.value), label: y.label }))} data-testid="ird-fy" /></label
		>
		<label class="grid gap-1 text-xs text-muted-foreground">Tax period from (कर अवधि)<Select value={fromMonth} onchange={(e) => setFrom(e.currentTarget.value)} options={MONTH_OPTIONS} data-testid="ird-from" /></label>
		<label class="grid gap-1 text-xs text-muted-foreground">To<Select value={toMonth} onchange={(e) => setTo(e.currentTarget.value)} options={MONTH_OPTIONS} data-testid="ird-to" /></label>
	</div>
	{#if d}
		<p class="mt-3 text-xs text-muted-foreground">
			PAN <span class="font-medium text-foreground">{d.pan || '— not set (Settings › Business Settings)'}</span> · {d.business_name} · F.Y. {d.fiscal_year_label} · कर अवधि:
			<span class="font-medium text-foreground">{d.period}</span>
		</p>
	{/if}
	<div class="mt-3 flex flex-wrap gap-2">
		<Button variant="outline" size="sm" href={file('sales')} download data-testid="ird-download-sales"><FileSpreadsheet />बिक्री खाता (.xlsx)</Button>
		<Button variant="outline" size="sm" href={file('purchases')} download data-testid="ird-download-purchases"><FileSpreadsheet />खरिद खाता (.xlsx)</Button>
		<Button variant="outline" size="sm" href={file('return')} download data-testid="ird-download-return"><FileSpreadsheet />Return figures (.xlsx)</Button>
	</div>
</Card>

{#if error}<p class="mb-4 rounded-md bg-red-50 px-3 py-2 text-sm text-red-800">{error}</p>{/if}

{#if f}
	<div class="mb-4 grid grid-cols-2 gap-3 md:grid-cols-4" data-testid="ird-summary">
		<div class="rounded-xl border bg-card p-3 shadow-xs">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">Sales VAT (output)</p>
			<p class="mt-1 font-semibold tabular-nums">{money(f.sales_vat)}</p>
		</div>
		<div class="rounded-xl border bg-card p-3 shadow-xs">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">Purchase VAT (input)</p>
			<p class="mt-1 font-semibold tabular-nums">{money(f.credit_vat)}</p>
		</div>
		<div class="rounded-xl border bg-card p-3 shadow-xs">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">Credit brought forward</p>
			<p class="mt-1 font-semibold tabular-nums">{money(f.credit_brought_forward)}</p>
		</div>
		<div class="rounded-xl border p-3 shadow-xs {zero(f.payable) ? 'bg-green-50' : 'bg-amber-50'}">
			<p class="text-[11px] font-medium uppercase tracking-wide text-muted-foreground">{zero(f.payable) ? 'Credit to carry forward' : 'VAT payable to IRD'}</p>
			<p class="mt-1 font-semibold tabular-nums {zero(f.payable) ? 'text-green-700' : 'text-amber-800'}">{money(zero(f.payable) ? f.carry_forward : f.payable)}</p>
		</div>
	</div>
{/if}

<div class="no-print mb-3 flex flex-wrap gap-1.5" role="tablist">
	{#each TABS as t (t.value)}
		<button
			type="button"
			role="tab"
			aria-selected={tab === t.value}
			class="rounded-lg border px-3 py-1.5 text-sm font-medium transition-colors {tab === t.value ? 'border-primary bg-primary text-primary-foreground' : 'bg-card hover:bg-accent'}"
			onclick={() => (tab = t.value)}
			data-testid="ird-tab-{t.value}">{t.label}</button
		>
	{/each}
</div>

<Card bodyClass="p-0">
	<div class="overflow-x-auto">
		{#if tab === 'return'}
			<table class="table-base" data-testid="ird-return">
				<thead>
					<tr><th>विवरण</th><th>Description</th><th class="num">मूल्य (रु)</th><th class="num">कर (रु)</th></tr>
				</thead>
				{#if f}
					<tbody>
						<tr><td>करयोग्य बिक्री</td><td>Taxable sales</td><td class="num">{money(f.taxable_sales, true)}</td><td class="num">{money(f.sales_vat, true)}</td></tr>
						<tr><td>निकासी</td><td>Export</td><td class="num">{money(f.export_sales, true)}</td><td></td></tr>
						<tr><td>कर छुट बिक्री</td><td>Exempt sales</td><td class="num">{money(f.exempt_sales, true)}</td><td></td></tr>
						<tr class="font-semibold"><td>जम्मा बिक्री</td><td>Total sales</td><td class="num">{money(f.total_sales, true)}</td><td class="num">{money(f.sales_vat, true)}</td></tr>
						<tr><td>करयोग्य खरिद</td><td>Taxable purchases (incl. expenses with VAT)</td><td class="num">{money(f.taxable_purchases, true)}</td><td class="num">{money(f.purchase_vat, true)}</td></tr>
						<tr><td>करयोग्य पैठारी</td><td>Taxable imports</td><td class="num">{money(f.taxable_imports, true)}</td><td class="num">{money(f.import_vat, true)}</td></tr>
						<tr><td>कर छुट खरिद / पैठारी</td><td>Exempt purchases / imports</td><td class="num">{money(f.exempt_purchases, true)}</td><td></td></tr>
						<tr class="font-semibold"><td>जम्मा खरिद</td><td>Total purchases</td><td class="num">{money(f.total_purchases, true)}</td><td class="num">{money(f.credit_vat, true)}</td></tr>
						<tr><td>अघिल्लो महिनाबाट सारिएको कर</td><td>Credit brought forward</td><td></td><td class="num">{money(f.credit_brought_forward, true)}</td></tr>
						<tr class="font-semibold"><td>तिर्नुपर्ने कर</td><td>VAT payable</td><td></td><td class="num">{money(f.payable, true)}</td></tr>
						<tr class="font-semibold"><td>अर्को महिनामा सार्ने कर</td><td>Credit to carry forward</td><td></td><td class="num">{money(f.carry_forward, true)}</td></tr>
					</tbody>
				{/if}
			</table>
			<p class="px-3 py-2 text-xs text-muted-foreground">
				Enter these figures in the VAT return on the IRD taxpayer portal. Credit brought forward is worked out from earlier months in this program. Exports and imports are not recorded
				separately in Mero Lekhapal, so they show 0.
			</p>
		{:else}
			<table class="table-base" data-testid="ird-register">
				<thead>
					<tr>
						<th>मिति</th><th>बीजक नं.</th><th>{tab === 'sales' ? 'खरिदकर्ताको नाम' : 'आपूर्तिकर्ताको नाम'}</th><th>स्थायी लेखा नं. (PAN)</th><th>वस्तु वा सेवा</th>
						<th class="num">परिमाण</th><th class="num">{tab === 'sales' ? 'जम्मा बिक्री' : 'जम्मा खरिद'}</th><th class="num">कर छुट</th><th class="num">करयोग्य मूल्य</th><th class="num">कर (रु)</th>
					</tr>
				</thead>
				<tbody>
					<TableState {loading} error={null} empty={!lines.length} colspan={10} />
					{#if !loading}
						{#each lines as r (`${r.kind ?? 'S'}${r.id}`)}
							<tr>
								<td class="tabular-nums">{r.bs_date}</td>
								<td><a class="font-medium text-primary hover:underline" href={href(r)}>{r.number}</a></td>
								<td>{r.party_name}</td>
								<td class="tabular-nums" class:text-muted-foreground={!r.party_pan}>{r.party_pan || '—'}</td>
								<td class="max-w-72 truncate" title={r.items}>{r.items}</td>
								<td class="num">{r.quantity ?? ''} {r.unit}</td>
								<td class="num">{money(r.total)}</td>
								<td class="num">{money(r.exempt, true)}</td>
								<td class="num">{money(r.taxable, true)}</td>
								<td class="num">{money(r.vat, true)}</td>
							</tr>
						{/each}
					{/if}
				</tbody>
			</table>
			<p class="px-3 py-2 text-xs text-muted-foreground">
				The Excel download has exactly IRD's columns and headings (VAT Rules 2053, rule 23). A dash means the party has no PAN saved (fine for small walk-in sales; add it on the party when the buyer or supplier has one).
			</p>
		{/if}
	</div>
</Card>
