import { expect, test } from '@playwright/test';
import { expectToast, login, pick } from './helpers';

/** F2 on an entry asks "Save?": Esc = No, F2 again = Yes. In a dialog F2 = its OK button. */
const run = Date.now().toString().slice(-6);
const SKU = `F2K-${run}`;
const PRODUCT = `F2 Widget ${run}`;
const VENDOR = `F2 Vendor ${run}`;

test('F2 asks before saving, F2 confirms, Esc cancels; F2 presses OK in dialogs', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await page.keyboard.press('F2');
	await expect(dates).toBeHidden();

	// Product dialog: F2 = Create product
	await page.goto('/products');
	await page.getByTestId('new-product').click();
	await page.fill('#p-name', PRODUCT);
	await page.fill('#p-sku', SKU);
	await page.fill('#p-cost', '100');
	await page.fill('#p-price', '200');
	await page.keyboard.press('F2');
	await expectToast(page, 'success', `Product ${PRODUCT} created`);

	await page.goto('/vendors');
	await page.getByTestId('new-party').click();
	await page.fill('#pf-name', VENDOR);
	await page.keyboard.press('F2');
	await expectToast(page, 'success', `${VENDOR} created successfully`);

	await page.goto('/purchases/new');
	await page.getByTestId('continue-entry').uncheck();
	await pick(page, '#party', VENDOR);
	await pick(page, 'input[id^=item-]', SKU, new RegExp(PRODUCT));
	await page.fill('[aria-label="Quantity row 1"]', '2');

	// F2 asks; Esc says No and nothing is saved.
	await page.keyboard.press('F2');
	const askDlg = page.getByTestId('ask-dialog');
	await expect(askDlg).toBeVisible();
	await expect(askDlg).toContainText('Save this purchase?');
	await page.screenshot({ path: 'test-results/f2-ask.png' });
	await page.keyboard.press('Escape');
	await expect(askDlg).toBeHidden();
	await expect(page).toHaveURL(/\/purchases\/new$/);

	// F2 then F2 again = saved.
	await page.keyboard.press('F2');
	await expect(askDlg).toBeVisible();
	await page.keyboard.press('F2');
	await expectToast(page, 'success', /Purchase BILL-\d{6} recorded successfully/);
	await page.waitForURL(/\/purchases\/\d+$/);
});
