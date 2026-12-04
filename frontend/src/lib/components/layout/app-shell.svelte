<script lang="ts">
	import type { Snippet } from 'svelte';
	import { page } from '$app/state';
	import { goto } from '$app/navigation';
	import { DropdownMenu } from 'bits-ui';
	import { LogOut, KeyRound, UserRound, ChevronDown, Moon, Sun } from '@lucide/svelte';
	import { theme, toggleTheme } from '$lib/stores/theme.svelte';
	import { auth } from '$lib/stores/auth.svelte';
	import { calendar } from '$lib/stores/calendar.svelte';
	import { phone } from '$lib/stores/viewport.svelte';
	import { cn } from '$lib/utils';
	import { closeCompany, isDesktop } from '$lib/desktop';
	import { ask } from '$lib/stores/ask.svelte';
	import { MENUS, filterMenu, nepaliFiscalYear, type MenuLeaf } from './menu';
	import MenuTree from './menu-tree.svelte';
	import CloudBanner from './cloud-banner.svelte';
	import GlobalSearch from './global-search.svelte';
	import DateSystemDialog from './date-system-dialog.svelte';
	import LedgerDialog from './ledger-dialog.svelte';
	import CalculatorDialog from './calculator-dialog.svelte';
	import BottomNav from '$lib/components/mobile/bottom-nav.svelte';
	import { tableLabels } from '$lib/components/mobile/table-labels';

	let { children }: { children: Snippet } = $props();

	let openMenu = $state<string | null>(null);
	/** Menu names show only on the dashboard; elsewhere Alt+letter brings them back while a menu is open. */
	const showMenus = $derived(page.url.pathname === '/dashboard' || openMenu !== null);
	// Position in the browser history (SvelteKit keeps it in history.state); Esc goes back only to pages opened in the app.
	const historyIndex = () => Number((history.state as Record<string, unknown> | null)?.['sveltekit:history'] ?? 0);
	const firstIndex = historyIndex();
	let ledgerOpen = $state(false);
	let calcOpen = $state(false);
	let calcTarget = $state<HTMLInputElement | HTMLTextAreaElement | null>(null);

	/** Function keys that open an entry screen (Tally style). */
	const ENTRY_KEYS: Record<string, { href: string; perm: string }> = {
		F5: { href: '/receipts/new', perm: 'receipts.create' },
		F6: { href: '/payments/new', perm: 'payments.create' },
		F7: { href: '/journal/new', perm: 'journal.create' },
		F8: { href: '/sales/new', perm: 'sales.create' },
		F9: { href: '/purchases/new', perm: 'purchases.create' }
	};

	function openCalculator() {
		const el = document.activeElement;
		calcTarget = el instanceof HTMLTextAreaElement || (el instanceof HTMLInputElement && ['number', 'text', ''].includes(el.type)) ? el : null;
		calcOpen = true;
	}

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

	/** Menu letters are underlined only while Alt is held (as in Windows programs). */
	let altHeld = $state(false);
	function onKeyup(e: KeyboardEvent) {
		if (e.key === 'Alt' || !e.altKey) altHeld = false;
	}

	function onKeydown(e: KeyboardEvent) {
		if (phone.current) return;
		altHeld = e.key === 'Alt' || (e.altKey && !e.ctrlKey && !e.metaKey);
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
			if (dialogOpen() || typing(document.activeElement)) return;
			// Esc on the dashboard asks "Close this company?" (F2 = Yes, Esc = No).
			if (bare) {
				if (isDesktop())
					ask({ title: 'Close this company?', message: 'You will go back to the sign-in page, where you can choose a company.', yes: 'Close company', no: 'No' }).then(
						(ok) => ok && closeCompany()
					);
				return;
			}
			// Elsewhere Esc goes back to the page you were on before.
			if (historyIndex() > firstIndex) {
				history.back();
				return;
			}
			const back = document.querySelector<HTMLAnchorElement>('[data-back]');
			goto(back?.getAttribute('href') ?? '/dashboard');
			return;
		}
		if (e.key === 'F2' && !dialogOpen()) {
			// On an entry screen F2 asks "Save?" (F2 again = Yes, Esc = No); elsewhere it opens "new".
			e.preventDefault();
			if (e.repeat) return;
			const save = document.querySelector<HTMLElement>('[data-shortcut="save"]:not([disabled])');
			if (save) {
				const label = (save.textContent ?? '').replace(/\(F2\)/, '').trim();
				ask({ title: 'Save?', message: save.dataset.ask ?? `${label || 'Save'}?`, yes: 'Yes, save', no: 'No' }).then((ok) => {
					if (ok && save.isConnected && !(save as HTMLButtonElement).disabled) save.click();
				});
				return;
			}
			document.querySelector<HTMLElement>('[data-shortcut="add"], [data-testid^="new-"]')?.click();
			return;
		}
		if (e.key === 'F10' && !e.altKey && !e.ctrlKey) {
			e.preventDefault();
			if (!calcOpen && !dialogOpen()) openCalculator();
			return;
		}
		if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === 'l') {
			e.preventDefault();
			if (!dialogOpen()) ledgerOpen = true;
			return;
		}
		if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 'p') {
			e.preventDefault();
			if (!dialogOpen()) window.print();
			return;
		}
		const entry = ENTRY_KEYS[e.key];
		if (entry && !e.altKey && !e.ctrlKey && !e.shiftKey && !e.metaKey) {
			// Always stop the browser's own use of these keys (F5 reload, F7 caret browsing).
			e.preventDefault();
			if (dialogOpen()) return;
			if (!auth.can(entry.perm)) return;
			if (page.url.pathname !== entry.href) goto(entry.href);
		}
	}
	/** Sale / purchase entry: F2 saves there. */
	const entryPage = $derived(/^\/(sales|purchases)\/(new|\d+\/edit)/.test(page.url.pathname));
