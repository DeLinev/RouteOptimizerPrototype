import {test,expect} from '@playwright/test'
import {prepare} from './routing'

test('Диспетчер призначає, відкликає і повторює призначення. Водій бачить один лист',async({page,browser})=>{
  const {url,id,password,logins}=await prepare(page.request,[2,3])
  expect((await page.request.post(url+'/calculate',{data:{version:1}})).ok()).toBeTruthy()
  const driver=await browser.newPage()
  await driver.request.post('/api/login',{data:{email:logins[0],password}})
  const inbox=async()=> (await driver.request.get('/api/driver/inbox')).json()
  await page.goto('/#plans/'+id)
  page.on('dialog',d=>d.accept())
  const assign=page.getByText('Призначити вибрані рейси')
  await assign.click()
  await expect(page.getByText('Зняти призначення')).toBeVisible()
  await expect(page.getByText('Вилучити зупинку')).toHaveCount(0)
  await expect.poll(inbox).toHaveLength(1)
  await driver.goto('/#Сповіщення')
  await expect(driver.getByText('Призначено рейс · план № '+id)).toBeVisible()
  await driver.getByText('Відкрити рейс').click()
  await expect(driver.getByText('План № '+id+' · KA 7000 AA')).toBeVisible()
  await page.getByText('Зняти призначення').click()
  await expect.poll(inbox).toHaveLength(0)
  await assign.click()
  await expect.poll(inbox).toHaveLength(1)
  await expect.poll(async()=> (await (await page.request.get(url)).json()).plan.status).toBe('Assigned')
  await driver.close()
})

test('Дві пари претендують на один рейс. Застаріла версія відхиляється',async({request,browser})=>{
  const {url,driverId,vehicleId,admin,password}=await prepare(request,[1],true)
  await request.post(url+'/calculate',{data:{version:1}})
  const {calculation:c}=await (await request.get(url)).json()
  const routeId=c.routes[0].id
  const data={version:2,items:[{routeId,driverId,vehicleId}]}
  const other=await browser.newContext()
  await other.request.post('/api/login',{data:{email:admin,password}})
  const email='second-'+driverId+'@example.test'
  await other.request.post('/api/admin/staff',{data:{name:'Ірина',role:'Dispatcher',email,phone:'',category:'',license:''}})
  const team=await (await other.request.get('/api/admin/staff')).json()
  const key=team.find((p:{email:string})=>p.email===email).mailbox
  const {token}=await (await other.request.post('/api/mail',{data:{key}})).json()
  await other.request.post('/api/activate',{data:{token,password}})
  expect((await other.request.post('/api/login',{data:{email,password}})).ok()).toBeTruthy()
  const outside=await browser.newContext()
  const foreign=await prepare(outside.request,[2])
  const bad=await request.post(url+'/assign',{data:{version:2,items:[{routeId,driverId:foreign.driverId,vehicleId}]}})
  await outside.close()
  expect((await bad.json()).outcomes[0].ok).toBe(false)
  const answers=await Promise.all([request.post(url+'/assign',{data}),
    other.request.post(url+'/assign',{data:{version:2,items:[{routeId,driverId:c.reserveDrivers[0].id,vehicleId:c.reserveCars[0].id}]}})])
  expect(answers.map(r=>r.status()).sort()).toEqual([200,409])
  const winner=answers[0].status()===200?{driverId,vehicleId}:{driverId:c.reserveDrivers[0].id,vehicleId:c.reserveCars[0].id}
  const saved=(await (await other.request.get(url)).json()).calculation.routes[0]
  expect(saved).toMatchObject({status:'Assigned',assignedDriver:{id:winner.driverId},assignedCar:{id:winner.vehicleId}})
  expect((await request.post(url+'/change',{data:{version:3,action:'remove',routeId,orderId:c.routes[0].stops[0].order.id}})).status()).toBe(409)
  await other.close()
})

test('Повторна перевірка пари після видалення зміни та ремонту авто',async({request,browser})=>{
  const {url,driverId,vehicleId,admin,password}=await prepare(request,[1])
  await request.post(url+'/calculate',{data:{version:1}})
  const {calculation:c}=await (await request.get(url)).json()
  const data={version:2,items:[{routeId:c.routes[0].id,driverId,vehicleId}]}
  const manager=await browser.newContext()
  await manager.request.post('/api/login',{data:{email:admin,password}})
  const car=(await (await manager.request.get('/api/admin/fleet')).json()).vehicles[0]
  const setCar=async(status:string,version:number)=>expect((await manager.request.post('/api/admin/vehicles',
    {data:{...car,status,version}})).ok()).toBeTruthy()
  await setCar('InRepair',car.version)
  const refused=async()=>expect((await (await request.post(url+'/assign',{data})).json()).outcomes[0].ok).toBe(false)
  await refused()
  await setCar('Active',car.version+1)
  const shift=(await (await request.get('/api/dispatcher/calendar')).json()).shifts[0]
  await request.delete('/api/dispatcher/shifts/'+shift.id+'?version='+shift.version)
  await refused()
  await manager.close()
})

if(process.env.REJECT_ASSIGNMENTS==='true') test('Відмова каналу зберігає чернетку',async({request})=>{
  const {url,driverId,vehicleId}=await prepare(request,[1])
  await request.post(url+'/calculate',{data:{version:1}})
  const {calculation:c}=await (await request.get(url)).json()
  const data={version:2,items:[{routeId:c.routes[0].id,driverId,vehicleId}]}
  const res=await (await request.post(url+'/assign',{data})).json()
  expect(res.outcomes[0].message).toContain('не прийнято')
  expect(res.version).toBe(2)
  expect((await (await request.get(url)).json()).calculation).toEqual(c)
})

test('Пакетне призначення повертає результат для кожного рейсу',async({request})=>{
  const {url,driverId,vehicleId}=await prepare(request,[60,60],true)
  await request.post(url+'/calculate',{data:{version:1}})
  const {calculation:c}=await (await request.get(url)).json()
  const reserve={driverId:c.reserveDrivers[0].id,vehicleId:c.reserveCars[0].id}
  const {calculation:{routes}}=await (await request.post(url+'/change',{data:{action:'reserve',version:2,reserve}})).json()
  const send=async(version:number,items:object[])=> (await request.post(url+'/assign',{data:{version,items}})).json()
  const first=await send(3,[{routeId:routes[0].id,driverId,vehicleId},{routeId:routes[1].id,driverId,vehicleId}])
  expect(first.outcomes.map((o:{ok:boolean})=>o.ok)).toEqual([true,false])
  expect((await send(4,[{routeId:routes[1].id,...reserve}])).outcomes[0].ok).toBe(true)
})
