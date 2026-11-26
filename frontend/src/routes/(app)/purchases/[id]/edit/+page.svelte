<script lang="ts">
	import { page } from '$app/state';
	import DocumentEntry from '$lib/components/documents/document-entry.svelte';
</script>

<svelte:head><title>Edit purchase · Mero Lekhapal</title></svelte:head>
{#key page.params.id}
	<DocumentEntry kind="purchase" editId={Number(page.params.id)} />
{/key}
