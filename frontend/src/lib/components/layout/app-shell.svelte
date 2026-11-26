<script lang="ts">
	import type { Snippet } from 'svelte';
	import { page } from '$app/state';
	import { goto } from '$app/navigation';
	import { DropdownMenu } from 'bits-ui';
	import { LogOut, KeyRound, UserRound, ChevronDown } from '@lucide/svelte';
	import { auth } from '$lib/stores/auth.svelte';
	import { calendar } from '$lib/stores/calendar.svelte';
	import { phone } from '$lib/stores/viewport.svelte';
	import { cn } from '$lib/utils';
	import { requestWindowClose } from '$lib/desktop';
	import { MENUS, filterMenu, nepaliFiscalYear, type MenuLeaf } from './menu';
	import MenuTree from './menu-tree.svelte';
	import CloudBanner from './cloud-banner.svelte';
	import GlobalSearch from './global-search.svelte';
	import DateSystemDialog from './date-system-dialog.svelte';
	import BottomNav from '$lib/components/mobile/bottom-nav.svelte';
	import { tableLabels } from '$lib/components/mobile/table-labels';

	let { children }: { children: Snippet } = $props();

	let openMenu = $state<string | null>(null);

	const menus = $derived(MENUS.map((m) => ({ ...m, items: filterMenu(m.items, (p) => auth.can(p)) })).filter((m) => m.items.length));
	// The dashboard keeps its own full-width layout; every other page sits in a window (desktop only).
	const bare = $derived(page.url.pathname === '/dashboard');
	// Entry forms have their own save bar on phones, so the bottom navigation steps aside.
	const entryForm = $derived(/\/new$/.test(page.url.pathname));
	const fiscalYear = $derived(nepaliFiscalYear());

	$effect(() => {
		calendar.system = auth.settings?.date_system === 'BS' ? 'BS' : 'AD';
	});
	const askDateSystem = $derived(auth.settings?.date_system === '' && auth.can('settings.manage'));

	const REPORTS = [
		{ href: '/reports/profit-loss', label: 'Profit & Loss', perm: 'reports.view' },
		{ href: '/reports/trial-balance', label: 'Trial Balance', perm: 'reports.view' },
		{ href: '/reports/balance-sheet', label: 'Balance Sheet', perm: 'reports.view' },
		{ href: '/reports/cash-flow', label: 'Cash Flow', perm: 'reports.view' },
		{ href: '/reports/day-book', label: 'Day Book', perm: 'reports.view' },
		{ href: '/reports/sales', label: 'Sales', perm: 'reports.view' },
		{ href: '/reports/purchases', label: 'Purchases', perm: 'reports.view' },
		{ href: '/reports/expenses', label: 'Expenses', perm: 'reports.view' },
		{ href: '/reports/stock', label: 'Stock', perm: 'inventory.view' },
		{ href: '/reports/product-profit', label: 'Product Profit', perm: 'reports.view' },
		{ href: '/reports/receivables', label: 'Receivables', perm: 'reports.view' },
		{ href: '/reports/payables', label: 'Payables', perm: 'reports.view' }
	];
	const reportTabs = $derived(page.url.pathname.startsWith('/reports/') ? REPORTS.filter((r) => auth.can(r.perm)) : []);

	$effect(() => {
		page.url.pathname;
		openMenu = null;
	});

	async function logout() {
		await auth.logout();
		goto('/login');
	}

	function pick(leaf: MenuLeaf) {
		openMenu = null;
		if (leaf.action === 'logout') logout();
	}

	function label(text: string, key: string) {
		const i = text.toLowerCase().indexOf(key);
		return { before: text.slice(0, i), key: text.slice(i, i + 1), after: text.slice(i + 1) };
	}

	const typing = (el: Element | null) => !!el && (el.matches('input, textarea, select, [contenteditable="true"]') || !!el.closest('[role="listbox"]'));
	const dialogOpen = () => !!document.querySelector('[role="dialog"], [role="alertdialog"]');

	function onKeydown(e: KeyboardEvent) {
		if (phone.current) return;
		if (e.altKey && !e.ctrlKey && !e.metaKey && /^[a-z]$/i.test(e.key)) {
			const menu = menus.find((m) => m.key === e.key.toLowerCase());
			if (menu) {
				e.preventDefault();
				openMenu = menu.label;
			}
			return;
		}
		if (e.key === 'Escape') {
			if (openMenu) {
				openMenu = null;
				return;
			}
			if (bare || dialogOpen() || typing(document.activeElement)) return;
			const back = document.querySelector<HTMLAnchorElement>('[data-back]');
			// Esc on the dashboard closes the company (desktop program asks first).
			if (!back && page.url.pathname === '/dashboard' && requestWindowClose()) return;
			goto(back?.getAttribute('href') ?? '/dashboard');
			return;
		}
		if (e.key === 'F2' && !dialogOpen()) {
			// On an entry screen F2 saves; elsewhere it opens "new".
			const add =
				document.querySelector<HTMLElement>('[data-shortcut="save"]:not([disabled])') ??
				document.querySelector<HTMLElement>('[data-shortcut="add"], [data-testid^="new-"]');
			if (add) {
				e.preventDefault();
				add.click();
			}
			return;
		}
		if (e.key === 'F5' && !dialogOpen()) {
			e.preventDefault();
			window.print();
		}
	}
	/** Sale / purchase entry: F2 saves there. */
	const entryPage = $derived(/^\/(sales|purchases)\/(new|\d+\/edit)/.test(page.url.pathname));
