<script lang="ts">
	import { api } from '$lib/api/client';
	import type { Paginated, Party } from '$lib/types';
	import { SIDES } from './config';
	import Combobox from '$lib/components/ui/combobox.svelte';

	/** One list for customers and vendors together (party ledger). */
	let {
		value = $bindable(null),
		label = $bindable(''),
		id,
		invalid = false,
		onSelect
	}: { value?: number | null; label?: string; id: string; invalid?: boolean; onSelect?: (p: Party | null) => void } = $props();

	async function load(q: string) {
		const params = { search: q, is_active: 'true', page_size: 25 };
		const [c, v] = await Promise.all([
			api.get<Paginated<Party>>(`${SIDES.CUSTOMER.api}/`, params),
			api.get<Paginated<Party>>(`${SIDES.VENDOR.api}/`, params)
		]);
		return [...c.results, ...v.results].sort((a, b) => a.name.localeCompare(b.name));
	}
</script>

<Combobox {id} bind:value bind:label {load} {invalid} getLabel={(p: Party) => p.name} placeholder="Search party by name, phone, PAN…" {onSelect}>
	{#snippet item(p: Party)}
		<div class="flex items-center justify-between gap-3">
			<span class="font-medium">{p.name}</span>
			<span class="text-xs text-muted-foreground">{[SIDES[p.type].label, p.phone, p.pan_vat_no && `PAN ${p.pan_vat_no}`].filter(Boolean).join(' · ')}</span>
		</div>
	{/snippet}
</Combobox>
