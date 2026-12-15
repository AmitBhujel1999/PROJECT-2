<script lang="ts">
	import { onMount } from 'svelte';
	import { CloudCheck } from '@lucide/svelte';
	import { cloudMode, loadBook, offlineMode } from '$lib/cloud/cloud';
	import { refreshPending, type Pending } from '$lib/cloud/entry';
	import { lanSync, onLanStatus, type LanStatus } from '$lib/cloud/lan';

	/** Online copy: shows how fresh the data is and that changes need the computer. */
	let updated = $state('');
	let pending = $state<Pending[]>([]);
	const waiting = $derived(pending.filter((p) => p.status === 'waiting').length);
	const failed = $derived(pending.filter((p) => p.status === 'failed'));
	let now = $state(Date.now());
	/** Safari/Chrome tab (not the home-screen app): suggest adding the online copy to the home screen. */
	let tip = $state(false);
	let lan = $state<LanStatus | null>(null);

	/** Tablet copy: sync now (button), then show what happened to the entries. */
	async function syncNow() {
		await lanSync().catch(() => undefined);
		pending = await refreshPending(true).catch(() => pending);
	}

	onMount(() => {
		if (!cloudMode) return;
		if (offlineMode) {
			// Sync at start, every 2 minutes while the screen is on, and when the tablet comes back.
			const stop = onLanStatus((s) => (lan = s));
			const run = () => {
				if (!document.hidden) void syncNow();
			};
			run();
			const tick = setInterval(() => (now = Date.now()), 30_000);
			const again = setInterval(run, 120_000);
			document.addEventListener('visibilitychange', run);
			window.addEventListener('online', run);
			return () => {
				stop();
				clearInterval(tick);
				clearInterval(again);
				document.removeEventListener('visibilitychange', run);
				window.removeEventListener('online', run);
			};
		}
		try {
			const standalone = matchMedia('(display-mode: standalone)').matches || (navigator as { standalone?: boolean }).standalone;
			const inApp = /AccountingApp/.test(navigator.userAgent);
			tip = !standalone && !inApp && localStorage.getItem('ml-home-tip') !== 'done';
		} catch {
			tip = false;
		}
		// Each check is a Firestore read, and the free plan's daily reads are shared by every phone and
		// the PC: check every few minutes, and only while the screen is in front of the user.
		let last = 0;
		const refresh = async () => {
			if (document.hidden || Date.now() - last < 60_000) return;
			last = Date.now();
			try {
				const b = await loadBook(true);
				updated = b?.updated ?? '';
				pending = await refreshPending(true, b);
			} catch {
				// Offline or over the daily limit: try again at the next check.
			}
		};
		refresh();
		const tick = setInterval(() => (now = Date.now()), 30_000);
		const reload = setInterval(refresh, 300_000);
		const onShow = () => refresh();
		document.addEventListener('visibilitychange', onShow);
		return () => {
			clearInterval(tick);
			clearInterval(reload);
			document.removeEventListener('visibilitychange', onShow);
		};
	});

	const ago = $derived.by(() => {
		const at = offlineMode ? (lan?.last ?? '') : updated;
		if (!at) return '';
		const mins = Math.round((now - new Date(at).getTime()) / 60000);
		if (mins < 1) return 'just now';
		if (mins < 60) return `${mins} min ago`;
		const hours = Math.round(mins / 60);
		return hours < 48 ? `${hours} h ago` : new Date(at).toLocaleDateString();
	});
</script>

{#if offlineMode}
	<div class="no-print flex items-center justify-center gap-2 bg-amber-100 px-3 py-1.5 text-center text-xs text-amber-900">
		<CloudCheck class="size-3.5 shrink-0" />
		<a href="/link" class="flex-1">
			Tablet copy · {lan?.syncing ? 'syncing…' : ago ? `synced ${ago}` : 'not synced yet'}{lan?.waiting
				? ` · ${lan.waiting} ${lan.waiting === 1 ? 'entry' : 'entries'} to send`
				: ''}
		</a>
		<button type="button" class="rounded bg-amber-200 px-2 py-0.5 font-medium" disabled={lan?.syncing} onclick={syncNow}>Sync</button>
	</div>
	{#if lan?.error && lan.waiting}
		<a href="/link" class="no-print block bg-amber-50 px-3 py-1 text-center text-[11px] text-amber-900">
			Not connected to the computer. Entries are kept on this tablet and sent at the next sync.
		</a>
	{/if}
	{#each failed as f (f.number)}
		<div class="no-print block bg-red-100 px-3 py-1.5 text-center text-xs text-red-800">
			{f.number} could not be booked: {f.message} Fix it on the computer.
		</div>
	{/each}
{:else if cloudMode}
	<a href="/link" class="no-print flex items-center justify-center gap-2 bg-amber-100 px-3 py-1.5 text-center text-xs text-amber-900">
		<CloudCheck class="size-3.5 shrink-0" />
		<span>Online copy{ago ? ` · updated ${ago}` : ''}{waiting ? ` · ${waiting} ${waiting === 1 ? 'entry' : 'entries'} waiting for the computer` : ''}</span>
	</a>
	{#if tip}
		<div class="no-print flex items-center gap-2 bg-blue-50 px-3 py-2 text-xs text-blue-900">
			<span class="flex-1">
				Open your books anywhere: tap <b>Share</b> → <b>Add to Home Screen</b> on this page (mero-lekhapal.web.app). It works even when the computer is off.
			</span>
			<button type="button" class="rounded px-2 py-1 font-medium hover:bg-blue-100" onclick={() => { tip = false; try { localStorage.setItem('ml-home-tip', 'done'); } catch {} }}>OK</button>
		</div>
	{/if}
	{#each failed as f (f.number)}
		<a href="/{f.kind === 'sale' ? 'sales' : 'receipts'}/p-{f.number}" class="no-print block bg-red-100 px-3 py-1.5 text-center text-xs text-red-800">
			{f.number} could not be booked: {f.message} Ask the shop to fix it on the computer.
		</a>
	{/each}
{/if}
