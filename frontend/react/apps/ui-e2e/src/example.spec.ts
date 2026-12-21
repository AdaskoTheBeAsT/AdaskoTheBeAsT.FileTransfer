import { expect, test } from '@playwright/test';

test('renders the FileTransfer workbench', async ({ page }) => {
  await page.goto('/');
  await expect(page.locator('h1')).toContainText('File list');
});
