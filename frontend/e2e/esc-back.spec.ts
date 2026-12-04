import { expect, test } from '@playwright/test';
import { login } from './helpers';

/** Esc walks back and never bounces between two pages (report <-> entry used to loop). */
test('Esc goes back without looping', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await dates.getByRole('button', { name: 'Continue' }).click();
	const esc = async () => {
		await page.locator('body').click({ position: { x: 5, y: 500 } });
		await page.keyboard.press('Escape');
	};

	// Opened straight on an entry screen (no history inside the app).
	await page.goto('/purchases/new');
	await expect(page.locator('h1:visible')).toContainText('New purchase');
	await esc();
	await expect(page).toHaveURL(/\/purchases$/);
	await page.getByRole('link', { name: 'New purchase' }).first().click();
	await expect(page).toHaveURL(/\/purchases\/new$/);
	await esc();
	await expect(page).toHaveURL(/\/purchases$/);
	await esc();
	await expect(page).toHaveURL(/\/dashboard$/);

	// Report -> F9 entry -> Esc -> report -> Esc -> dashboard.
	await page.goto('/reports/vat');
	await expect(page.locator('h1:visible')).toContainText('VAT Report');
	await page.locator('body').click({ position: { x: 5, y: 500 } });
	await page.keyboard.press('F9');
	await expect(page).toHaveURL(/\/purchases\/new$/);
	await esc();
	await expect(page).toHaveURL(/\/reports\/vat$/);
	await esc();
	await expect(page).not.toHaveURL(/\/purchases\/new$/);
	await esc();
	await expect(page).not.toHaveURL(/\/purchases\/new$/);
});
