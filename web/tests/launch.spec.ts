import { expect, test } from '@playwright/test'

test('Запуск демонабору через Nginx', async ({ page }) => {
  await page.goto('/')
  await expect(page.getByRole('button', { name: 'Увійти' })).toBeVisible()
  await expect(page.locator('body')).not.toContainText(/демо|спробувати в ролі/i)
  expect((await page.request.post('/api/demo/admin')).status()).toBe(404)
  expect((await page.request.get('/api/me')).status()).toBe(401)
  const status = await (await page.request.get('/api/status')).json()
  expect(status.companies).toBe(2)
  expect(status.depots).toBeGreaterThanOrEqual(3)
  const saved = await page.request.post('/api/coordinates', {
    data: { latitude: 50.45, longitude: 30.52, normalizedAddress: 'Київ' },
  })
  expect(saved.status()).toBe(201)
  const { id, coordinate } = await saved.json()
  const read = await page.request.get('/api/coordinates/' + id)
  expect(await read.json()).toEqual(coordinate)
})
