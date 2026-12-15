/**
 * Tablet copy (the screens built into the Android app): works with no internet. Entries made on the
 * tablet wait here, in the tablet's own storage (the outbox), and the copy of the books is kept on the
 * tablet. Whenever the tablet can reach the computer (shop Wi-Fi, or Tailscale), a sync sends the
 * waiting entries (the computer books them, in order) and downloads every page that changed.
 * Firebase is not used, so there is no daily limit.
 */
import { ApiError } from '$lib/api/client';
import { cloudLink, forgetLoaded, keepPage, keptPage, offlineMode, saveLink, TABLET_BOOK } from './cloud';

export interface OutboxEntry {
	number: string;
	kind: string;
	/** The entry as the computer's API takes it, as JSON text. */
	body: string;
	created: string;
}

export interface LanStatus {
	syncing: boolean;
	/** When the last sync finished (ISO), on this tablet. */
	last: string;
	error: string;
	waiting: number;
}

const OUTBOX = (book: string) => `ml-lan-outbox-${book}`;
const LAST = (book: string) => `ml-lan-last-${book}`;
/** How long the computer may take to answer before the tablet counts as away from it. */
const TIMEOUT = 20_000;

// ---------------------------------------------------------------- entries waiting on the tablet

export function outbox(): OutboxEntry[] {
	const link = cloudLink();
	if (!link) return [];
	try {
		return JSON.parse(localStorage.getItem(OUTBOX(link.book)) ?? '[]') as OutboxEntry[];
	} catch {
		return [];
	}
}

function saveOutbox(list: OutboxEntry[]) {
	const link = cloudLink();
	if (!link) throw new ApiError(401, 'NOT_LINKED', 'This tablet is not linked.');
	try {
		localStorage.setItem(OUTBOX(link.book), JSON.stringify(list));
	} catch {
		throw new ApiError(507, 'STORAGE_FULL', "The tablet's storage is full. Nothing was saved. Free some space and try again.");
	}
}

/** Keep a new entry on the tablet; it is sent at the next sync. Throws when it could not be kept. */
export function addToOutbox(entry: OutboxEntry) {
	saveOutbox([...outbox(), entry]);
	notify();
	// Send at once when the computer is reachable; otherwise it waits.
	void lanSync().catch(() => undefined);
}

// ---------------------------------------------------------------- status for the screens

const listeners = new Set<(s: LanStatus) => void>();
let syncing = false;
let lastError = '';

export function lanStatus(): LanStatus {
	const link = cloudLink();
	return { syncing, last: link ? (localStorage.getItem(LAST(link.book)) ?? '') : '', error: lastError, waiting: outbox().length };
}

/** Called with the status now and after every change; returns a function that stops it. */
export function onLanStatus(fn: (s: LanStatus) => void): () => void {
	listeners.add(fn);
	fn(lanStatus());
	return () => listeners.delete(fn);
}

function notify() {
	const s = lanStatus();
	for (const fn of listeners) fn(s);
}

// ---------------------------------------------------------------- talking to the computer

/** The Android app's bridge: it makes the call from Java, so the browser's network rules do not apply. */
interface AppBridge {
	post?(id: string, url: string, body: string, token: string): void;
}
type Reply = { status: number; text: string };
const replies = new Map<string, (r: Reply) => void>();
if (typeof window !== 'undefined')
	(window as unknown as { __lanReply: (id: string, status: number, text: string) => void }).__lanReply = (id, status, text) => {
		replies.get(id)?.({ status, text });
		replies.delete(id);
	};

function viaApp(url: string, body: string, token: string): Promise<Reply> | null {
	const app = (window as unknown as { AccountingApp?: AppBridge }).AccountingApp;
	if (!app?.post) return null;
	const id = Math.random().toString(36).slice(2);
	return new Promise((resolve) => {
		replies.set(id, resolve);
		app.post!(id, url, body, token);
	});
}

