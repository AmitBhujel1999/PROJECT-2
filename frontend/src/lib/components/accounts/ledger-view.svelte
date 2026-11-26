<script lang="ts">
	import { page } from '$app/state';
	import { ListState } from '$lib/stores/list.svelte';
	import { money, date as fmtDate, today } from '$lib/utilities/format';
	import { fiscalYears } from '$lib/utilities/nepali-date';
	import type { LedgerEntry, PartyType } from '$lib/types';
	import { SIDES } from '$lib/components/parties/config';
	import Input from '$lib/components/ui/input.svelte';
	import ExportButtons from '$lib/components/ui/export-buttons.svelte';
	import Pagination from '$lib/components/ui/pagination.svelte';
	import TableState from '$lib/components/ui/table-state.svelte';
	import StatusBadge from '$lib/components/ui/status-badge.svelte';

	let { type, partyId }: { type: PartyType; partyId: number } = $props();
	const side = $derived(SIDES[type]);

	// A date range can come in the address (?start=&end=, e.g. from the Ctrl+L ledger dialog).
	// Without dates in the address the ledger opens on the current fiscal year.
	const years = fiscalYears(today());
	const given = page.url.searchParams.has('start') || page.url.searchParams.has('end');
	let start = $state(given ? (page.url.searchParams.get('start') ?? '') : (years[0]?.start ?? ''));
	let end = $state(given ? (page.url.searchParams.get('end') ?? '') : (years[0]?.end ?? ''));
	let showCancelled = $state(page.url.searchParams.get('cancelled') === '1');
	// svelte-ignore state_referenced_locally
	const list = new ListState<LedgerEntry>(`${SIDES[type].api}/${partyId}/ledger/`, {
		...(start ? { start_date: start } : {}),
		...(end ? { end_date: end } : {}),
		...(showCancelled ? { include_cancelled: '1' } : {})
	});

	// The fiscal year whose dates are in the boxes, or '' when the dates are something else.
	const fy = $derived(years.find((y) => y.start === start && y.end === end)?.label ?? (start || end ? '' : 'all'));

	function pickYear(label: string) {
		if (label === 'all') {
			start = '';
			end = '';
		} else {
			const y = years.find((x) => x.label === label);
			if (!y) return;
			start = y.start;
			end = y.end;
		}
		list.setMany({ start_date: start, end_date: end });
	}

	function toggleCancelled(on: boolean) {
		showCancelled = on;
		list.set('include_cancelled', on ? '1' : '');
	}
	list.load();

	const x = $derived(list.extra as { opening_balance?: string; closing_balance?: string; total_debit?: string; total_credit?: string });

	function href(e: LedgerEntry) {
		if (e.reference_type === 'journal') return `/journal/${e.reference_id}`;
		return e.reference_type === 'document' ? `${side.docRoute}/${e.reference_id}` : `${side.payRoute}/${e.reference_id}`;
	}
	const path = $derived(`${side.api}/${partyId}/ledger/`);
</script>

<div class="flex flex-wrap items-end justify-between gap-2 border-b p-3">
	<div class="flex flex-wrap items-end gap-2">
		<label class="grid gap-1 text-xs text-muted-foreground">Fiscal year
			<select class="h-8 w-32 rounded-md border bg-background px-2 text-sm text-foreground" value={fy} onchange={(e) => pickYear(e.currentTarget.value)} data-testid="ledger-fy">
				{#if fy === ''}<option value="">Custom dates</option>{/if}
				{#each years as y (y.label)}<option value={y.label}>F.Y. {y.label}</option>{/each}
				<option value="all">All years</option>
			</select>
		</label>
		<label class="grid gap-1 text-xs text-muted-foreground">From<Input type="date" bind:value={start} class="h-8 w-40" onchange={() => list.set('start_date', start)} /></label>
		<label class="grid gap-1 text-xs text-muted-foreground">To<Input type="date" bind:value={end} class="h-8 w-40" onchange={() => list.set('end_date', end)} /></label>
		<label class="flex h-8 items-center gap-1.5 text-xs text-muted-foreground" title="Cancelled entries are left out unless ticked; ticked, they show with their reversal">
			<input type="checkbox" checked={showCancelled} onchange={(e) => toggleCancelled(e.currentTarget.checked)} data-testid="ledger-show-cancelled" />Show cancelled
		</label>
	</div>
	<div class="flex gap-2"><ExportButtons {path} query={list.filters} /></div>
</div>
<div class="grid grid-cols-2 gap-3 border-b bg-muted/30 p-3 text-sm sm:grid-cols-4">
	<div><p class="text-xs text-muted-foreground">Opening balance</p><p class="font-semibold tabular-nums">{money(x.opening_balance)}</p></div>
	<div><p class="text-xs text-muted-foreground">Total debit</p><p class="font-semibold tabular-nums">{money(x.total_debit)}</p></div>
	<div><p class="text-xs text-muted-foreground">Total credit</p><p class="font-semibold tabular-nums">{money(x.total_credit)}</p></div>
	<div><p class="text-xs text-muted-foreground">Closing balance</p><p class="font-semibold tabular-nums" data-testid="ledger-closing">{money(x.closing_balance)}</p></div>
</div>
<div class="overflow-x-auto">
	<table class="table-base" data-testid="ledger-table">
		<thead>
			<tr><th>Date</th><th>Reference</th><th>Type</th><th>Description</th><th class="num">Debit</th><th class="num">Credit</th><th class="num">Balance</th><th>Due date</th><th>Status</th></tr>
		</thead>
		<tbody>
			<TableState loading={list.loading} error={list.error} empty={!list.items.length} colspan={9} emptyText="No transactions in this period." />
			{#each list.items as e, i (i + e.reference + e.transaction_type)}
				<tr class:opacity-60={e.status === 'CANCELLED'}>
					<td class="whitespace-nowrap">{fmtDate(e.date)}</td>
					<td class="whitespace-nowrap"><a class="text-primary hover:underline" href={href(e)}>{e.reference}</a></td>
					<td class="whitespace-nowrap">{e.transaction_type}</td>
					<td class="min-w-48 text-muted-foreground">{e.description}</td>
					<td class="num">{money(e.debit, true)}</td>
					<td class="num">{money(e.credit, true)}</td>
					<td class="num font-medium">{money(e.balance)}</td>
					<td class="whitespace-nowrap">{fmtDate(e.due_date)}</td>
					<td>{#if e.payment_status}<StatusBadge status={e.payment_status} />{/if}</td>
				</tr>
			{/each}
		</tbody>
	</table>
</div>
<Pagination page={list.page} totalPages={list.totalPages} count={list.count} pageSize={list.pageSize} onPage={list.setPage} onPageSize={list.setPageSize} />
<p class="px-3 pb-3 text-xs text-muted-foreground">
	{type === 'CUSTOMER' ? 'Debit = customer owes the business; Credit = payment received / credit.' : 'Credit = amount owed to the vendor; Debit = payment made / debit.'}
</p>
