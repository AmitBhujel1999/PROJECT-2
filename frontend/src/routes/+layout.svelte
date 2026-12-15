<script lang="ts">
	import '../app.css';
	import { QueryClient, QueryClientProvider } from '@tanstack/svelte-query';
	import { beforeNavigate, goto } from '$app/navigation';
	import { page, updated } from '$app/state';
	import { onUnauthorized } from '$lib/api/client';
	import { cloudMode } from '$lib/cloud/cloud';
	import { auth } from '$lib/stores/auth.svelte';
	import { theme, applyTheme } from '$lib/stores/theme.svelte';
	import Toaster from '$lib/components/ui/toaster.svelte';
	import AskHost from '$lib/components/ui/ask-host.svelte';
	import { ask } from '$lib/stores/ask.svelte';
	import { installCloseQuestion } from '$lib/desktop';
	import { onMount } from 'svelte';

	let { children } = $props();

	$effect(() => applyTheme(theme.current));
	onMount(() => installCloseQuestion(ask));

	const queryClient = new QueryClient({
		defaultOptions: { queries: { staleTime: 30_000, refetchOnWindowFocus: false, retry: 1 } }
	});

	// Online copy: a phone still running older screens loads the new ones at the next screen change
	// (older screens may cost far more Firestore reads).
	beforeNavigate(({ willUnload, to }) => {
		if (cloudMode && updated.current && !willUnload && to?.url) location.href = to.url.href;
	});

	onUnauthorized(() => {
		auth.user = null;
		const path = page.url.pathname;
		if (cloudMode) {
			if (path !== '/link') goto('/link');
			return;
		}
		if (!['/login', '/forgot-password', '/reset-password'].includes(path)) {
			goto(`/login?next=${encodeURIComponent(path + page.url.search)}`);
		}
	});
</script>

<QueryClientProvider client={queryClient}>
	{@render children()}
</QueryClientProvider>
<Toaster />
<AskHost />