</script>

<svelte:window onkeydown={onKeydown} onkeyup={onKeyup} onblur={() => (altHeld = false)} onclick={() => (openMenu = null)} />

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
		<header class:show-keys={altHeld} class="menubar no-print sticky top-0 z-30 flex h-10 items-center gap-1 px-2 sm:px-3">
			<a href="/dashboard" class="mr-1 flex shrink-0 items-center gap-2 rounded px-1 py-0.5 text-[13px] font-semibold text-sidebar-foreground hover:bg-sidebar-accent" title="Dashboard" data-testid="home-link"
				><img src="/favicon.svg" alt="Mero Lekhapal" class="size-6 rounded" />{#if !showMenus}<span>Dashboard</span>{/if}</a
			>

			<nav class="flex items-center" class:hidden={!showMenus} aria-label="Main navigation" data-testid="menu-names">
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
					<DropdownMenu.Content align="end" sideOffset={6} class="z-50 w-52 rounded-xl border bg-background p-1.5 text-sm shadow-2xl">
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 data-highlighted:bg-muted" onSelect={() => goto('/profile')}>
							<UserRound class="size-4" /> Profile
						</DropdownMenu.Item>
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 data-highlighted:bg-muted" onSelect={() => goto('/profile?tab=password')}>
							<KeyRound class="size-4" /> Change password
						</DropdownMenu.Item>
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 data-highlighted:bg-muted" onSelect={toggleTheme} data-testid="theme-toggle">
							{#if theme.current === 'dark'}<Sun class="size-4" /> Light mode{:else}<Moon class="size-4" /> Dark mode{/if}
						</DropdownMenu.Item>
						<DropdownMenu.Separator class="my-1 h-px bg-border" />
						<DropdownMenu.Item class="flex cursor-pointer items-center gap-2 rounded px-2 py-1.5 text-destructive data-highlighted:bg-destructive/10" onSelect={logout} data-testid="logout">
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
							<span><b>F2</b> {entryPage ? 'Save' : 'Add'}</span><span><b>F5</b> Receipt</span><span><b>F6</b> Payment</span><span><b>F7</b> Journal</span><span><b>F8</b> Sale</span><span><b>F9</b> Purchase</span><span><b>F10</b> Calculator</span><span><b>Ctrl+L</b> Ledger</span><span><b>Ctrl+P</b> Print</span><span><b>Esc</b> Back</span><span><b>Alt</b>+letter Menu</span><span><b>Ctrl+K</b> Search</span>
						</div>
					</div>
				{/if}
			</div>
		</main>
		<LedgerDialog bind:open={ledgerOpen} />
		<CalculatorDialog bind:open={calcOpen} target={calcTarget} />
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
