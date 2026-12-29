import { expect, test } from '@playwright/test'

test.beforeEach(({ page }) => { page.on('pageerror', e => { throw e }) })

test('overview shows real figures and follows the chosen site', async ({ page }) => {
  await page.goto('/overview')
  await expect(page.getByText('Live updates')).toBeVisible()
  const power = page.getByRole('heading', { name: 'IT power now' }).locator('..')
  await expect(power).toContainText(/\d+\.\d kW/)
  const ottawa = (await power.innerText()).match(/[\d.]+ kW/)![0]
  await page.getByLabel('Site').selectOption({ label: 'West Lab' })
  await expect(power).not.toContainText(ottawa)
  await expect(power).toContainText(/\d+\.\d kW/)
})

test('a planner reserves a slot, is refused an occupied one, and releases it', async ({ page }) => {
  await page.goto('/racks')
  await page.getByLabel('Demo user').selectOption('planner')
  const row = page.getByRole('row', { name: /R04/ })
  await row.getByRole('button').click()
  await expect(page.getByRole('heading', { name: /R04/ })).toBeVisible()

  const reserve = async (name: string) => {
    await page.getByLabel('Equipment name').fill(name)
    await page.getByLabel('Reason').fill('Browser test')
    await page.getByRole('button', { name: 'Reserve space' }).click()
  }
  const free = page.getByRole('button', { name: /^Start at U/ }).first()
  const unit = (await free.getAttribute('aria-label'))!.replace(/\D/g, '')
  await free.click()
  await reserve('e2e-node')
  await expect(page.getByText('Space reserved.')).toBeVisible()
  await expect(page.getByText(/e2e-node, U/)).toBeVisible()

  await page.getByLabel('Lowest U').fill(unit)
  await reserve('e2e-clash')
  await expect(page.locator('form .notice')).toContainText(/occupied|taken|overlap|in use|free/i)

  await page.getByRole('button', { name: 'Cancel reservation: e2e-node' }).click()
  await page.getByRole('button', { name: 'Release this space' }).click()
  await expect(page.getByRole('button', { name: 'Cancel reservation: e2e-node' })).toHaveCount(0)
})

test('a breach raises an alert that is acknowledged and then recovers', async ({ page }) => {
  await page.goto('/demo')
  const start = page.getByRole('button', { name: /^Start breach: .*inlet/i }).first()
  const sensor = (await start.getAttribute('aria-label'))!.replace('Start breach: ', '')
  await start.click()

  await page.getByRole('link', { name: 'Alerts' }).click()
  await page.getByLabel('Status').selectOption('Open')
  const alert = page.getByRole('row', { name: new RegExp(sensor) })
  await expect(alert).toBeVisible({ timeout: 30_000 })
  await alert.getByRole('button').click()
  await page.getByLabel('Note (optional)').fill('Looking into it')
  await page.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await page.getByLabel('Status').selectOption('Acknowledged')
  await expect(alert.first()).toContainText('Acknowledged')

  await page.getByRole('link', { name: 'Demo controls' }).click()
  await page.getByRole('button', { name: `Return to normal: ${sensor}` }).click()
  await page.getByRole('link', { name: 'Alerts' }).click()
  await page.getByLabel('Status').selectOption('Recovered')
  await expect(alert.first()).toContainText('Recovered', { timeout: 30_000 })
})

test('an invalid reading is set aside with its reason', async ({ page }) => {
  await page.goto('/demo')
  await page.getByRole('button', { name: 'Send an invalid reading' }).click()
  await expect(page.getByText('unknown sensor')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Try set-aside readings again' })).toBeEnabled()
})
