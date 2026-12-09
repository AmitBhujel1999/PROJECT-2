<script lang="ts">
	import { page } from '$app/state';
	import PendingEntry from '$lib/components/cloud/pending-entry.svelte';
</script>

{#key page.params.pid}
	<PendingEntry api="customers" id={page.params.pid ?? ''} back={{ href: '/customers', label: 'Customers' }} />
{/key}
