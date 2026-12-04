import { expect, test } from '@playwright/test';
import { expectToast, login, pick } from './helpers';

/**
 * A saved purchase bill can be opened with Edit, changed and saved under the same number;
 * the same vendor bill number cannot be entered twice.
 */
const run = Date.now().toString().slice(-6);
const SKU = `EDT-${run}`;
const PRODUCT = `Edit Widget ${run}`;
const VENDOR = `Edit Vendor ${run}`;

test('edit a purchase bill and block a duplicate vendor bill', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await dates.getByRole('button', { name: 'Continue' }).click();

	await page.goto('/products');
	await page.getByTestId('new-product').click();
	await page.fill('#p-name', PRODUCT);
	await page.fill('#p-sku', SKU);
	await page.fill('#p-cost', '100');
	await page.fill('#p-price', '200');
	await page.getByRole('button', { name: 'Create product' }).click();
	await expectToast(page, 'success', `Product ${PRODUCT} created`);

	await page.goto('/vendors');
	await page.getByTestId('new-party').click();
	await page.fill('#pf-name', VENDOR);
	await page.getByRole('button', { name: 'Create vendor' }).click();
	await expectToast(page, 'success', `${VENDOR} created successfully`);

	// First bill: 10 x 100 = 1,000 + 13% = 1,130
	await page.goto('/purchases/new');
	await page.getByTestId('continue-entry').uncheck();
	await pick(page, '#party', VENDOR);
	await page.fill('#vendor-bill', `VB-${run}`);
	await pick(page, 'input[id^=item-]', SKU, new RegExp(PRODUCT));
	await page.fill('[aria-label="Quantity row 1"]', '10');
	await expect(page.getByTestId('t-total')).toContainText('1,130.00');
	await page.getByTestId('save-doc').click();
	await expectToast(page, 'success', `Purchase VB-${run} recorded successfully`);
	await page.waitForURL(/\/purchases\/\d+/);
	const billUrl = page.url();
	const number = (await page.locator('h1:visible').innerText()).replace('Bill ', '').trim();

	// Same vendor bill number again is refused.
	await page.goto('/purchases/new');
	await page.getByTestId('continue-entry').uncheck();
	await pick(page, '#party', VENDOR);
	await page.fill('#vendor-bill', ` vb-${run} `);
	await pick(page, 'input[id^=item-]', SKU, new RegExp(PRODUCT));
	await page.getByTestId('save-doc').click();
	await expect(page.getByText(/is already entered as BILL-\d{6}/).first()).toBeVisible();
	await page.screenshot({ path: 'test-results/edit-purchase-duplicate.png' });

	// Edit the first bill: quantity 10 -> 6 and cost 100 -> 120 = 720 + 93.60 = 813.60
	await page.goto(billUrl);
	await page.getByTestId('edit-doc').click();
	await expect(page.locator('h1:visible')).toContainText(`Edit bill ${number}`);
	await expect(page.locator('[aria-label="Quantity row 1"]')).toHaveValue('10');
	await expect(page.locator('#vendor-bill')).toHaveValue(`VB-${run}`);
	await page.fill('[aria-label="Quantity row 1"]', '6');
	await page.fill('[aria-label="Price row 1"]', '120');
	await expect(page.getByTestId('t-total')).toContainText('813.60');
	await page.screenshot({ path: 'test-results/edit-purchase-form.png' });
	await page.getByTestId('save-doc').click();
	await expectToast(page, 'success', `Purchase ${number} updated`);
	await expect(page.locator('h1:visible')).toContainText(`Bill ${number}`);
	await expect(page.getByText(/^Edited /)).toBeVisible();
	await page.screenshot({ path: 'test-results/edit-purchase-detail.png' });

	// A cancelled bill is left out of the vendor ledger unless "Show cancelled" is ticked.
	await page.getByRole('button', { name: 'Cancel', exact: true }).click();
	await page.fill('#confirm-reason', 'Entered by mistake');
	await page.getByRole('button', { name: 'Cancel document' }).click();
	await expectToast(page, 'success', `Purchase ${number} cancelled`);
	const vendorId = await page.locator('a[href^="/vendors/"]').first().getAttribute('href');
	await page.goto(`/payables/ledger?party=${vendorId!.split('/').pop()}`);
	await expect(page.getByTestId('ledger-table')).toContainText('No transactions');
	await page.getByTestId('ledger-show-cancelled').check();
	await expect(page.getByTestId('ledger-table')).toContainText(number);
	await expect(page.getByTestId('ledger-table')).toContainText('Cancellation');
	await page.screenshot({ path: 'test-results/ledger-show-cancelled.png' });
});
