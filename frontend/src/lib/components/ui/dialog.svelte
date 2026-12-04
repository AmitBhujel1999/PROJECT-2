<script lang="ts">
	import { Dialog } from 'bits-ui';
	import type { Snippet } from 'svelte';
	import { X } from '@lucide/svelte';
	import { cn } from '$lib/utils';

	let {
		open = $bindable(false),
		title,
		description,
		class: className,
		children,
		footer
	}: { open?: boolean; title: string; description?: string; class?: string; children?: Snippet; footer?: Snippet } = $props();
</script>

<Dialog.Root bind:open>
	<Dialog.Portal>
		<Dialog.Overlay class="ui-overlay fixed inset-0 z-50" />
		<Dialog.Content
			class={cn(
				'fixed left-1/2 top-1/2 z-50 flex max-h-[92vh] w-[calc(100vw-1.5rem)] max-w-lg -translate-x-1/2 -translate-y-1/2 flex-col ui-dialog focus:outline-none',
				className
			)}
		>
			<div class="flex items-start justify-between gap-4 px-6 pb-3 pt-6">
				<div>
					<Dialog.Title class="text-lg font-semibold tracking-tight">{title}</Dialog.Title>
					{#if description}<Dialog.Description class="mt-0.5 text-sm text-muted-foreground">{description}</Dialog.Description>{/if}
				</div>
				<Dialog.Close class="rounded-full p-1.5 text-muted-foreground transition-colors hover:bg-destructive/10 hover:text-destructive" aria-label="Close">
					<X class="size-4" />
				</Dialog.Close>
			</div>
			<div class="overflow-y-auto px-6 pb-5 pt-1">{@render children?.()}</div>
			{#if footer}<div data-dialog-footer class="flex flex-wrap justify-end gap-2 rounded-b-2xl border-t bg-muted/50 px-6 py-3.5">{@render footer()}</div>{/if}
		</Dialog.Content>
	</Dialog.Portal>
</Dialog.Root>
