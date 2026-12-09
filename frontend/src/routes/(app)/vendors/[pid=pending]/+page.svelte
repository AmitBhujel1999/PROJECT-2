<script lang="ts">
	import { page } from '$app/state';
	import PendingEntry from '$lib/components/cloud/pending-entry.svelte';
</script>

{#key page.params.pid}
	<PendingEntry api="vendors" id={page.params.pid ?? ''} back={{ href: '/vendors', label: 'Vendors' }} />
{/key}
