import { expect, test, devices, request, type APIRequestContext, type Page, type Route } from '@playwright/test';
import { readFileSync, existsSync } from 'node:fs';
import { join, extname } from 'node:path';

/**
 * Tablet copy (screens built into the Android app, https://appassets.androidplatform.net): link with the
 * computer (E2E_BASE_URL, a server started with --cloud and demo data), lose the connection, make a vendor,
 * an item and a purchase on the tablet, then get the connection back and sync: the computer books them.
 */
test.use({
	...devices['Galaxy Tab S4'],
	// The Android app calls the computer from Java (no browser network checks); the test page uses fetch.
	launchOptions: { args: ['--disable-features=LocalNetworkAccessChecks,PrivateNetworkAccessSendPreflights,PrivateNetworkAccessRespectPreflightResults'] }
});

const SITE = 'https://appassets.androidplatform.net';
const BUILD = join(process.cwd(), 'build-static');
const PC = process.env.E2E_BASE_URL!;
const TYPES: Record<string, string> = { '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.html': 'text/html', '.svg': 'image/svg+xml', '.png': 'image/png', '.json': 'application/json', '.webmanifest': 'application/manifest+json', '.woff2': 'font/woff2' };

let server: APIRequestContext;
let offline = false;

/** As the Android app serves its built-in screens: files from the build, the app page for any route, and
 * the page's connect-src widened to reach the computer (the app does the same). */
async function serveApp(route: Route) {
	const url = new URL(route.request().url());
	let file = join(BUILD, decodeURIComponent(url.pathname));
	if (!existsSync(file) || url.pathname.endsWith('/')) file = join(BUILD, '200.html');
	const type = TYPES[extname(file)] ?? 'text/html';
	let body: Buffer | string = readFileSync(file);
	if (type === 'text/html') body = body.toString('utf8').replace("connect-src 'self'", "connect-src 'self' http: https:");
	await route.fulfill({ body, contentType: type });
}

test.beforeAll(async () => {
	server = await request.newContext({ baseURL: PC });
	await server.get('/api/auth/csrf/');
	const token = (await server.storageState()).cookies.find((c) => c.name.endsWith('csrftoken'))!.value;
	const login = await server.post('/api/auth/login/', { data: { username: 'admin', password: 'Admin@12345' }, headers: { 'X-CSRFToken': token } });
	expect(login.ok()).toBeTruthy();
	await server.put('/api/settings/', { data: { date_system: 'BS' }, headers: { 'X-CSRFToken': token } });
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

test('tablet: link, work with no connection, sync when back', async ({ page }) => {
	await page.route(`${SITE}/**`, serveApp);
	// "No Wi-Fi": calls to the computer fail while offline is set.
	await page.route(`${PC}/api/offline/**`, (route) => (offline ? route.abort('internetdisconnected') : route.continue()));

	// Link once, with the computer reachable.
	await page.goto(SITE + '/link');
	await page.getByLabel(/Computer address/).fill(PC);
	await page.getByLabel('Username').fill('admin');
	await page.getByLabel('Password').fill('Admin@12345');
	await page.getByRole('button', { name: 'Link' }).click();
	await page.waitForURL(/\/dashboard/, { timeout: 90_000 });
	await expect(page.getByText(/Tablet copy · synced/)).toBeVisible();
	await page.screenshot({ path: 'test-results/tablet-linked.png' });

	// Away from the shop.
	offline = true;

	await open(page, '/vendors');
	await page.getByTestId('new-party').click();
	await page.fill('#pf-name', 'Tablet Vendor');
	await page.getByRole('button', { name: 'Create vendor' }).click();
	await saved(page, /Tablet Vendor saved on this phone/);

	await open(page, '/products');
	await page.getByTestId('new-product').click();
	await page.fill('#p-name', 'Tablet Item');
	await page.fill('#p-sku', 'TAB-1');
	await page.fill('#p-cost', '100');
	await page.fill('#p-price', '150');
	await page.getByRole('button', { name: 'Create product' }).click();
	await saved(page, /Tablet Item saved on this phone/);

	await open(page, '/purchases/new');
	await choose(page, '#party', 'Tablet Vendor');
	await page.fill('#vendor-bill', 'TAB-77');
	await choose(page, 'input[id^=item-]', 'Tablet', /Tablet Item/);
	await page.fill('[aria-label="Quantity row 1"]', '5');
	await expect(page.getByTestId('t-total')).toContainText('565.00');
	await page.getByTestId('save-doc').click();
	await saved(page, /TAB-77 saved: Tablet Vendor, NPR 565\.00/);

	await open(page, '/dashboard');
	await expect(page.getByText(/3 entries to send/)).toBeVisible();
	await page.screenshot({ path: 'test-results/tablet-offline.png' });

	// Nothing reached the computer yet.
	let bills = (await (await server.get('/api/purchases/?search=TAB-77')).json()).data.results;
	expect(bills.length).toBe(0);

	// Back on the shop Wi-Fi: sync.
	offline = false;
	await page.getByRole('button', { name: 'Sync', exact: true }).click();
	await expect(page.getByText(/Tablet copy · synced just now/)).toBeVisible({ timeout: 60_000 });
	await expect(page.getByText(/entries to send/)).toHaveCount(0);

	bills = (await (await server.get('/api/purchases/?search=TAB-77')).json()).data.results;
	expect(bills.length).toBe(1);
	expect(bills[0].total_amount).toBe('565.00');

	// The tablet's copy now has the booked bill (from the computer).
	await open(page, '/purchases');
	await expect(page.getByText('TAB-77').first()).toBeVisible();
	await page.screenshot({ path: 'test-results/tablet-synced.png' });
});
