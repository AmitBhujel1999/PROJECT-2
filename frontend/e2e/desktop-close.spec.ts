import { expect, test } from '@playwright/test';

/** The desktop window's close button asks in the app's own dialog (window.__mlAskClose) and answers by web message. */
test('quit question shows in the app dialog', async ({ page }) => {
	await page.addInitScript(() => {
		const sent: unknown[] = [];
		(window as unknown as { __sent: unknown[] }).__sent = sent;
		(window as unknown as { chrome: unknown }).chrome = { webview: { postMessage: (m: unknown) => sent.push(m), addEventListener() {} } };
	});
	await page.goto('/login');
	await page.waitForFunction(() => typeof (window as unknown as { __mlAskClose?: unknown }).__mlAskClose === 'function');

	const shown = await page.evaluate(() => (window as unknown as { __mlAskClose: (k: string) => string }).__mlAskClose('quit'));
	expect(shown).toBe('ok');
	const dialog = page.getByTestId('ask-dialog');
	await expect(dialog).toContainText('Quit Mero Lekhapal?');
	await page.screenshot({ path: 'test-results/quit-dialog.png' });
	await page.keyboard.press('Escape');
	await expect(dialog).toBeHidden();
	expect(await page.evaluate(() => (window as unknown as { __sent: unknown[] }).__sent)).toEqual([]);

	await page.evaluate(() => (window as unknown as { __mlAskClose: (k: string) => string }).__mlAskClose('quit'));
	await page.getByTestId('ask-yes').click();
	expect(await page.evaluate(() => (window as unknown as { __sent: unknown[] }).__sent)).toEqual(['quit']);
});
