// Preview pictures of the light and dark theme (not a test). Run: node e2e/theme-shots.mjs <outDir>
import { chromium } from '@playwright/test';

const base = 'http://127.0.0.1:4199';
const out = process.argv[2] ?? '.';
const browser = await chromium.launch();
const ctx = await browser.newContext({ baseURL: base, viewport: { width: 1440, height: 860 } });
const page = await ctx.newPage();

for (let i = 0; i < 60; i++) {
	try { if ((await fetch(base + '/api/companies/')).ok) break; } catch {}
	await new Promise((r) => setTimeout(r, 500));
}

// First run: set up a company with demo data.
await page.goto('/login');
await page.waitForTimeout(800);
await page.request.get('/api/auth/csrf/');
const csrf = (await ctx.cookies()).find((c) => c.name === 'acct_csrftoken')?.value ?? '';
const res = await page.request.post('/api/companies/', {
	headers: { 'X-CSRFToken': csrf },
	data: { setup: true, demo: true, name: 'Himalaya Traders', admin_username: 'admin', admin_password: 'Admin@12345', admin_name: 'Admin' }
});
console.log('setup', res.status(), (await res.text()).slice(0, 300));

await page.goto('/login');
await page.fill('#username', 'admin');
await page.fill('#password', 'Admin@12345');
await page.click('button[type=submit]');
await page.waitForURL(/dashboard/);
await page.waitForTimeout(800);

async function shot(name) {
	await page.waitForTimeout(500);
	await page.screenshot({ path: `${out}/${name}.png` });
}

for (const t of ['dark', 'light']) {
	await page.evaluate((t) => localStorage.setItem('theme', t), t);
	await page.goto('/dashboard');
	await page.waitForTimeout(1200);
	// date system dialog on first login
	const ds = page.getByTestId('date-system-dialog');
	if (await ds.isVisible().catch(() => false)) {
		await shot(`${t}-0-date-dialog`);
		await ds.getByRole('button').first().click();
		await page.waitForTimeout(500);
	}
	await shot(`${t}-1-dashboard`);
	await page.goto('/purchases');
	await shot(`${t}-2-purchases`);
	await page.goto('/purchases/new');
	await page.waitForTimeout(800);
	await shot(`${t}-3-new-purchase`);
	await page.keyboard.press('F2');
	await shot(`${t}-4-save-dialog`);
	await page.keyboard.press('Escape');
	await page.goto('/party-ledger');
	await page.waitForTimeout(600);
	await shot(`${t}-5-ledger`);
	await page.goto('/dashboard');
	await page.waitForTimeout(600);
	await page.getByTestId('user-menu').click();
	await shot(`${t}-6-user-menu`);
	await page.keyboard.press('Escape');
}
await browser.close();
