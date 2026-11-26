<script lang="ts">
	import PageHeader from '$lib/components/ui/page-header.svelte';
	import Card from '$lib/components/ui/card.svelte';

	const keys = [
		['Alt + C / A / T / D / R / H', 'Open the Company, Administration, Transactions, Display, Reports or Help menu'],
		['Esc', 'Close the open menu; otherwise go back (or to the Dashboard)'],
		['F2', 'Add a new record on list pages. On an entry screen F2 asks "Save?": press F2 again for Yes, Esc for No'],
		['F2 in a box', 'Presses OK / Save / Yes in any open box; Esc closes it'],
		['F5', 'New receipt (money received from a customer)'],
		['F6', 'New payment (money paid to a vendor)'],
		['F7', 'New journal voucher'],
		['F8', 'New sale invoice'],
		['F9', 'New purchase bill'],
		['F10', 'Calculator: in a number box, Enter puts the result into that box'],
		['Ctrl + L', 'Party ledger: choose a customer or vendor and a date range'],
		['Ctrl + P', 'Print the current page'],
		['Ctrl + K', 'Global search: products, parties, invoices, bills, receipts, payments, expenses'],
		['Tab / Shift + Tab', 'Move between fields and menu entries']
	];
</script>

<svelte:head><title>Keyboard Shortcuts · Mero Lekhapal</title></svelte:head>

<PageHeader title="Keyboard Shortcuts" description="Work without the mouse." back={{ href: '/dashboard', label: 'Dashboard' }} />

<Card bodyClass="p-0">
	<table class="table-base">
		<thead><tr><th class="w-64">Keys</th><th>Action</th></tr></thead>
		<tbody>
			{#each keys as [k, action] (k)}
				<tr><td class="font-mono text-xs font-semibold">{k}</td><td>{action}</td></tr>
			{/each}
		</tbody>
	</table>
</Card>
