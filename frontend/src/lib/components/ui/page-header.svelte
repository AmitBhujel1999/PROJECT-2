<script lang="ts">
	import type { Snippet } from 'svelte';
	import { page } from '$app/state';
	import { ChevronLeft, Search } from '@lucide/svelte';
	import { phone } from '$lib/stores/viewport.svelte';

	let { title, description, actions, back }: { title: string; description?: string; actions?: Snippet; back?: { href: string; label: string } } = $props();
</script>

<div class="page-header mb-4 flex flex-wrap items-end justify-between gap-3">
	{#if phone.current}
		<!-- Phone top bar: back chevron, title, search -->
		<div class="flex w-full items-center gap-2">
			{#if back}
				<a href={back.href} data-back class="back-button no-print -ml-1 flex items-center gap-0.5 rounded-lg py-1 pl-1 pr-2 text-sm font-medium" aria-label="Back to {back.label}"><ChevronLeft class="size-5" />Back</a>
			{:else}
				<img src="/favicon.svg" alt="" class="size-6 shrink-0 rounded" />
			{/if}
			<div class="min-w-0 flex-1">
				<h1 class="truncate font-semibold tracking-tight">{title}</h1>
				{#if description}<p class="truncate">{description}</p>{/if}
			</div>
			{#if page.url.pathname !== '/search'}
				<a href="/search" class="no-print rounded p-1.5 text-white/80" aria-label="Search"><Search class="size-5" /></a>
			{/if}
		</div>
		{#if actions}<div class="no-print flex w-full flex-wrap items-center gap-1.5">{@render actions()}</div>{/if}
	{:else}
		<div class="min-w-0">
			{#if back}
				<a href={back.href} data-back class="back-button no-print mb-2 inline-flex items-center gap-1 rounded-lg border py-1 pl-1.5 pr-3 text-sm font-medium" title="Back to {back.label} (Esc)" aria-label="Back to {back.label}"
						><ChevronLeft class="size-4" />Back</a
					>
			{/if}
			<h1 class="truncate text-xl font-semibold tracking-tight sm:text-2xl">{title}</h1>
			{#if description}<p class="mt-0.5 text-sm text-muted-foreground">{description}</p>{/if}
		</div>
		{#if actions}<div class="no-print flex flex-wrap items-center gap-2">{@render actions()}</div>{/if}
	{/if}
</div>
