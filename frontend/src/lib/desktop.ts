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

/**
 * Desktop program: the window's close button calls window.__mlAskClose('company' | 'quit') so the
 * question shows in the app's own dialog (F2 = Yes, Esc = No) instead of a Windows message box.
 */
export function installCloseQuestion(ask: (o: { title: string; message: string; yes: string; no: string }) => Promise<boolean>) {
	const wv = webview();
	if (!wv) return;
	let open = false;
	(window as unknown as { __mlAskClose?: (kind: string) => string }).__mlAskClose = (kind) => {
		if (open) return 'open';
		open = true;
		const company = kind === 'company';
		ask(
			company
				? { title: 'Close this company?', message: 'You will go back to the sign-in page, where you can choose a company.', yes: 'Close company', no: 'No' }
				: { title: 'Quit Mero Lekhapal?', message: 'You will need to sign in again next time.', yes: 'Quit', no: 'No' }
		).then((ok) => {
			open = false;
			if (ok) wv.postMessage(company ? 'close-company' : 'quit');
		});
		return 'ok';
	};
}
