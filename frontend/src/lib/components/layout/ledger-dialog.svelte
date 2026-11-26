<script lang="ts">
	import { goto } from '$app/navigation';
	import { auth } from '$lib/stores/auth.svelte';
	import { today } from '$lib/utilities/format';
	import { fiscalYears } from '$lib/utilities/nepali-date';
	import { SIDES } from '$lib/components/parties/config';
	import type { PartyType } from '$lib/types';
	import Dialog from '$lib/components/ui/dialog.svelte';
	import Button from '$lib/components/ui/button.svelte';
	import Input from '$lib/components/ui/input.svelte';
	import PartyPicker from '$lib/components/parties/party-picker.svelte';

	/** Ctrl+L: pick a customer or vendor and a date range, then open its ledger. */
	let { open = $bindable(false) }: { open?: boolean } = $props();

	let type = $state<PartyType>('CUSTOMER');
	let partyId = $state<number | null>(null);
	let label = $state('');
	const years = fiscalYears(today());
	// Current fiscal year by default.
	let start = $state(years[0]?.start ?? '');
	let end = $state(years[0]?.end ?? today());
	const fy = $derived(years.find((y) => y.start === start && y.end === end)?.label ?? '');
	function pickYear(label: string) {
		const y = years.find((x) => x.label === label);
		if (y) {
			start = y.start;
			end = y.end;
		}
	}
	let error = $state('');

	$effect(() => {
		if (open) {
			error = '';
			setTimeout(() => document.getElementById('ledger-dialog-party')?.focus(), 50);
		}
	});

	function setType(t: PartyType) {
		if (t === type) return;
		type = t;
		partyId = null;
		label = '';
	}

	function show() {
		if (!partyId) {
			error = `Select a ${SIDES[type].label.toLowerCase()}.`;
			return;
		}
		const q = new URLSearchParams({ party: String(partyId), name: label });
		if (start) q.set('start', start);
		if (end) q.set('end', end);
		open = false;
		goto(`${SIDES[type].ledgerRoute}?${q}`);
	}

	function onKeydown(e: KeyboardEvent) {
		// Enter outside the party list opens the ledger.
		if (e.key === 'Enter' && !(e.target as HTMLElement).closest('[role="combobox"], [role="listbox"]') && partyId) {
			e.preventDefault();
			show();
		}
	}
</script>

<Dialog bind:open title="Party ledger" description="Ctrl+L · choose a customer or vendor and the period.">
	<!-- svelte-ignore a11y_no_static_element_interactions -->
	<div class="grid gap-4" onkeydown={onKeydown}>
		<div class="inline-flex w-fit rounded-md border p-0.5 text-sm" role="tablist">
			{#each ['CUSTOMER', 'VENDOR'] as const as t (t)}
				<button type="button" role="tab" aria-selected={type === t}
					class="rounded px-3 py-1 {type === t ? 'bg-primary text-primary-foreground' : 'text-muted-foreground hover:bg-muted'}"
					onclick={() => setType(t)} data-testid="ledger-type-{t.toLowerCase()}">{SIDES[t].label}</button>
			{/each}
		</div>
		<div>
			<label for="ledger-dialog-party" class="mb-1 block text-sm font-medium">{SIDES[type].label}</label>
			{#key type}
				<PartyPicker {type} id="ledger-dialog-party" bind:value={partyId} bind:label onSelect={() => (error = '')} />
			{/key}
			{#if error}<p class="mt-1 text-sm text-destructive">{error}</p>{/if}
		</div>
		<label class="grid gap-1 text-sm font-medium">Fiscal year
			<select class="h-9 rounded-md border bg-background px-2 text-sm" value={fy} onchange={(e) => pickYear(e.currentTarget.value)} data-testid="ledger-dialog-fy">
				{#if fy === ''}<option value="">Custom dates</option>{/if}
				{#each years as y (y.label)}<option value={y.label}>F.Y. {y.label}</option>{/each}
			</select>
		</label>
		<div class="grid grid-cols-2 gap-3">
			<label class="grid gap-1 text-sm font-medium">From<Input type="date" bind:value={start} /></label>
			<label class="grid gap-1 text-sm font-medium">To<Input type="date" bind:value={end} /></label>
		</div>
		{#if !auth.can('ledgers.view')}<p class="text-sm text-destructive">You do not have access to ledgers.</p>{/if}
	</div>
	{#snippet footer()}
		<Button variant="outline" onclick={() => (open = false)}>Close</Button>
		<Button onclick={show} disabled={!auth.can('ledgers.view')} data-testid="ledger-show">Show ledger</Button>
	{/snippet}
</Dialog>
