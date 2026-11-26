<script lang="ts">
	import Dialog from '$lib/components/ui/dialog.svelte';
	import Button from '$lib/components/ui/button.svelte';
	import { evaluate, formatResult } from '$lib/utilities/calc';
	import { money } from '$lib/utilities/format';

	/**
	 * F10 calculator. Opened from a number box, Enter puts the result into that box
	 * (as if typed, so totals recalculate); opened elsewhere, Enter copies the result.
	 */
	let { open = $bindable(false), target = null }: { open?: boolean; target?: HTMLInputElement | HTMLTextAreaElement | null } = $props();

	let expr = $state('');
	let tape = $state<{ expr: string; result: string }[]>([]);
	let inputEl: HTMLInputElement | null = $state(null);
	const result = $derived(evaluate(expr));

	$effect(() => {
		if (open) {
			// Start from what is already in the box, so 1000 -> "1000*12" is quick.
			const v = target?.value?.trim() ?? '';
			expr = v && evaluate(v) !== null ? v : '';
			setTimeout(() => {
				inputEl?.focus();
				inputEl?.select();
			}, 50);
		}
	});

	function put(text: string) {
		expr += text;
		inputEl?.focus();
	}

	/** Writes the value the way typing would, so Svelte bindings and on:input handlers run. */
	function fill(el: HTMLInputElement | HTMLTextAreaElement, value: string) {
		const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
		Object.getOwnPropertyDescriptor(proto, 'value')?.set?.call(el, value);
		el.dispatchEvent(new Event('input', { bubbles: true }));
		el.dispatchEvent(new Event('change', { bubbles: true }));
	}

	async function use() {
		if (result === null) return;
		const text = formatResult(result);
		tape = [{ expr, result: text }, ...tape].slice(0, 6);
		if (target && target.isConnected && !target.disabled && !target.readOnly) {
			const el = target;
			open = false;
			// After the dialog gives focus back.
			setTimeout(() => {
				fill(el, text);
				el.focus();
				el.select?.();
			}, 60);
		} else {
			try {
				await navigator.clipboard.writeText(text);
			} catch {
				/* clipboard blocked: the result stays on screen */
			}
			expr = text;
		}
	}

	function onKeydown(e: KeyboardEvent) {
		if (e.key === 'Enter' || e.key === '=') {
			e.preventDefault();
			use();
		}
	}

	const KEYS = ['7', '8', '9', '/', '4', '5', '6', '*', '1', '2', '3', '-', '0', '.', '%', '+'];
</script>

<Dialog bind:open title="Calculator" description={target ? 'F10 · Enter puts the result into the box you were in.' : 'F10 · Enter copies the result.'} class="max-w-sm">
	<div class="grid gap-3">
		<input bind:this={inputEl} bind:value={expr} onkeydown={onKeydown} inputmode="decimal" autocomplete="off"
			class="h-11 w-full rounded-md border px-3 text-right font-mono text-lg tabular-nums focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring/60"
			placeholder="e.g. 1250*12+10%" aria-label="Calculation" data-testid="calc-input" />
		<p class="min-h-7 text-right text-xl font-bold tabular-nums" data-testid="calc-result">
			{#if result !== null}= {money(formatResult(result))}{:else if expr}<span class="text-sm font-normal text-muted-foreground">…</span>{/if}
		</p>
		<div class="grid grid-cols-4 gap-1.5">
			{#each KEYS as k (k)}
				<button type="button" class="h-10 rounded-md border bg-muted/40 font-mono text-base hover:bg-muted" onclick={() => put(k)}>{k === '*' ? '×' : k === '/' ? '÷' : k}</button>
			{/each}
			<button type="button" class="h-10 rounded-md border font-mono hover:bg-muted" onclick={() => put('(')}>(</button>
			<button type="button" class="h-10 rounded-md border font-mono hover:bg-muted" onclick={() => put(')')}>)</button>
			<button type="button" class="h-10 rounded-md border text-sm hover:bg-muted" onclick={() => (expr = expr.slice(0, -1))}>⌫</button>
			<button type="button" class="h-10 rounded-md border text-sm hover:bg-muted" onclick={() => (expr = '')}>C</button>
		</div>
		{#if tape.length}
			<div class="border-t pt-2 text-xs text-muted-foreground">
				{#each tape as t, i (i)}
					<button type="button" class="flex w-full justify-between rounded px-1 py-0.5 hover:bg-muted" onclick={() => (expr = t.result)}>
						<span class="truncate font-mono">{t.expr}</span><span class="tabular-nums">= {t.result}</span>
					</button>
				{/each}
			</div>
		{/if}
	</div>
	{#snippet footer()}
		<Button variant="outline" onclick={() => (open = false)}>Close</Button>
		<Button onclick={use} disabled={result === null} data-testid="calc-use">{target ? 'Use result' : 'Copy result'}</Button>
	{/snippet}
</Dialog>