</script>

<svelte:window onkeydown={onKeydown} onclick={() => (openMenu = null)} />

{#if phone.current}
	<!-- Phone: page header becomes the top bar, navigation lives at the bottom -->
	<div class="m-shell flex min-h-screen flex-col" class:with-tabs={!entryForm}>
		<CloudBanner />
		<main class="workspace print-full flex-1 px-3" {@attach tableLabels}>
			{#if reportTabs.length}
				<div class="m-report-tabs no-print">
					{#each reportTabs as r (r.href)}
						<a href={r.href} class="m-chip" class:on={page.url.pathname === r.href}>{r.label}</a>
					{/each}
				</div>
			{/if}
			<div class="relative z-[1]">{@render children()}</div>
		</main>
		{#if !entryForm}<BottomNav />{/if}
	</div>
{:else}
	<div class="flex min-h-screen flex-col">
		<header class="menubar no-print sticky top-0 z-30 flex h-10 items-center gap-1 px-2 sm:px-3">
			<a href="/dashboard" class="mr-1 shrink-0" title="Dashboard"><img src="/favicon.svg" alt="Mero Lekhapal" class="size-6 rounded" /></a>

			<nav class="flex items-center" aria-label="Main navigation">
				{#each menus as menu (menu.label)}
					{@const l = label(menu.label, menu.key)}
					<div class="relative">
						<button
							type="button"
							class={cn('menubar-item', openMenu === menu.label && 'is-open')}
							aria-haspopup="true"
							aria-expanded={openMenu === menu.label}
							aria-keyshortcuts="Alt+{menu.key.toUpperCase()}"
							onclick={(e) => {
								e.stopPropagation();
								openMenu = openMenu === menu.label ? null : menu.label;
							}}
							onmouseenter={() => {
								if (openMenu) openMenu = menu.label;
							}}
						>{l.before}<u>{l.key}</u>{l.after}</button>
						{#if openMenu === menu.label}
							<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
							<div class="menu-panel" onclick={(e) => e.stopPropagation()}>
								<MenuTree nodes={menu.items} onPick={pick} />
							</div>
						{/if}
					</div>
				{/each}
			</nav>

			<div class="menubar-search ml-auto w-full max-w-xs min-w-0"><GlobalSearch /></div>

			<DropdownMenu.Root>
				<DropdownMenu.Trigger class="flex items-center gap-2 rounded-md px-2 py-1 text-sm text-white/90 hover:bg-white/10" data-testid="user-menu">
					<span class="grid size-6 place-items-center rounded-full bg-white/15 text-xs font-semibold text-white">
						{(auth.user?.display_name ?? '?').slice(0, 1).toUpperCase()}
					</span>
					<span class="hidden text-left leading-tight lg:block">
						<span class="block max-w-32 truncate text-xs font-medium">{auth.user?.display_name}</span>
						<span class="block text-[10px] text-white/60">{auth.user?.role}</span>
					</span>
					<ChevronDown class="size-4 text-white/60" />
				</DropdownMenu.Trigger>
				<DropdownMenu.Portal>
					<DropdownMenu.Content align="end" sideOffset={6} class="z-50 w-52 rounded-md border bg-background p-1 text-sm shadow-lg">
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 data-highlighted:bg-muted" onSelect={() => goto('/profile')}>
							<UserRound class="size-4" /> Profile
						</DropdownMenu.Item>
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 data-highlighted:bg-muted" onSelect={() => goto('/profile?tab=password')}>
							<KeyRound class="size-4" /> Change password
						</DropdownMenu.Item>
						<DropdownMenu.Separator class="my-1 h-px bg-border" />
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 text-destructive data-highlighted:bg-red-50" onSelect={logout} data-testid="logout">
							<LogOut class="size-4" /> Log out
						</DropdownMenu.Item>
					</DropdownMenu.Content>
				</DropdownMenu.Portal>
			</DropdownMenu.Root>
		</header>
		<CloudBanner />

		<main class="workspace print-full flex-1 px-3 pb-20 pt-3 sm:px-5 sm:pt-5">
			<div class="relative z-[1] mx-auto w-full max-w-[1600px]">
				{#if bare}
					{@render children()}
				{:else}
					<div class="window print-full">
						<div class="window-body">{@render children()}</div>
						<div class="window-keys no-print" aria-label="Keyboard shortcuts">
							<span><b>F2</b> {entryPage ? 'Save' : 'Add'}</span><span><b>F5</b> Print</span><span><b>Esc</b> Back</span><span><b>Alt</b>+letter Menu</span><span><b>Ctrl+K</b> Search</span>
						</div>
					</div>
				{/if}
			</div>
		</main>
		<footer class="status-line no-print">
			<p>
				{auth.settings?.business_name ?? 'Mero Lekhapal'}{#if auth.settings?.pan_vat_no}{` (PAN ${auth.settings.pan_vat_no})`}{/if}
				<span class="font-normal">· F.Y. {fiscalYear}</span>
			</p>
			{#if auth.settings?.address}<p class="text-xs font-normal">{auth.settings.address}</p>{/if}
		</footer>
	</div>
{/if}

{#if askDateSystem}<DateSystemDialog />{/if}
