import {test,expect} from '@playwright/test'
import {prepare} from './routing'

test('UC23, UC24. Автономний запис, зникла відповідь та відновлення моніторингу',async({browser,page})=>{
  test.setTimeout(60000)
  const office=page.request
  const {url,logins,password,driverId,vehicleId,id}=await prepare(office,[1,2])
  await office.post(url+'/calculate',{data:{version:1}})
  const read=async()=> (await (await office.get(url)).json()).calculation.routes[0]
  const {id:routeId}=await read()
  await office.post(url+'/assign',{data:{version:2,items:[{routeId,driverId,vehicleId}]}})
  const driver=await browser.newPage()
  const api=driver.request
  await api.post('/api/login',{data:{email:logins[0],password}})
  await expect.poll(async()=> (await (await api.get('/api/driver/inbox')).json()).length).toBe(1)
  const path='/api/driver/trips/'+(await read()).assignmentId
  const shift=(await (await api.get('/api/driver/shifts')).json())[0]
  await api.post('/api/driver/shifts/'+shift.id+'/start',{data:{}})
  for(const [version,action] of ['start','depart','arrive'].entries())
    expect((await api.post(path,{data:{action,version}})).ok()).toBe(true)
  await page.goto('/#plans/'+id)
  await expect(page.getByText('Оновлення підключено')).toBeVisible()
  const progress=page.locator('.monitor')
  await expect(progress).toContainText('Опрацьовано 0 з 2')
  await expect(progress).toContainText('Остання підтверджена зупинка № 1')
  await expect(page.locator('svg.trips circle[stroke="#133d38"]')).toHaveCount(1)
  driver.on('dialog',d=>d.accept())
  await driver.goto('/#Мої рейси')
  const save=driver.getByText('Зберегти результат',{exact:true})
  await expect(save).toBeVisible()
  await driver.evaluate(async()=>{await navigator.serviceWorker.ready})
  await driver.context().setOffline(true)
  const start=Date.now()
  await save.click()
  const pending=driver.getByText('Черга доставки · 1')
  await expect(pending).toBeVisible()
  await driver.reload()
  await expect(pending).toBeVisible()
  expect((await read()).execution.receipts).toHaveLength(0)
  await expect(progress).toContainText('Опрацьовано 0 з 2')
  const reconnect=Date.now()
  await driver.context().setOffline(false)
  await expect(progress).toContainText('Опрацьовано 1 з 2',{timeout:12000})
  await expect(driver.getByText('У дорозі · Опрацьовано 1')).toBeVisible()
  const first=(await read()).execution.receipts[0]
  expect(Date.parse(first.time)).toBeGreaterThanOrEqual(start)
  expect(Date.parse(first.time)).toBeLessThanOrEqual(reconnect)
  await page.context().setOffline(true)
  await driver.getByText('Прибув на зупинку').click()
  await driver.route('**'+path,async route=>{
    expect((await route.fetch()).ok()).toBe(true)
    await route.abort()
  },{times:1})
  await save.click()
  await expect(driver.getByText(/Сервер недоступний/)).toBeVisible()
  await driver.getByText('Надіслати повторно').click()
  await expect(pending).toHaveCount(0)
  await expect(driver.getByText('Повернення в депо · Опрацьовано 2')).toBeVisible()
  await page.context().setOffline(false)
  await expect(progress).toContainText('Опрацьовано 2 з 2',{timeout:12000})
  const state=(await read()).execution
  expect(state.receipts).toHaveLength(2)
  expect(state.version).toBe(6)
  const reports=await (await office.get('/api/dispatcher/reports?from=2026-11-07&to=2026-11-07')).json()
  expect(reports.plans[0].routes[0].execution.receipts).toHaveLength(2)
  await driver.close()
})

test('UC24. Ручне включення після закриття вікна позначає ризик на карті',async({page})=>{
  const {id,url,orders}=await prepare(page.request,[2,3],false,true)
  await page.request.post(url+'/calculate',{data:{version:1}})
  const r=(await (await page.request.get(url)).json()).calculation.routes[0]
  const changed=await page.request.post(url+'/change',{data:{version:2,action:'add',orderId:orders[1],routeId:r.id,confirm:true}})
  expect(changed.ok()).toBe(true)
  await page.goto('/#plans/'+id)
  await expect(page.locator('.monitor .risk')).toContainText('Вікно 06:00–07:00 · Ризик запізнення')
  await expect(page.locator('svg.trips circle[stroke="#ce4d1b"]')).toHaveCount(1)
})
