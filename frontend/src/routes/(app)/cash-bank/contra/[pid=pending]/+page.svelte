<script lang="ts">
	import { page } from '$app/state';
	import PendingEntry from '$lib/components/cloud/pending-entry.svelte';
</script>

{#key page.params.pid}
	<PendingEntry api="cash-bank/contras" id={page.params.pid ?? ''} back={{ href: '/cash-bank/contra', label: 'Contra entries' }} />
{/key}
