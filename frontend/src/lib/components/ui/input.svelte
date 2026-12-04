<script lang="ts">
	import type { HTMLInputAttributes } from 'svelte/elements';
	import { cn } from '$lib/utils';
	import { calendar } from '$lib/stores/calendar.svelte';
	import BsDateInput from './bs-date-input.svelte';

	let { value = $bindable(), class: className, ref = $bindable(null), ...rest }: HTMLInputAttributes & { ref?: HTMLInputElement | null } = $props();
</script>

{#if rest.type === 'date' && calendar.system === 'BS'}
	<BsDateInput bind:value bind:ref class={className} {...rest} />
{:else}
	<input
		bind:this={ref}
		bind:value
		class={cn(
			'flex h-9 w-full min-w-0 rounded-lg border border-input bg-background px-3 py-1 text-sm shadow-xs transition-colors placeholder:text-muted-foreground focus-visible:border-primary focus-visible:outline-none focus-visible:ring-3 focus-visible:ring-ring/25 disabled:cursor-not-allowed disabled:opacity-60 aria-[invalid=true]:border-destructive aria-[invalid=true]:ring-destructive/30',
			className
		)}
		{...rest}
	/>
{/if}
