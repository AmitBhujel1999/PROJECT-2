import { expect, test, devices, request, type APIRequestContext, type Page, type Route } from '@playwright/test';
import { readFileSync, existsSync } from 'node:fs';
import { join, extname } from 'node:path';
import { gzipSync } from 'node:zlib';

/**
 * The phone away from the shop (online copy) makes a new vendor, item, purchase, vendor payment,
 * expense, journal voucher and contra. The screens run as if from mero-lekhapal.web.app; Firebase is
 * faked here: pages come from a local server (E2E_BASE_URL, signed in as admin, with demo data) and
 * the entries land in the fake outbox, checked at the end. Booking them on the PC is CloudTests.
 */
test.use({ ...devices['Pixel 7'] });

const SITE = 'https://mero-lekhapal.web.app';
const BUILD = join(process.cwd(), 'build-static');
const BOOK = 'testbook';
const UID = 'phone-1';
const TYPES: Record<string, string> = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.json': 'application/json', '.webmanifest': 'application/manifest+json', '.woff2': 'font/woff2' };

const outbox = new Map<string, any>();
let server: APIRequestContext;
let me: any;

const str = (v: string) => ({ stringValue: v });

async function serveSite(route: Route) {
	const url = new URL(route.request().url());
	let file = join(BUILD, decodeURIComponent(url.pathname));
	if (!existsSync(file) || url.pathname.endsWith('/')) file = join(BUILD, '200.html');
	try {
		await route.fulfill({ body: readFileSync(file), contentType: TYPES[extname(file)] ?? 'text/html' });
	} catch {
		await route.fulfill({ body: readFileSync(join(BUILD, '200.html')), contentType: 'text/html' });
	}
}

async function serveFirestore(route: Route) {
	const req = route.request();
	const url = new URL(req.url());
	const path = decodeURIComponent(url.pathname.split('/documents/')[1] ?? '');
	if (path === `books/${BOOK}`) {
		return route.fulfill({
			json: {
				fields: {
					name: str('Away Test'), entry: { booleanValue: true }, updated: { timestampValue: new Date().toISOString() },
					members: { mapValue: { fields: { [UID]: { mapValue: { fields: {
						me: str(JSON.stringify(me)), prefix: str('M1'), next_sale: { integerValue: '1' }, next_receipt: { integerValue: '1' }, next_queue: { integerValue: '1' }
					} } } } } }
				}
			}
		});
	}
	const view = path.match(/^books\/[^/]+\/views\/(.+)$/);
	if (view) {
		if (view[1].includes('~~')) return route.fulfill({ status: 404, json: {} });
		const api = view[1].replaceAll('~', '/') + '/';
		// The PC uploads whole lists (page_size=all, internal only); here: every page of 100.
		let r = await server.get(`/api/${api}?page_size=100`);
		if (!r.ok()) return route.fulfill({ status: 404, json: {} });
		const data = (await r.json()).data;
		for (let n = 2; data?.results && n <= (data.total_pages ?? 1); n++) {
			r = await server.get(`/api/${api}?page_size=100&page=${n}`);
			data.results.push(...(await r.json()).data.results);
		}
		return route.fulfill({ json: { fields: { z: str(gzipSync(JSON.stringify(data)).toString('base64')), parts: { integerValue: '1' } } } });
	}
	if (path === `books/${BOOK}/outbox` && req.method() === 'POST') {
		const id = url.searchParams.get('documentId')!;
		if (outbox.has(id)) return route.fulfill({ status: 409, json: {} });
		const f = JSON.parse(req.postData() ?? '{}').fields;
		outbox.set(id, { kind: f.kind.stringValue, body: JSON.parse(f.body.stringValue) });
		return route.fulfill({ json: { name: id } });
	}
	return route.fulfill({ status: 404, json: {} });
}

test.beforeAll(async () => {
	server = await request.newContext({ baseURL: process.env.E2E_BASE_URL });
	const csrf = await server.get('/api/auth/csrf/');
	expect(csrf.ok()).toBeTruthy();
	const token = (await server.storageState()).cookies.find((c) => c.name.endsWith('csrftoken'))!.value;
	const login = await server.post('/api/auth/login/', { data: { username: 'admin', password: 'Admin@12345' }, headers: { 'X-CSRFToken': token } });
	expect(login.ok()).toBeTruthy();
	await server.put('/api/settings/', { data: { date_system: 'BS' }, headers: { 'X-CSRFToken': token } });
	me = (await (await server.get('/api/auth/me/')).json()).data;
});

async function open(page: Page, path: string) {
	await page.goto(SITE + path);
	await expect(page.locator('h1:visible').first()).toBeVisible();
}

async function choose(page: Page, input: string, text: string, option: RegExp = new RegExp(text)) {
	const box = page.locator(input).first();
	await box.click();
	await box.fill(text);
	await page.getByRole('option', { name: option }).first().click();
}

async function saved(page: Page, text: RegExp) {
	await expect(page.getByTestId('toast-success').filter({ hasText: text }).first()).toBeVisible();
}

