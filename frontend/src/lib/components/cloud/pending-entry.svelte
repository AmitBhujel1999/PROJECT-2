<script lang="ts">
	import { createQuery } from '@tanstack/svelte-query';
	import { api } from '$lib/api/client';
	import type { Summary } from '$lib/cloud/entry';
	import PageHeader from '$lib/components/ui/page-header.svelte';
	import Card from '$lib/components/ui/card.svelte';
	import Spinner from '$lib/components/ui/spinner.svelte';
	import { date as fmtDate } from '$lib/utilities/format';

	const shown = (v: string) => (/^\d{4}-\d{2}-\d{2}$/.test(v) ? fmtDate(v) : v);

	/**
	 * An entry made on a phone away from the shop (expense, journal, contra, new party or item) that the
	 * computer has not booked yet. Its real page exists once it is booked and the online copy is updated.
	 */
	let { api: apiPath, id, back }: { api: string; id: string; back: { href: string; label: string } } = $props();

	type Doc = { summary: Summary; pending_status: 'waiting' | 'booked' | 'failed'; pending_message?: string; booked_id?: number | null };
	const q = createQuery(() => ({ queryKey: [apiPath, id], queryFn: () => api.get<Doc>(`${apiPath}/${id}/`) }));
	const d = $derived(q.data);
</script>

{#if d}
	<PageHeader title="{d.summary.title} {d.summary.number}" description="Made on this phone" {back} />
	<p
		class="mb-4 rounded-md border px-4 py-2 text-sm {d.pending_status === 'failed'
			? 'border-red-200 bg-red-50 text-red-800'
			: d.pending_status === 'booked'
				? 'border-green-200 bg-green-50 text-green-800'
				: 'border-amber-200 bg-amber-50 text-amber-900'}"
		data-testid="pending-status"
	>
		{#if d.pending_status === 'waiting'}Saved on this phone. It is booked when the computer is next online, and then gets its own number.
		{:else if d.pending_status === 'booked'}Booked on the computer. It shows in the lists after the next upload.
		{:else}Could not be booked on the computer: {d.pending_message} Ask the shop to fix it and press Try again under Phone Anywhere.{/if}
	</p>
	<Card>
		<dl class="grid grid-cols-[8rem_1fr] gap-x-4 gap-y-2 p-4 text-sm sm:grid-cols-[10rem_1fr]">
			{#each d.summary.fields as [k, v] (k)}
				<dt class="text-muted-foreground">{k}</dt>
				<dd class="font-medium">{shown(v)}</dd>
			{/each}
		</dl>
		{#if d.summary.table}
			<div class="overflow-x-auto border-t">
				<table class="w-full text-sm">
					<thead>
						<tr>{#each d.summary.table.head as h, i (i)}<th class="px-4 py-2 text-left font-medium text-muted-foreground {i ? 'text-right' : ''}">{h}</th>{/each}</tr>
					</thead>
					<tbody>
						{#each d.summary.table.rows as r, n (n)}
							<tr class="border-t">{#each r as c, i (i)}<td class="px-4 py-2 {i ? 'text-right tabular-nums' : ''}">{c}</td>{/each}</tr>
						{/each}
					</tbody>
				</table>
			</div>
		{/if}
	</Card>
{:else if q.isError}
	<PageHeader title="Not found" {back} />
	<p class="text-sm text-muted-foreground">{q.error?.message}</p>
{:else}
	<div class="flex justify-center p-10"><Spinner /></div>
{/if}
