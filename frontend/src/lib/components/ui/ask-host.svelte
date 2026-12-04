<script lang="ts">
	import { AlertDialog } from 'bits-ui';
	import Button from './button.svelte';
	import { asker, topDialog, dialogOkButton } from '$lib/stores/ask.svelte';
	import { phone } from '$lib/stores/viewport.svelte';

	let open = $derived(!!asker.current);

	/** F2 = OK / Yes in any open dialog (runs before every other key handler). */
	function onKeydown(e: KeyboardEvent) {
		if (e.key !== 'F2' || e.altKey || e.ctrlKey || e.metaKey) return;
		const dialog = topDialog();
		if (!dialog) return;
		e.preventDefault();
		e.stopImmediatePropagation();
		if (e.repeat) return;
		dialogOkButton(dialog)?.click();
	}

	$effect(() => {
		window.addEventListener('keydown', onKeydown, true);
		return () => window.removeEventListener('keydown', onKeydown, true);
	});
</script>

<AlertDialog.Root {open} onOpenChange={(o) => !o && asker.answer(false)}>
	<AlertDialog.Portal>
		<AlertDialog.Overlay class="ui-overlay fixed inset-0 z-[60]" />
		<AlertDialog.Content class="fixed left-1/2 top-1/2 z-[60] w-[calc(100vw-1.5rem)] max-w-md -translate-x-1/2 -translate-y-1/2 ui-dialog p-6 pt-7" data-testid="ask-dialog">
			{#if asker.current}
				<AlertDialog.Title class="text-lg font-semibold tracking-tight">{asker.current.title ?? 'Are you sure?'}</AlertDialog.Title>
				<AlertDialog.Description class="mt-2 whitespace-pre-line text-sm text-muted-foreground">{asker.current.message}</AlertDialog.Description>
				<div class="-mx-6 -mb-6 mt-6 flex justify-end gap-2 rounded-b-2xl border-t bg-muted/50 px-6 py-3.5">
					<Button variant="outline" onclick={() => asker.answer(false)} data-testid="ask-no">{asker.current.no ?? 'No'}{#if !phone.current} <span class="text-xs opacity-70">(Esc)</span>{/if}</Button>
					<Button variant={asker.current.destructive ? 'destructive' : 'default'} onclick={() => asker.answer(true)} data-shortcut="ok" data-testid="ask-yes">{asker.current.yes ?? 'Yes'}{#if !phone.current} <span class="text-xs opacity-70">(F2)</span>{/if}</Button>
				</div>
			{/if}
		</AlertDialog.Content>
	</AlertDialog.Portal>
</AlertDialog.Root>
