<script lang="ts">
	import { onMount } from 'svelte';
	import { goto } from '$app/navigation';
	import { ApiError } from '$lib/api/client';
	import { cloudLink, loadBook, saveLink, type Book } from '$lib/cloud/cloud';
	import { lanSync, linkTablet, onLanStatus, outbox, setServer, type LanStatus } from '$lib/cloud/lan';
	import { ask } from '$lib/stores/ask.svelte';
	import { auth } from '$lib/stores/auth.svelte';
	import Button from '$lib/components/ui/button.svelte';

	/**
	 * Tablet copy (Android app): link this tablet to the computer once (shop Wi-Fi or Tailscale), with a
	 * username and password; afterwards it works without internet and syncs whenever it reaches the computer.
	 */
	const LAST_SERVER = 'ml-lan-server';
	/** The Android app: back to its start screen (open the computer directly, or the online copy). */
	const appBridge = typeof window !== 'undefined' ? (window as unknown as { AccountingApp?: { changeServer(): void } }).AccountingApp : undefined;
	let book = $state<Book | null>(null);
	let linked = $state(false);
	let busy = $state(false);
	let error = $state('');
	let server = $state('');
	let username = $state('');
	let password = $state('');
	let companies = $state<{ slug: string; name: string }[] | null>(null);
	let company = $state('');
	let lan = $state<LanStatus | null>(null);

	function deviceName(): string {
		const android = navigator.userAgent.match(/Android[^;]*;\s*([^;)]+)/);
		return android ? android[1].replace(/Build.*/, '').trim() : 'Tablet';
	}

	/** "192.168.1.74:4173" or "http://192.168.1.74:4173" -> "http://192.168.1.74:4173" (port 4173 when left out). */
	function address(value: string): string {
		let v = value.trim().replace(/\/+$/, '');
		if (!/^https?:\/\//.test(v)) v = 'http://' + v;
		if (!/:\d+$/.test(v.replace(/^https?:\/\//, ''))) v += ':4173';
		return v;
	}

	onMount(() => {
		const stop = onLanStatus((s) => (lan = s));
		const link = cloudLink();
		server = link?.server ?? localStorage.getItem(LAST_SERVER) ?? 'http://192.168.1.74:4173';
		linked = !!link?.token;
		if (linked) loadBook(true).then((b) => (book = b));
		return stop;
	});

	async function link(e: SubmitEvent) {
		e.preventDefault();
		error = '';
		busy = true;
		try {
			const at = address(server);
			localStorage.setItem(LAST_SERVER, at);
			const choose = await linkTablet(at, username.trim(), password, deviceName(), company || undefined);
			if (choose) {
				companies = choose;
				company = choose[0]?.slug ?? '';
				error = 'Choose the company for this tablet, then press Link again.';
				return;
			}
			password = '';
			await open();
		} catch (err) {
			error = err instanceof ApiError ? err.message : 'Linking failed. Try again.';
		} finally {
			busy = false;
		}
	}

	async function open() {
		await auth.load();
		goto('/dashboard', { replaceState: true });
	}

	async function syncNow() {
		error = '';
		setServer(address(server));
		localStorage.setItem(LAST_SERVER, address(server));
		try {
			await lanSync();
			book = await loadBook(true);
		} catch (err) {
			error = err instanceof ApiError ? err.message : 'Sync failed.';
		}
	}

	async function unlink() {
		const left = outbox().length;
		const message = left
			? `${left} ${left === 1 ? 'entry has' : 'entries have'} not reached the computer yet and will be LOST. Sync first on the shop Wi-Fi.`
			: 'You will need the computer to link it again.';
		if (!(await ask({ title: 'Unlink this tablet?', message, yes: 'Unlink', destructive: true }))) return;
		saveLink(null);
		auth.user = null;
		book = null;
		linked = false;
	}

	function ago(iso: string): string {
		if (!iso) return 'never';
		const mins = Math.round((Date.now() - new Date(iso).getTime()) / 60000);
		if (mins < 1) return 'just now';
		if (mins < 60) return `${mins} min ago`;
		const hours = Math.round(mins / 60);
		return hours < 48 ? `${hours} h ago` : new Date(iso).toLocaleString();
	}
</script>

{#if linked}
	<h2 class="mb-1 text-base font-semibold">{book?.name ?? 'Tablet copy'}</h2>
	<p class="mb-3 text-sm text-muted-foreground">
		Works without internet. Signed in as <b>{book?.me?.display_name ?? book?.me?.username ?? '…'}</b><br />
		Last sync with the computer: {ago(lan?.last ?? '')}<br />
		{#if lan?.waiting}<b>{lan.waiting} {lan.waiting === 1 ? 'entry' : 'entries'}</b> on this tablet, sent at the next sync.{/if}
	</p>
	{#if error}<p class="mb-3 rounded-md bg-amber-50 px-3 py-2 text-sm text-amber-900" role="alert">{error}</p>{/if}
	<label class="mb-1 block text-xs font-medium text-muted-foreground" for="server">Computer address (shop Wi-Fi or Tailscale)</label>
	<input id="server" class="mb-3 h-11 w-full rounded-md border bg-background px-3 font-mono" bind:value={server} autocomplete="off" />
	<div class="grid gap-2">
		<Button class="w-full" onclick={open}>Open</Button>
		<Button variant="outline" class="w-full" disabled={lan?.syncing} onclick={syncNow}>{lan?.syncing ? 'Syncing…' : 'Sync now'}</Button>
		<Button variant="outline" class="w-full" onclick={unlink}>Unlink this tablet</Button>
		{#if appBridge}<Button variant="ghost" class="w-full" onclick={() => appBridge?.changeServer()}>Other ways to open (computer, online copy)</Button>{/if}
	</div>
{:else}
	<h2 class="mb-1 text-base font-semibold">Link this tablet</h2>
	<p class="mb-3 text-sm text-muted-foreground">
		Once only, while the tablet can reach the computer (same Wi-Fi, or Tailscale on both). After that it works without
		internet and sends its entries whenever it is back.
	</p>
	{#if error}<p class="mb-3 rounded-md bg-red-50 px-3 py-2 text-sm text-red-700" role="alert">{error}</p>{/if}
	<form class="grid gap-3" onsubmit={link}>
		<label class="grid gap-1 text-sm">
			<span class="text-xs font-medium text-muted-foreground">Computer address (shown in Mero Lekhapal's window title)</span>
			<input class="h-11 rounded-md border bg-background px-3 font-mono" bind:value={server} autocomplete="off" required />
		</label>
		{#if companies}
			<label class="grid gap-1 text-sm">
				<span class="text-xs font-medium text-muted-foreground">Company</span>
				<select class="h-11 rounded-md border bg-background px-3" bind:value={company}>
					{#each companies as c (c.slug)}<option value={c.slug}>{c.name}</option>{/each}
				</select>
			</label>
		{/if}
		<label class="grid gap-1 text-sm">
			<span class="text-xs font-medium text-muted-foreground">Username</span>
			<input class="h-11 rounded-md border bg-background px-3" bind:value={username} autocomplete="username" autocapitalize="none" required />
		</label>
		<label class="grid gap-1 text-sm">
			<span class="text-xs font-medium text-muted-foreground">Password</span>
			<input class="h-11 rounded-md border bg-background px-3" type="password" bind:value={password} autocomplete="current-password" required />
		</label>
		<Button type="submit" class="w-full" disabled={busy}>{busy ? 'Linking… (first copy can take a minute)' : 'Link'}</Button>
	</form>
	{#if appBridge}
		<Button variant="ghost" class="mt-2 w-full" onclick={() => appBridge?.changeServer()}>Other ways to open (computer, online copy)</Button>
	{/if}
{/if}
