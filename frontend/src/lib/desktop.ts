/** Bridge to the Windows desktop program (WebView2). Absent in a normal browser or the phone apps. */
type WebView = { postMessage(message: unknown): void };

function webview(): WebView | undefined {
	return (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview;
}

/**
 * Asks the desktop program to close its window, as its close button does: with a company open it
 * offers to close the company, on the sign-in page it offers to quit. Returns false outside the
 * desktop program.
 */
export function requestWindowClose(): boolean {
	const wv = webview();
	if (!wv) return false;
	wv.postMessage('close-window');
	return true;
}

/** True inside the Windows desktop program. */
export const isDesktop = () => !!webview();

/** Desktop program: close the company and go to the sign-in page, without asking again. */
export function closeCompany(): boolean {
	const wv = webview();
	if (!wv) return false;
	wv.postMessage('close-company');
	return true;
}
