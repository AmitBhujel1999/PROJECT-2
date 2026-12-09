<script lang="ts">
	import { page } from '$app/state';
	import PendingEntry from '$lib/components/cloud/pending-entry.svelte';
</script>

{#key page.params.pid}
	<PendingEntry api="expenses" id={page.params.pid ?? ''} back={{ href: '/expenses', label: 'Expenses' }} />
{/key}
