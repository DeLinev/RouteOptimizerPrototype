import { test, expect } from '@playwright/test'
import { randomUUID } from 'node:crypto'
import { office } from './dispatch'

test('UC13. Початковий склад № 42, окремі реквізити та ізоляція компаній',async({page})=>{
  const api=page.request
  for (const company of ['north','west']) {
    const data={email:'dispatcher@'+company+'.example.test',password:process.env[company.toUpperCase()+'_DISPATCHER_PASSWORD']}
    expect((await api.post('/api/login',{data})).ok()).toBeTruthy()
    const response=await api.get('/api/dispatcher/plans/42')
    if (company==='west') {
      expect(response.status()).toBe(404)
      continue
    }
    const result=await response.json()
    const original=JSON.parse(result.snapshot)
    expect(original.orders.map((o:{id:number})=>o.id)).toEqual([1087,1088])
    expect(original).toMatchObject({planId:42,date:'2026-10-05',vehicle:{id:7},status:'DRAFT'})
    await page.goto('/#plans/42')
    if (result.calculation) {
      await expect(page.locator('.trip')).toHaveCount(result.calculation.routes.length)
      await expect(page.locator('.capacity')).toContainText('Без рейсу '+result.calculation.remaining.length)
    } else {
      expect(result.plan.status).toBe('Draft')
      if (result.plan.version===1) {
        expect(result.orders).toEqual([1087,1088])
        expect(result.pairs).toHaveLength(1)
        await expect(page.locator('.capacity')).toContainText('17,8 / 650 кг')
        await expect(page.locator('.capacity')).toContainText('0,12 / 3,5 м³')
        await expect(page.locator('tbody input:checked')).toHaveCount(2)
      }
    }
    await page.getByText('Початковий склад плану № 42').click()
    await expect(page.locator('details[open]').filter({hasText:'Початковий склад плану № 42'})).toContainText('Депо № 1')
    await expect(page.locator('details[open]').filter({hasText:'Початковий склад плану № 42'})).toContainText('Диспетчер № 12')
  }
})

test('UC13. Вибір, перевантаження, повтори, зміна складу та контроль дати',async({page})=>{
  const api=page.request
  const {driverId,vehicleId,depotId}=await office(api)
  const date='2026-11-07'
  const orders='/api/dispatcher/orders'
  const plans='/api/dispatcher/plans'
  const data={name:'Данило',phone:'0501122334',address:'Київ, Хрещатик, 22',weight:'15',volume:'1,5',
    start:'10:00',end:'11:00',minutes:'8'}
  const rows=[{number:1,data},{number:2,data:{...data,name:'Олена'}}]
  const batch={date,rows,key:randomUUID().replaceAll('-','')}
  const created=await (await api.post(orders,{data:batch})).json()
  const ids=created.map((o:{id:number})=>o.id)
  const plan={orders:ids,key:randomUUID(),date,depotId,pairs:[{vehicleId,driverId}]}
  expect((await api.post(plans,{data:plan})).status()).toBe(409)
  const shift={driverId,date,start:'08:00:00',end:'18:00:00',work:true,pause:30}
  expect((await api.post('/api/dispatcher/shifts',{data:{shift,days:1}})).ok()).toBeTruthy()
  expect((await api.post(plans,{data:{...plan,orders:[ids[0],ids[0]]}})).status()).toBe(400)
  expect((await api.post(plans,{data:{...plan,pairs:[...plan.pairs,...plan.pairs]}})).status()).toBe(400)
  await page.goto('/#plans')
  await page.getByText('Новий план').click()
  await expect(page.getByRole('heading',{name:'Новий план'})).toBeVisible()
  await page.getByLabel('Дата доставки').fill(date)
  await page.getByLabel('Вибрати всі видимі').check()
  await page.getByLabel('Водій для KA 7000 AA').selectOption(String(driverId))
  await expect(page.locator('.capacity')).toContainText('перевищує місткість')
  await page.getByRole('button',{name:'Зберегти чернетку'}).click()
  await expect(page.getByRole('heading',{name:/План №/})).toBeVisible()
  await page.reload()
  await expect(page.locator('tbody input:checked')).toHaveCount(2)
  const id=Number(page.url().split('/').pop())
  const url=plans+'/'+id
  const first=await (await api.get(url)).json()
  expect(first.orders).toEqual(ids)
  expect(first.pairs).toEqual(plan.pairs)
  expect((await api.delete(orders+'/'+ids[0]+'?version=1')).status()).toBe(409)
  expect((await api.post(orders,{data:{...batch,rows:[rows[0]],id:ids[0],version:1,date:'2027-01-01'}})).status()).toBe(409)
  await page.locator('tbody input').first().uncheck()
  await page.getByRole('button',{name:'Зберегти чернетку'}).click()
  await expect(page.getByRole('status')).toContainText('оновлено')
  expect((await (await api.get(url)).json()).orders).toEqual([ids[1]])
  expect((await api.post(plans,{data:{...plan,id,version:1}})).status()).toBe(409)
  const replay=await (await api.post(plans,{data:plan})).json()
  expect(await (await api.post(plans,{data:plan})).json()).toEqual(replay)
  expect(await (await api.get(plans)).json()).toHaveLength(2)
})