test('phone away from the shop: vendor, item, purchase, payment, expense, journal, contra', async ({ page }) => {
	await page.route(`${SITE}/**`, serveSite);
	await page.route('https://firestore.googleapis.com/**', serveFirestore);
	await page.route('https://securetoken.googleapis.com/**', (r) => r.fulfill({ json: { id_token: 'T', expires_in: '3600', refresh_token: 'R' } }));
	await page.addInitScript(([book, uid]) => localStorage.setItem('ml-cloud', JSON.stringify({ book, uid, refresh: 'R' })), [BOOK, UID]);

	// New vendor (from the vendors page).
	await open(page, '/vendors');
	await page.getByTestId('new-party').click();
	await page.fill('#pf-name', 'Away Vendor');
	await page.getByRole('button', { name: 'Create vendor' }).click();
	await saved(page, /Away Vendor saved on this phone/);
	await page.waitForTimeout(500);
	await page.screenshot({ path: 'test-results/away-vendors.png' });

	// New item.
	await open(page, '/products');
	await page.getByTestId('new-product').click();
	await page.fill('#p-name', 'Away Item');
	await page.fill('#p-sku', 'AWAY-1');
	await page.fill('#p-cost', '100');
	await page.fill('#p-price', '150');
	await page.getByRole('button', { name: 'Create product' }).click();
	await saved(page, /Away Item saved on this phone/);

	// Purchase from the new vendor of the new item, with a claim.
	await open(page, '/purchases/new');
	await choose(page, '#party', 'Away Vendor');
	await page.fill('#vendor-bill', 'AW-1');
	await choose(page, 'input[id^=item-]', 'Away', /Away Item/);
	await page.fill('[aria-label="Quantity row 1"]', '5');
	await expect(page.getByTestId('t-total')).toContainText('565.00');
	await page.screenshot({ path: 'test-results/away-purchase.png', fullPage: true });
	await page.getByTestId('save-doc').click();
	// Purchases go on to the next bill after saving.
	await saved(page, /AW-1 saved: Away Vendor, NPR 565\.00 \(on this phone/);

	// The purchases list shows it first; it opens as waiting.
	await open(page, '/purchases');
	await page.getByText('AW-1').first().click();
	await page.waitForURL(/\/purchases\/p-M1-Q-/);
	await expect(page.getByText(/Saved on this phone/).first()).toBeVisible();
	await page.screenshot({ path: 'test-results/away-purchase-detail.png', fullPage: true });

	// Vendor payment to the new vendor.
	await open(page, '/payments/new');
	await choose(page, '#pay-party', 'Away Vendor');
	await page.fill('#pay-amount', '200');
	await page.getByTestId('save-payment').click();
	await saved(page, /Payment M1-Q-\d+ saved on this phone/);

	// Expense.
	await open(page, '/expenses/new');
	await page.getByTestId('expense-category').selectOption({ index: 1 });
	await page.fill('#exp-desc', 'Tea for staff');
	await page.fill('#exp-amount', '100');
	await page.getByTestId('save-expense').click();
	await saved(page, /Expense saved on this phone/);
	await page.waitForURL(/\/expenses\/p-M1-Q-/);
	await expect(page.getByTestId('pending-status')).toContainText('Saved on this phone');
	await page.screenshot({ path: 'test-results/away-expense.png', fullPage: true });

	// Journal voucher naming the new vendor.
	await open(page, '/journal/new');
	await choose(page, '#jv-acc-0', 'Away Vendor');
	await page.fill('[aria-label="Debit line 1"]', '15');
	await choose(page, '#jv-acc-1', 'Cash', /Cash in Hand/);
	await page.fill('[aria-label="Credit line 2"]', '15');
	await page.getByTestId('save-jv').click();
	await saved(page, /Journal voucher saved on this phone/);
	await page.waitForURL(/\/journal\/p-M1-Q-/);
	await expect(page.getByTestId('pending-status')).toBeVisible();
	await page.screenshot({ path: 'test-results/away-journal.png', fullPage: true });

	// Contra: cash to bank.
	await open(page, '/cash-bank/contra/new');
	await page.locator('#contra-to').selectOption({ index: 1 });
	await page.fill('#contra-amount', '50');
	await page.getByTestId('save-contra').click();
	await saved(page, /Contra saved on this phone/);
	await page.waitForURL(/\/cash-bank\/contra\/p-M1-Q-/);

	// What reached Firebase: one entry each, in the phone's queue series, the new vendor/item by "p-" id.
	const kinds = [...outbox.entries()].map(([n, e]) => `${n} ${e.kind}`);
	expect(kinds).toEqual(['M1-Q-000001 vendor', 'M1-Q-000002 product', 'M1-Q-000003 purchase', 'M1-Q-000004 payment', 'M1-Q-000005 expense', 'M1-Q-000006 journal', 'M1-Q-000007 contra']);
	const purchase = outbox.get('M1-Q-000003').body;
	expect([purchase.party, purchase.items[0].product, purchase.vendor_bill_number]).toEqual(['p-M1-Q-000001', 'p-M1-Q-000002', 'AW-1']);
	expect(outbox.get('M1-Q-000006').body.lines[0].account).toBe('party:p-M1-Q-000001');
	await page.screenshot({ path: 'test-results/away-banner.png' });
});
