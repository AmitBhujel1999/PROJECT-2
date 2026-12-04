// Dark mode before the first paint (choice saved by src/lib/stores/theme.svelte.ts).
try {
	if (localStorage.getItem('theme') === 'dark') {
		document.documentElement.classList.add('dark');
		document.documentElement.style.colorScheme = 'dark';
	}
} catch (e) {}
