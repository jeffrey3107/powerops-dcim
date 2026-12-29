import { AxeBuilder } from '@axe-core/playwright'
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
  // The demo data has an older recovered alert for this sensor, but only the new one has a ticket.
  await expect(alert.filter({ hasText: /SIM-\d+ closed/ })).toContainText('Recovered', { timeout: 45_000 })
})

test('an invalid reading is set aside with its reason', async ({ page }) => {
  await page.goto('/demo')
  await page.getByRole('button', { name: 'Send an invalid reading' }).click()
  await expect(page.getByText('unknown sensor')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Try set-aside readings again' })).toBeEnabled()
})

const pages = [['/overview', 'Ottawa Lab'], ['/power', 'Power path'], ['/racks', 'Racks'], ['/forecast', 'Capacity forecast'], ['/assets', 'Assets'], ['/monitoring', 'Monitoring'], ['/alerts', 'Alerts'], ['/audit', 'Audit'], ['/demo', 'Demo controls']] as const
for (const look of [{ name: 'light', colorScheme: 'light', width: 1280 }, { name: 'dark', colorScheme: 'dark', width: 1280 }, { name: 'phone', colorScheme: 'light', width: 375 }] as const)
  test(`every page passes the accessibility rules, ${look.name}`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: look.colorScheme })
    await page.setViewportSize({ width: look.width, height: 800 })
    const problems: string[] = []
    for (const [path, heading] of pages) {
      await page.goto(path)
      await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible()
      await expect(page.getByText('Loading')).toHaveCount(0)
      if (path === '/racks') await page.getByRole('row', { name: /R01/ }).getByRole('button').click()
      const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice']).analyze()
      problems.push(...violations.flatMap(v => v.nodes.map(n => `${path} ${v.id}: ${n.html.slice(0, 160)} ${n.any[0]?.message ?? ''}`)))
      if (await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)) problems.push(`${path} is wider than the screen`)
    }
    expect(problems).toEqual([])
  })

test('the forecast gives a date and says what is made up', async ({ page }) => {
  await page.goto('/forecast')
  await expect(page.getByRole('heading', { name: /runs out around/ })).toBeVisible()
  await expect(page.getByText(/made-up demo data/)).toBeVisible()
})
