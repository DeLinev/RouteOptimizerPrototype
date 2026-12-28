import {test,expect} from '@playwright/test'
import {readFileSync} from 'node:fs'
import {execFileSync} from 'node:child_process'
import {prepare} from './routing'

test('T4–T13. Дві зупинки, два відновлення руху та фактична зміна',async({request,page,browser})=>{
  test.setTimeout(150000)
  // Окремі cookie диспетчера і водія.
  const {url,admin,logins,password,driverId,vehicleId}=await prepare(request,[2,3],true)
  await request.post(url+'/calculate',{data:{version:1}})
  const read=async()=> (await request.get(url)).json()
  const route=(await read()).calculation.routes[0]
  const data={version:2,items:[{routeId:route.id,driverId,vehicleId}]}
  await request.post(url+'/assign',{data:{version:2,items:[{routeId:route.id,driverId:-1,vehicleId}]}})
  const response=await (await request.post(url+'/assign',{data})).json()
  const id=response.calculation.routes[0].assignmentId
  const endpoint='/api/driver/trips/'+id
  const driver=page.request
  await driver.post('/api/login',{data:{email:logins[0],password}})
  const foreign=await browser.newContext()
  await foreign.request.post('/api/login',{data:{email:logins[1],password}})
  expect((await foreign.request.post(endpoint,{data:{version:0,action:'start'}})).status()).toBe(404)
  expect(await (await foreign.request.get('/api/driver/inbox')).json()).toHaveLength(0)
  const inbox=async()=> (await (await driver.get('/api/driver/inbox')).json())[0]
  await expect.poll(inbox).toBeTruthy()
  const reject=async(action:string,version:number,orderId=0)=>expect((await driver.post(endpoint,
    {data:{version,action,orderId}})).status()).toBe(409)
  await reject('start',0)
  await page.setViewportSize({width:375,height:812})
  page.on('dialog',d=>d.accept())
  await page.goto('/#Мої рейси')
  const click=async(name:string)=>page.getByRole('button',{name}).click({timeout:8000})
  const fits=async()=>expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  await click('Розпочати зміну')
  await click('Розпочати рейс')
  await expect(page.getByText('Завантаження · Опрацьовано')).toBeVisible()
  await fits()
  const periods=async()=> (await (await driver.get('/api/driver/shifts')).json())[0]
  const shift=await periods()
  expect((await driver.post('/api/driver/shifts/'+shift.id+'/end', {data:{}})).status()).toBe(409)
  expect(await (await request.post(url+'/assign',{data:{version:4,items:[{routeId:route.id,revoke:true}]}})).json()).toMatchObject({outcomes:[{ok:false}]})
  await click('Виїхати з депо')
  await expect(page.getByText('У дорозі · Опрацьовано')).toBeVisible()
  const point=route.stops[0].order
  await expect(page.locator('.capacity a[target="_blank"]')).toHaveAttribute('href',
    'https://www.google.com/maps/dir/?api=1&destination='+point.latitude+','+point.longitude)
  await reject('deliver',2,route.stops[0].order.id)
  async function pause(phase:string){
    await click('Призупинити рейс')
    await expect(page.getByText('Зупинено о')).toBeVisible()
    if(process.env.RESTART_CHECK==='1' && process.env.COMPOSE_PROJECT_NAME==='mapz-next-check'){
      execFileSync('docker',['compose','-p','mapz-next-check','restart','app'],{cwd:'..',windowsHide:true})
      await expect.poll(async()=> (await driver.get('/api/health')).ok(),{timeout:30000}).toBe(true)
    }
    await page.reload()
    await expect(page.getByText('Зупинено о')).toContainText(phase)
    await click('Продовжити рух')
    await expect(page.getByText(phase+' · Опрацьовано')).toBeVisible()
  }
  await pause('У дорозі')
  await click('Прибув на зупинку')
  await page.getByLabel('Коментар').fill('Передано особисто')
  const photo=await page.locator('h2').screenshot()
  await page.getByLabel('Фото').setInputFiles({name:'receipt.png',mimeType:'image/png',buffer:photo})
  await fits()
  await click('Зберегти результат')
  await expect(page.getByText('У дорозі · Опрацьовано 1')).toBeVisible()
  const proof=endpoint+'/photo/'+route.stops[0].order.id
  expect((await driver.get(proof)).headers()['content-type']).toBe('image/jpeg')
  expect((await foreign.request.get(proof)).status()).toBe(404)
  await foreign.close()
  await click('Прибув на зупинку')
  await page.getByLabel('Результат доставки').selectOption('fail')
  const state=(await inbox()).route.execution
  await reject('deliver',state.version,route.stops[0].order.id)
  expect((await driver.post(endpoint,{data:{action:'fail',version:state.version,orderId:route.stops[1].order.id}})).status()).toBe(400)
  await page.getByLabel('Причина невдачі').fill('Клієнт відсутній')
  await click('Зберегти результат')
  await expect(page.getByText('Повернення в депо · Опрацьовано 2')).toBeVisible()
  await pause('Повернення в депо')
  const dashboard=await browser.newPage({storageState:await request.storageState(),viewport:{width:375,height:812}})
  await dashboard.goto('/#Сьогодні')
  await dashboard.getByText(/Останній план/).click()
  await dashboard.getByRole('button',{name:/Невдалі спроби/}).click()
  await expect(dashboard.locator('.lineItem')).toContainText('Клієнт відсутній')
  await dashboard.goto('/#Аналітика')
  await dashboard.getByText(/Останній план/).click()
  const cards=dashboard.locator('.kpis>div')
  await expect(cards.nth(0)).toContainText('2/2')
  await expect(cards.nth(1)).toContainText('1/2')
  await expect(cards.nth(2)).toContainText('0/1')
  await expect(dashboard.locator('.dayRow')).toContainText('1 / 2 / 2')
  await dashboard.getByLabel('Автомобіль').selectOption(String(vehicleId))
  await dashboard.getByLabel('Водій').selectOption(String(driverId))
  await dashboard.locator('summary').click()
  await expect(dashboard.locator('.lineItem')).toHaveCount(2)
  expect(await dashboard.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(375)
  await click('Завершити рейс')
  await expect(page.getByText('Завершено · Опрацьовано 2 з 2 · Доставлено 1')).toBeVisible()
  await expect(cards.nth(2)).toContainText('1/1',{timeout:12000})
  const download=dashboard.waitForEvent('download')
  await dashboard.getByText('Завантажити JSON').click()
  const report=JSON.parse(readFileSync(await (await download).path(),'utf8'))
  expect(report.summary).toMatchObject({attempts:2,delivered:1,completed:1,reasons:{'Клієнт відсутній':1}})
  expect(report.series[0].attempts).toBe(2)
  expect(report.detail[0].stops).toHaveLength(2)
  await dashboard.close()
  await click('Завершити зміну')
  await expect(page.getByText('Кінець зміни ·')).toBeVisible()
  await expect.poll(async()=> (await read()).plan.status).toBe('Completed')
  const calendar=await (await request.get('/api/dispatcher/calendar')).json()
  expect(calendar.actual[0]).toEqual(await periods())
  const receipts=(await inbox()).route.execution.receipts
  expect(receipts).toMatchObject([{success:true,photo:true,comment:'Передано особисто'},{success:false,reason:'Клієнт відсутній'}])
  const orders=await (await request.get('/api/dispatcher/orders')).json()
  expect(orders.map((o:{status:string})=>o.status).sort()).toEqual(['Delivered','Failed'])
  await request.post('/api/login',{data:{email:admin,password}})
  const outsider=await browser.newContext()
  const visitor={company:'Інша',name:'Ірина',email:crypto.randomUUID()+'@example.test',password,address:'Київ',latitude:50,longitude:30}
  await outsider.request.post('/api/register',{data:visitor})
  await outsider.request.post('/api/login',{data:visitor})
  const query='/reports?from=2026-11-07&to=2026-11-07'
  expect(await (await outsider.request.get('/api/admin'+query+'&daily=true')).json()).toMatchObject({plans:[],orders:[],cars:[]})
  await outsider.close()
  expect((await driver.get('/api/admin'+query)).status()).toBe(403)
  expect((await (await request.get('/api/admin'+query)).json()).plans).toHaveLength(1)
  expect((await request.get('/api/admin/reports?from=2025-01-01&to=2026-01-01')).status()).toBe(400)
  const logs=await (await request.get('/api/admin/history?number='+route.id+'&oldest=true')).json()
  expect(logs.items[0].action).toBe('create')
  expect(logs.items[1].outcome).toBe('rejected')
  expect(logs.items.at(-1).action).toBe('complete')
  expect(logs.items.filter((x:{action:string,outcome:string})=>x.action==='deliver'&&x.outcome==='success')).toHaveLength(1)
})
