import { goto } from '$app/navigation';
import type { BeforeNavigate } from '@sveltejs/kit';

export type AskOptions = { title?: string; message: string; yes?: string; no?: string; destructive?: boolean };

type Pending = AskOptions & { resolve: (ok: boolean) => void };

/** One Yes / No question at a time, shown by AskHost (F2 = Yes, Esc = No). */
class AskState {
	current = $state<Pending | null>(null);

	ask(opts: AskOptions | string): Promise<boolean> {
		const o = typeof opts === 'string' ? { message: opts } : opts;
		this.current?.resolve(false);
		return new Promise((resolve) => (this.current = { ...o, resolve }));
	}

	answer(ok: boolean) {
		const c = this.current;
		this.current = null;
		c?.resolve(ok);
	}
}

export const asker = new AskState();
export const ask = (opts: AskOptions | string) => asker.ask(opts);

let leaving = false;
/**
 * Use inside beforeNavigate: when `dirty`, stop the move, ask, and go on if the user says Yes.
 * Closing the window itself still uses the browser's own prompt.
 */
export function askBeforeLeaving(nav: BeforeNavigate, dirty: boolean, message: string) {
	if (!dirty || leaving) return;
	if (nav.type === 'leave' || !nav.to) {
		nav.cancel();
		return;
	}
	const url = nav.to.url;
	nav.cancel();
	ask({ title: 'Leave this page?', message, yes: 'Leave', no: 'Stay' }).then((ok) => {
		if (!ok) return;
		leaving = true;
		goto(url).finally(() => (leaving = false));
	});
}

/** Topmost open dialog on the screen, if any. */
export function topDialog(): HTMLElement | null {
	const all = document.querySelectorAll<HTMLElement>('[role="dialog"], [role="alertdialog"]');
	return all.length ? all[all.length - 1] : null;
}

/** The button F2 presses in a dialog: one marked data-shortcut="ok", else the last button in its footer. */
export function dialogOkButton(dialog: HTMLElement): HTMLButtonElement | null {
	const marked = dialog.querySelector<HTMLButtonElement>('[data-shortcut="ok"]');
	if (marked) return marked.disabled ? null : marked;
	const footer = dialog.querySelector('[data-dialog-footer]');
	const buttons = footer ? [...footer.querySelectorAll<HTMLButtonElement>('button')] : [];
	const last = buttons[buttons.length - 1];
	return last && !last.disabled ? last : null;
}