async function call(server: string, path: string, body: unknown, token?: string): Promise<any> {
	const url = `${server.replace(/\/+$/, '')}/api/offline/${path}/`;
	const bridged = viaApp(url, JSON.stringify(body), token ?? '');
	if (bridged) {
		const r = await bridged;
		if (r.status === 0)
			throw new ApiError(0, 'NOT_REACHABLE', `Cannot reach the computer at ${server}. Connect to the shop Wi-Fi (or Tailscale), with Mero Lekhapal open on the computer.`);
		let j: any = null;
		try {
			j = JSON.parse(r.text);
		} catch {
			// not JSON
		}
		if (r.status >= 400 || !j?.success)
			throw new ApiError(r.status, j?.error?.code ?? 'SYNC_FAILED', j?.error?.message ?? `The computer answered ${r.status}.`, j?.error?.details);
		return j.data;
	}
	const abort = new AbortController();
	const timer = setTimeout(() => abort.abort(), TIMEOUT);
	let r: Response;
	try {
		r = await fetch(url, {
			method: 'POST',
			headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
			body: JSON.stringify(body),
			signal: abort.signal
		});
	} catch {
		throw new ApiError(0, 'NOT_REACHABLE', `Cannot reach the computer at ${server}. Connect to the shop Wi-Fi (or Tailscale), with Mero Lekhapal open on the computer.`);
	} finally {
		clearTimeout(timer);
	}
	const j = await r.json().catch(() => null);
	if (!r.ok || !j?.success)
		throw new ApiError(r.status, j?.error?.code ?? 'SYNC_FAILED', j?.error?.message ?? `The computer answered ${r.status}.`, j?.error?.details);
	return j.data;
}

/** Link this tablet with a user of the computer. Returns the companies to choose from when there are several. */
export async function linkTablet(server: string, username: string, password: string, device: string, company?: string): Promise<{ slug: string; name: string }[] | null> {
	const data = await call(server, 'link', { username, password, device, company });
	if (data.choose) return data.choose;
	const before = cloudLink();
	saveLink({ book: data.uid, uid: data.uid, refresh: '', server: server.replace(/\/+$/, ''), token: data.token });
	try {
		await lanSync(true);
	} catch (e) {
		saveLink(before);
		throw e;
	}
	return null;
}

/** The computer's address changed (new Wi-Fi address, or Tailscale): keep everything, use the new one. */
export function setServer(server: string) {
	const link = cloudLink();
	if (link) saveLink({ ...link, server: server.replace(/\/+$/, '') });
	lastError = '';
	notify();
}

let running: Promise<void> | null = null;

/**
 * Send the waiting entries and bring the copy up to date. Several calls at once share one sync.
 * Throws when the computer cannot be reached (the entries stay on the tablet).
 */
export function lanSync(strict = false): Promise<void> {
	if (!offlineMode && !strict) return Promise.resolve();
	if (!running)
		running = doSync().finally(() => {
			running = null;
			syncing = false;
			notify();
		});
	return running;
}

async function doSync(): Promise<void> {
	const link = cloudLink();
	if (!link?.server || !link.token) throw new ApiError(401, 'NOT_LINKED', 'This tablet is not linked.');
	syncing = true;
	notify();
	try {
		const sent = outbox();
		const data = await call(link.server, 'sync', { entries: sent }, link.token);
		// The computer has them now (booked, or listed as failed with the reason): off the tablet's outbox.
		const received = new Set<string>(data.received ?? []);
		saveOutbox(outbox().filter((e) => !received.has(e.number)));
		localStorage.setItem(TABLET_BOOK(link.book), JSON.stringify(data.book));

		// Download every page whose hash changed.
		const hashes: Record<string, string> = data.book.pages ?? {};
		const changed: string[] = [];
		for (const [id, hash] of Object.entries(hashes)) {
			const kept = await keptPage(`${link.book}/${id}`);
			if (!kept?.j || kept.hash !== hash) changed.push(id);
		}
		for (let i = 0; i < changed.length; i += 40) {
			const got = await call(link.server, 'pages', { ids: changed.slice(i, i + 40) }, link.token);
			for (const [id, p] of Object.entries(got as Record<string, { hash: string; json: string }>))
				await keepPage(`${link.book}/${id}`, p.hash, { j: p.json });
		}
		localStorage.setItem(LAST(link.book), new Date().toISOString());
		lastError = '';
		forgetLoaded();
	} catch (e) {
		lastError = e instanceof ApiError ? e.message : 'Sync failed.';
		throw e;
	}
}
