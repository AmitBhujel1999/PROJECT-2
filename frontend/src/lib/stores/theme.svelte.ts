/**
 * Light or dark look. Saved on this device (localStorage "theme"); app.html applies it
 * before the first paint so the screen never flashes white in dark mode.
 */
export type Theme = 'light' | 'dark';

const KEY = 'theme';

function saved(): Theme {
	try {
		return localStorage.getItem(KEY) === 'dark' ? 'dark' : 'light';
	} catch {
		return 'light';
	}
}

export const theme = $state<{ current: Theme }>({ current: typeof window === 'undefined' ? 'light' : saved() });

export function applyTheme(t: Theme) {
	const root = document.documentElement;
	root.classList.toggle('dark', t === 'dark');
	root.style.colorScheme = t;
	document.querySelector('meta[name="theme-color"]')?.setAttribute('content', t === 'dark' ? '#0b0f0d' : '#0f172a');
}

export function setTheme(t: Theme) {
	theme.current = t;
	try {
		localStorage.setItem(KEY, t);
	} catch {
		// Private mode: the choice lasts until the page closes.
	}
	applyTheme(t);
}

export function toggleTheme() {
	setTheme(theme.current === 'dark' ? 'light' : 'dark');
}
