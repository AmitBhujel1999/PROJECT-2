import { expect, test } from '@playwright/test';
import { login } from './helpers';

/** Dark mode from the user menu stays after reload; menu letters are underlined only while Alt is held. */
test('dark mode and menu letter underlines', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await dates.getByRole('button', { name: 'Continue' }).click();
	await page.evaluate(() => localStorage.removeItem('theme'));
	await page.reload();

	const html = page.locator('html');
	await expect(html).not.toHaveClass(/dark/);
	await page.getByTestId('user-menu').click();
	await page.getByTestId('theme-toggle').click();
	await expect(html).toHaveClass(/dark/);
	await page.reload();
	await expect(html).toHaveClass(/dark/);

	const letter = page.locator('.menubar-item u').first();
	await expect(letter).toHaveCSS('text-decoration-line', 'none');
	await page.keyboard.down('Alt');
	await expect(letter).toHaveCSS('text-decoration-line', 'underline');
	await page.keyboard.up('Alt');
	await expect(letter).toHaveCSS('text-decoration-line', 'none');

	await page.getByTestId('user-menu').click();
	await page.getByTestId('theme-toggle').click();
	await expect(html).not.toHaveClass(/dark/);
});

/** Menu names show only on the dashboard; on other pages Alt+letter still opens a menu. */
test('menu names hidden outside the dashboard', async ({ page }) => {
	await login(page);
	const dates = page.getByRole('dialog', { name: 'Choose date system' });
	if (await dates.isVisible().catch(() => false)) await dates.getByRole('button', { name: 'Continue' }).click();
	const names = page.getByTestId('menu-names');
	await expect(names).toBeVisible();
	await page.goto('/purchases');
	await expect(names).toBeHidden();
	await page.locator('body').click({ position: { x: 5, y: 500 } });
	await page.keyboard.press('Alt+r');
	await expect(names).toBeVisible();
	await expect(page.locator('.menu-panel')).toBeVisible();
	await page.keyboard.press('Escape');
	await expect(names).toBeHidden();
	await page.getByTestId('home-link').click();
	await expect(page).toHaveURL(/dashboard/);
	await expect(names).toBeVisible();
});
