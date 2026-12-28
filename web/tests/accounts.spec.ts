import { expect, test } from '@playwright/test'
import { randomUUID } from 'node:crypto'

function account(role: string) {
  const password = process.env['NORTH_' + role.toUpperCase() + '_PASSWORD']
  if (!password) throw new Error('Укажіть пароль для ' + role + ' у .env')
  return { email: role + '@north.example.test', password }
}

function registration() {
  return {
    company: 'Тестова доставка', name: 'Олена Тестова',
    email: randomUUID() + '@example.test', password: randomUUID(),
    address: 'Київ, Хрещатик, 22', latitude: 50.447, longitude: 30.523,
  }
}

test('UC1–UC3. Реєстрація, профіль, зміна пароля й повторний вхід', async ({ page, playwright, baseURL }) => {
  const data = registration()
  await page.goto('/')
  await page.getByText('Зареєструвати компанію').click()
  for (const [key, value] of Object.entries(data))
    await page.locator('input[name="' + key + '"]').fill(String(value))
  await page.getByRole('button', { name: 'Зареєструвати компанію' }).click()
  await expect(page.getByText(/Компанію зареєстровано/)).toBeVisible()
  await page.locator('[name=password]').fill(data.password)
  await page.getByText('Увійти', { exact: true }).click()
  await expect(page.getByText('Мій профіль')).toBeVisible()
  await page.getByText('Депо компанії').click()
  await expect(page.getByText('Основне депо · ' + data.address)).toBeVisible()
  const other = await playwright.request.newContext({ baseURL })
  expect((await other.post('/api/login', { data })).ok()).toBeTruthy()
  await page.getByLabel('Телефон').fill('+380 50 123 4567')
  await page.getByText('Зберегти зміни').click()
  await expect(page.getByText('Зміни збережено.')).toBeVisible()
  await page.reload()
  await expect(page.getByLabel('Телефон')).toHaveValue('+380 50 123 4567')
  await page.getByText('Змінити пароль').click()
  const password = randomUUID()
  await page.getByLabel('Поточний пароль').fill(data.password)
  await page.getByLabel('Новий пароль').fill(password)
  await page.getByText('Змінити пароль').click()
  await expect(page.getByText(/Пароль змінено/)).toBeVisible()
  expect((await other.get('/api/me')).status()).toBe(401)
  expect((await other.post('/api/login', { data })).status()).toBe(401)
  await other.dispose()
  await page.locator('[name=password]').fill(password)
  await page.getByText('Увійти', { exact: true }).click()
  await page.getByText('Вийти').click()
  await expect(page.getByText('Вхід у систему')).toBeVisible()
  expect((await page.request.get('/api/me')).status()).toBe(401)
})

test('UC1 та UC2. Ізоляція компаній, повторна адреса і межі ролей', async ({ request }) => {
  const data = registration()
  expect((await request.post('/api/register', { data: { ...data, latitude: 100 } })).status()).toBe(400)
  expect((await request.post('/api/register', { data })).ok()).toBeTruthy()
  expect((await request.post('/api/register', { data })).status()).toBe(409)
  const user = await (await request.post('/api/login', { data })).json()
  const url = '/api/companies/' + user.companyId
  expect((await request.get(url)).status()).toBe(200)
  const demo = await (await request.post('/api/login', { data: account('admin') })).json()
  expect((await request.get(url)).status()).toBe(404)
  expect((await request.post('/api/login', { data: account('driver') })).ok()).toBeTruthy()
  expect((await request.get('/api/companies/' + demo.companyId)).status()).toBe(404)
})

test('UC2. Вхід у трьох ролях на телефоні', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 })
  await page.goto('/')
  for (const [key, role] of Object.entries({ admin: 'Адміністратор', dispatcher: 'Диспетчер', driver: 'Водій' })) {
    const { email, password } = account(key)
    await page.locator('[name=email]').fill(email)
    await page.locator('[name=password]').fill(password)
    await page.getByRole('button', { name: 'Увійти' }).click()
    await expect(page.locator('.identity')).toContainText(role)
    await expect(page.getByText('Депо компанії')).toHaveCount(role === 'Адміністратор' ? 1 : 0)
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
    await page.getByText('Вийти').click()
  }
})
