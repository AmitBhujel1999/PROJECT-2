<script lang="ts">
	import { page } from '$app/state';
	import { requestWindowClose } from '$lib/desktop';

	let { children } = $props();
	const wide = $derived(page.url.pathname.startsWith('/companies'));

	// Esc on the sign-in page quits the desktop program (it asks first).
	function onKeydown(e: KeyboardEvent) {
		if (e.key !== 'Escape' || e.defaultPrevented || page.url.pathname !== '/login') return;
		if (document.querySelector('[role="dialog"], [role="alertdialog"], [role="listbox"]')) return;
		if (requestWindowClose()) e.preventDefault();
	}
</script>

<svelte:window onkeydown={onKeydown} />
<div class="grid min-h-screen place-items-center bg-gradient-to-br from-[oklch(0.17_0.01_160)] via-[oklch(0.2_0.03_158)] to-[oklch(0.28_0.07_152)] p-4">
	{#if wide}
		<!-- Company setup: the page draws its own wide two-panel card. -->
		<div class="w-full max-w-5xl">{@render children()}</div>
	{:else}
		<div class="w-full max-w-sm">
			<div class="mb-6 text-center text-white">
				<img src="/favicon.svg" alt="" class="mx-auto mb-3 size-14 rounded-xl shadow-lg shadow-black/30" />
				<h1 class="text-xl font-semibold">Mero Lekhapal</h1>
				<p class="text-xs font-medium tracking-wide text-white/50 uppercase">Accounting &amp; Inventory</p>
				<p class="text-sm text-white/60">{page.url.pathname === '/link' ? 'Phone anywhere' : 'Sign in to continue'}</p>
			</div>
			<div class="rounded-xl border bg-background p-6 shadow-2xl">
				{@render children()}
			</div>
		</div>
	{/if}
</div>
