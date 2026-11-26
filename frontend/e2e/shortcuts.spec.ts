import { expect, test } from '@playwright/test';
import { expectToast, login, pick } from './helpers';

/** F5-F9 open entry screens, F10 calculator fills the focused box, Ctrl+L opens a party ledger. */
const run = Date.now().toString().slice(-6);
const VENDOR = `Key Vendor ${run}`;

test('function key shortcuts, calculator and party ledger', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await dates.getByRole('button', { name: 'Continue' }).click();

	await page.goto('/vendors');
	await page.getByTestId('new-party').click();
	await page.fill('#pf-name', VENDOR);
	await page.getByRole('button', { name: 'Create vendor' }).click();
	await expectToast(page, 'success', `${VENDOR} created successfully`);

	for (const [key, path] of [['F5', '/receipts/new'], ['F6', '/payments/new'], ['F7', '/journal/new'], ['F8', '/sales/new'], ['F9', '/purchases/new']]) {
		await page.locator('body').click({ position: { x: 5, y: 300 } });
		await page.keyboard.press(key);
		await expect(page).toHaveURL(new RegExp(`${path}$`));
	}

	// F10 in the quantity box: 12*5 -> 60
	await page.locator('[aria-label="Quantity row 1"]').focus();
	await page.keyboard.press('F10');
	await page.getByTestId('calc-input').fill('12*5');
	await expect(page.getByTestId('calc-result')).toContainText('60');
	await page.screenshot({ path: 'test-results/shortcut-calculator.png' });
	await page.keyboard.press('Enter');
	await expect(page.locator('[aria-label="Quantity row 1"]')).toHaveValue('60');

	// Ctrl+L: vendor ledger with a date range
	await page.keyboard.press('Control+l');
	const dlg = page.getByRole('dialog', { name: 'Party ledger' });
	await expect(dlg).toBeVisible();
	// The list opens right under the box, even inside the centred dialog.
	await page.fill('#ledger-dialog-party', VENDOR);
	const box = (await page.locator('#ledger-dialog-party').boundingBox())!;
	const list = (await page.getByRole('listbox').boundingBox())!;
	expect(Math.abs(list.x - box.x)).toBeLessThan(3);
	expect(Math.abs(list.y - (box.y + box.height + 4))).toBeLessThan(3);
	await page.screenshot({ path: 'test-results/ledger-dialog-list.png' });
	await pick(page, '#ledger-dialog-party', VENDOR);
	await page.screenshot({ path: 'test-results/shortcut-ledger-dialog.png' });
	await dlg.getByTestId('ledger-show').click();
	await expect(page).toHaveURL(/\/party-ledger\?party=\d+&type=VENDOR.*start=/);
	await expect(page.locator('#ledger-party')).toHaveValue(VENDOR);
	await expect(page.getByTestId('ledger-table')).toBeVisible();
	// Current fiscal year is chosen; "All years" clears the dates.
	await expect(page.getByTestId('ledger-fy')).toHaveValue(/^\d{4}\/\d{2}$/);
	await page.getByTestId('ledger-fy').selectOption('all');
	await expect(page.getByTestId('ledger-table')).toBeVisible();
	await page.getByTestId('ledger-fy').selectOption({ index: 0 });
	await page.screenshot({ path: 'test-results/shortcut-ledger.png' });
});

test('party ledger lists customers and vendors together', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await page.keyboard.press('F2');
	const name = `Both ${run}`;
	for (const [list, btn] of [['/customers', 'Create customer'], ['/vendors', 'Create vendor']]) {
		await page.goto(list);
		await page.getByTestId('new-party').click();
		await page.fill('#pf-name', `${name} ${btn.split(' ')[1]}`);
		await page.getByRole('button', { name: btn }).click();
		await expectToast(page, 'success', /created successfully/);
	}
	await page.goto('/party-ledger');
	await page.fill('#ledger-party', name);
	const options = page.getByRole('option');
	await expect(options.filter({ hasText: `${name} customer` })).toContainText('Customer');
	await expect(options.filter({ hasText: `${name} vendor` })).toContainText('Vendor');
	await page.screenshot({ path: 'test-results/party-ledger-both.png' });
	await options.filter({ hasText: `${name} customer` }).click();
	await expect(page).toHaveURL(/type=CUSTOMER/);
	await expect(page.getByTestId('ledger-table')).toBeVisible();
	// Old address still works and shows the same page.
	await page.goto('/payables/ledger');
	await expect(page.locator('h1:visible')).toContainText('Party Ledger');
});

test('Esc goes back to the page before; on the dashboard it asks to close the company', async ({ page }) => {
	// Pretend to be the desktop program so the close-company message can be seen.
	await page.addInitScript(() => {
		const w = window as unknown as { __sent: string[] };
		w.__sent = [];
		Object.defineProperty(window, 'chrome', { configurable: true, value: { webview: { postMessage: (m: string) => w.__sent.push(m) } } });
	});
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await page.keyboard.press('F2');
	await expect(page).toHaveURL(/\/dashboard/);

	await page.locator('body').click({ position: { x: 5, y: 300 } });
	await page.keyboard.press('F8');
	await expect(page).toHaveURL(/\/sales\/new$/);
	await page.locator('body').click({ position: { x: 5, y: 300 } });
	await page.keyboard.press('F9');
	await expect(page).toHaveURL(/\/purchases\/new$/);
	await page.locator('body').click({ position: { x: 5, y: 300 } });
	await page.keyboard.press('Escape');
	await expect(page).toHaveURL(/\/sales\/new$/);
	await page.locator('body').click({ position: { x: 5, y: 300 } });
	await page.keyboard.press('Escape');
	await expect(page).toHaveURL(/\/dashboard/);

	// Dashboard: Esc asks; Esc again = No (stay), F2 = Yes (close company).
	await page.locator('body').click({ position: { x: 5, y: 300 } });
	await page.keyboard.press('Escape');
	const askDlg = page.getByTestId('ask-dialog');
	await expect(askDlg).toContainText('Close this company?');
	await page.screenshot({ path: 'test-results/esc-close-company.png' });
	await page.keyboard.press('Escape');
	await expect(askDlg).toBeHidden();
	await expect(page).toHaveURL(/\/dashboard/);
	await page.keyboard.press('Escape');
	await expect(askDlg).toBeVisible();
	await page.keyboard.press('F2');
	await expect(askDlg).toBeHidden();
	expect(await page.evaluate(() => (window as unknown as { __sent?: string[] }).__sent)).toEqual(['close-company']);
});
