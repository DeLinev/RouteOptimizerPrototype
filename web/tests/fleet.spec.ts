import { expect, test, type APIRequestContext } from '@playwright/test'
import { randomUUID } from 'node:crypto'

async function login(api:APIRequestContext, role:string, company='north') {
  const data={ email:role+'@'+company+'.example.test',password:process.env[(company+'_'+role+'_PASSWORD').toUpperCase()] }
  expect((await api.post('/api/login',{data})).ok()).toBeTruthy()
}

test('UC7, UC8, UC11, UC12. Підказки, маркер, нове депо і переміщення автомобіля',async({page})=>{
  const api=page.request
  const email=randomUUID()+'@example.test'
  const data={email,password:randomUUID(),name:'Олена',company:'Сервіс',address:'Київ',latitude:50,longitude:30}
  expect((await api.post('/api/register',{data})).ok()).toBeTruthy()
  await api.post('/api/login',{data})
  await page.goto('/')
  await page.getByRole('link',{name:'Депо'}).click()
  await page.getByText('Додати депо').click()
  await page.locator('[name=name]').fill('Склад 2')
  await page.locator('[name=address]').fill('Хрещатик')
  await expect(page.getByText(/Виберіть потрібну/)).toBeVisible()
  await page.getByText('Київ, Хрещатик, 22').click()
  await expect(page.locator('[name=latitude]')).toHaveValue('50.447')
  const map=page.getByLabel('Карта адреси')
  const rect=(await map.boundingBox())!
  await page.mouse.move(rect.x+rect.width/2,rect.y+rect.height/2)
  await page.mouse.down()
  await page.mouse.move(rect.x+rect.width/2+5,rect.y+rect.height/2-34)
  await page.mouse.up()
  const lat=await page.locator('[name=latitude]').inputValue()
  expect(+lat).toBeGreaterThan(50.447)
  await page.locator('[name=latitude]').fill('50.4501')
  await page.locator('[name=longitude]').fill('30.5234')
  await page.getByText(/Використати адресу «Київ, майдан/).click()
  await page.getByText('Зберегти зміни').click()
  await expect(page.getByText('Склад 2')).toBeVisible()
  await page.reload()
  await page.locator('article').filter({hasText:'Склад 2'}).getByText('Редагувати').click()
  await expect(page.getByTestId('marker')).toBeVisible()
  await expect(page.locator('[name=latitude]')).toHaveValue('50.4501')
  await page.getByText('Автопарк').click()
  await page.getByText('Додати автомобіль').click()
  for(const [name,value] of Object.entries({plate:'KA 6421 HA',make:'Ford',model:'Transit',payload:'900',volume:'8.5'}))
    await page.locator('[name='+name+']').fill(value)
  await page.getByText('Зберегти зміни').click()
  await expect(page.locator('article')).toContainText('Основне депо')
  const before=(await (await api.get('/api/admin/fleet')).json()).vehicles[0]
  await page.getByText('Редагувати').click()
  await page.locator('[name=depotId]').selectOption({label:'Склад 2'})
  await page.locator('[name=status]').selectOption('InRepair')
  await page.getByText('Зберегти зміни').click()
  await expect(page.locator('article')).toContainText('У ремонті')
  await page.reload()
  await expect(page.locator('article')).toContainText('Склад 2')
  const after=(await (await api.get('/api/admin/fleet')).json()).vehicles[0]
  expect(after).toMatchObject({id:before.id,payload:900,volume:8.5,plate:before.plate,category:'B'})
  expect(after.depotId).not.toBe(before.depotId)
  expect((await api.post('/api/admin/vehicles',{data:before})).status()).toBe(409)
  expect((await api.post('/api/admin/vehicles',{data:{...after,payload:0}})).status()).toBe(400)
  await login(api,'admin','west')
  expect((await api.post('/api/admin/vehicles',{data:{...after,id:0}})).status()).toBe(404)
  expect((await api.get('/api/dispatcher/calendar')).status()).toBe(403)
})

test('UC27. Суміжні зміни, копіювання, конфлікт і вихідний',async({page})=>{
  const api=page.request
  const account = {company:'Транспорт',name:'Олена',email:randomUUID()+'@example.test',password:randomUUID(),
    address:'Київ',latitude:50,longitude:30}
  await api.post('/api/register',{data:account})
  await api.post('/api/login',{data:account})
  const email=randomUUID()+'@example.test'
  for(const role of ['Driver','Dispatcher']) {
    const data={name:'Тарас',role,email:role==='Driver'?randomUUID()+'@example.test':email,phone:'',category:'',license:''}
    await api.post('/api/admin/staff',{data})
    const key=(await (await api.get('/api/admin/staff')).json()).find((p:{role:string})=>p.role===role).mailbox
    const {token}=await (await api.post('/api/mail',{data:{key}})).json()
    await api.post('/api/activate',{data:{token,password:account.password}})
  }
  await api.post('/api/login',{data:{email,password:account.password}})
  expect((await api.get('/api/admin/fleet')).status()).toBe(403)
  const calendar=async()=> (await api.get('/api/dispatcher/calendar')).json()
  const driverId=(await calendar()).drivers[0].id
  const start='2026-04-01'
  const date=(n:number)=>start.slice(0,9)+n
  await page.goto('/')
  await page.getByText('Графік змін',{exact:true}).click()
  await page.getByLabel('Початок тижня').fill(start)
  await page.getByText('Додати зміну').click()
  await page.getByLabel('Початок',{exact:true}).fill('08:00')
  await page.getByLabel('Кінець').fill('12:00')
  await page.getByLabel('Кількість днів поспіль').fill('2')
  await page.getByText('Зберегти графік').click()
  await expect(page.getByText(/08:00–12:00/)).toHaveCount(2)
  await page.getByText('Додати зміну').click()
  await expect(page.getByRole('alert')).toContainText('Накладання')
  await expect(page.getByText('Зберегти графік')).toBeDisabled()
  await page.getByLabel('Початок',{exact:true}).fill('12:00')
  await page.getByText('Зберегти графік').click()
  await expect(page.getByText(/12:00–18:00/)).toBeVisible()
  await page.getByText('Копіювати').last().click()
  await page.getByLabel('Тип дня').selectOption('false')
  await page.getByText('Зберегти графік').click()
  await expect(page.getByText('Вихідний')).toBeVisible()
  await page.reload()
  await page.getByLabel('Початок тижня').fill(start)
  await expect(page.getByText('Вихідний')).toBeVisible()
  const shift={driverId,date:date(2),start:'12:00:00',end:'14:00:00',work:true,pause:0}
  expect((await api.post('/api/dispatcher/shifts',{data:{shift,days:2}})).status()).toBe(409)
  const rows=(await calendar()).shifts.filter((s:{date:string})=>s.date>=start && s.date<=date(3))
  expect(rows).toHaveLength(4)
  for(const s of rows) expect((await api.delete('/api/dispatcher/shifts/'+s.id+'?version='+s.version)).ok()).toBeTruthy()
})
