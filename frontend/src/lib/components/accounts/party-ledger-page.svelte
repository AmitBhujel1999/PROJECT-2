<script lang="ts">
	import { page } from '$app/state';
	import { goto } from '$app/navigation';
	import type { PartyType } from '$lib/types';
	import AnyPartyPicker from '$lib/components/parties/any-party-picker.svelte';
	import LedgerView from '$lib/components/accounts/ledger-view.svelte';
	import PageHeader from '$lib/components/ui/page-header.svelte';
	import Card from '$lib/components/ui/card.svelte';

	/** Party ledger for customers and vendors alike: one picker, one page. */
	let { defaultType = 'CUSTOMER' }: { defaultType?: PartyType } = $props();

	const params = page.url.searchParams;
	let partyId = $state<number | null>(params.get('party') ? Number(params.get('party')) : null);
	let label = $state(params.get('name') ?? '');
	const urlType = params.get('type');
	let type = $state<PartyType>(urlType === 'VENDOR' || urlType === 'CUSTOMER' ? urlType : defaultType);
</script>

<svelte:head><title>Party Ledger · Mero Lekhapal</title></svelte:head>
<PageHeader title="Party Ledger" description="Customers and vendors. Derived from bills, invoices, receipts, payments and cancellations — balances are never edited manually." />
<Card class="mb-4">
	<div class="max-w-md">
		<label for="ledger-party" class="mb-1 block text-sm font-medium">Party</label>
		<AnyPartyPicker id="ledger-party" bind:value={partyId} bind:label
			onSelect={(p) => {
				if (p) type = p.type;
				goto(p ? `?party=${p.id}&type=${p.type}&name=${encodeURIComponent(p.name)}` : '?', { replaceState: true, keepFocus: true, noScroll: true });
			}} />
	</div>
</Card>
{#if partyId}
	{#key `${type}-${partyId}`}
		<Card bodyClass="p-0"><LedgerView {type} {partyId} /></Card>
	{/key}
{:else}
	<p class="py-10 text-center text-sm text-muted-foreground">Select a party to view.</p>
{/if}
