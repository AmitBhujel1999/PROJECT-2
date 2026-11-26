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
	await dlg.getByTestId('ledger-type-vendor').click();
	await pick(page, '#ledger-dialog-party', VENDOR);
	await page.screenshot({ path: 'test-results/shortcut-ledger-dialog.png' });
	await dlg.getByTestId('ledger-show').click();
	await expect(page).toHaveURL(/\/payables\/ledger\?party=\d+.*start=/);
	await expect(page.getByTestId('ledger-table')).toBeVisible();
	// Current fiscal year is chosen; "All years" clears the dates.
	await expect(page.getByTestId('ledger-fy')).toHaveValue(/^\d{4}\/\d{2}$/);
	await page.getByTestId('ledger-fy').selectOption('all');
	await expect(page.getByTestId('ledger-table')).toBeVisible();
	await page.getByTestId('ledger-fy').selectOption({ index: 0 });
	await page.screenshot({ path: 'test-results/shortcut-ledger.png' });
});
