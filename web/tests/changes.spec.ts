import {test,expect,type APIRequestContext} from '@playwright/test'
import {prepare} from './routing'

async function calculate(api:APIRequestContext,loads:number[],reserve=false,late=false){
  const context=await prepare(api,loads,reserve,late)
  const {url}=context
  expect((await api.post(url+'/calculate',{data:{version:1}})).ok()).toBeTruthy()
  const read=async()=> (await api.get(url)).json()
  const original=await read()
  const change=async(data:object)=>api.post(url+'/change',{data:{version:2,...data}})
  return {...context,read,original,change}
}

test('С-02. Одна матриця, дві нові чернетки, резерв не можна додати двічі',async({page})=>{
  const {read,id,original,change}=await calculate(page.request,[60,60],true)
  const before=original.calculation
  expect(before.routes).toHaveLength(1)
  expect(before.remaining).toHaveLength(1)
  const reserve={vehicleId:before.reserveCars[0].id,driverId:before.reserveDrivers[0].id}
  expect((await change({action:'reserve',reserve:{...reserve,driverId:-1}})).status()).toBe(409)
  expect(await read()).toEqual(original)
  await page.goto('/#plans/'+id)
  page.once('dialog',d=>d.accept())
  await page.getByText('Додати пару й перерахувати').click()
  await expect(page.locator('.trip')).toHaveCount(2)
  const after=await read()
  expect(after.plan.status).toBe('Optimized')
  expect(after.calculation.matrix).toEqual(before.matrix)
  expect(after.calculation.remaining).toHaveLength(0)
  expect(after.calculation.routes.every((r:{id:string})=>r.id!==before.routes[0].id)).toBeTruthy()
  expect(after.calculation.reserveCars).toHaveLength(0)
  expect((await change({action:'reserve',version:3,reserve})).status()).toBe(409)
})

test('С-03. Вичерпаний резерв і перенесення без нового розрахунку',async({page})=>{
  const {id,orders,read,original}=await calculate(page.request,[2,3],false,true)
  await page.goto('/#plans/'+id)
  await expect(page.getByText(/Резерв вичерпано/)).toBeVisible()
  await page.getByText('Перенести',{exact:true}).click()
  await expect(page.locator('.capacity')).toContainText('Оптимізовано')
  const saved=await read()
  expect(saved.calculation.routes[0].id).toBe(original.calculation.routes[0].id)
  const rows=await (await page.request.get('/api/dispatcher/resources?date=2026-11-08')).json()
  expect(rows.orders[0]).toMatchObject({id:orders[1],status:'Unassigned'})
})

test('UC16. Скасування недосяжної доставки',async({request})=>{
  const {orders,read,change}=await calculate(request,[2,3],false,true)
  expect((await change({action:'cancel',orderId:orders[1]})).ok()).toBeTruthy()
  const rows=await (await request.get('/api/dispatcher/orders')).json()
  expect(rows[1].status).toBe('Cancelled')
  expect((await read()).plan.status).toBe('Optimized')
})

test('UC16, UC17. Підтвердження перевантаження, I1–I3 і T14',async({page})=>{
  const {id,read,original,orders}=await calculate(page.request,[6,6])
  await page.goto('/#plans/'+id)
  page.once('dialog',d=>d.dismiss())
  await page.getByText('Додати до рейсу').click()
  await expect(page.getByRole('status')).toHaveCount(0)
  expect(await read()).toEqual(original)
  page.on('dialog',d=>d.accept())
  await page.getByText('Додати до рейсу').click()
  const legs=page.locator('.movable')
  await expect(legs).toHaveCount(2)
  await expect(page.locator('.trip .problem')).toContainText('вантажність')
  await page.getByText('↓ Нижче').first().click()
  await expect(legs.first()).toContainText('№ '+orders[1])
  const changed=(await read()).calculation.routes[0]
  expect(changed.duration).toBeGreaterThan(original.calculation.routes[0].duration)
  await legs.first().dragTo(legs.last())
  await expect(legs.first()).toContainText('№ '+orders[0])
  await page.getByText('Вилучити зупинку').last().click()
  await expect(legs).toHaveCount(1)
  await page.getByText('Вилучити зупинку').click()
  await expect(page.locator('.capacity')).toContainText('Рейсів 0')
  await page.reload()
  expect((await read()).calculation.remaining).toHaveLength(2)
})

test('С-02. Після втрати зміни резерву пара і рейси не замінюються частково',async({request})=>{
  const {original,read,change}=await calculate(request,[60,60],true)
  const c=original.calculation
  const reserve={driverId:c.reserveDrivers[0].id,vehicleId:c.reserveCars[0].id}
  const calendar=await (await request.get('/api/dispatcher/calendar')).json()
  const shift=calendar.shifts.find((s:{driverId:number})=>s.driverId===reserve.driverId)
  expect((await request.delete('/api/dispatcher/shifts/'+shift.id+'?version='+shift.version)).ok()).toBeTruthy()
  expect((await change({action:'reserve',reserve})).status()).toBe(409)
  expect(await read()).toEqual(original)
})
