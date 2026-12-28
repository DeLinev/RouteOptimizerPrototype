import {test,expect} from '@playwright/test'
import {prepare} from './routing'

test('UC25. Пошук змін, фільтри, сторінки, права та деактивація',async({request,page,browser})=>{
  const {email,admin,password,vehicleId,driverId,url}=await prepare(request,[2])
  const api=page.request
  const login={email:admin,password}
  await api.post('/api/login',{data:login})
  const history='/api/admin/history'
  expect((await request.get(history)).status()).toBe(403)
  const read=async(params:string)=>{
    const res=await api.get(history+'?'+params)
    expect(res.status()).toBe(200)
    return res.json()
  }
  const car=(await (await api.get('/api/admin/fleet')).json()).vehicles[0]
  const saved=await api.post('/api/admin/vehicles',{data:{...car,payload:20}})
  expect(saved.ok()).toBe(true)
  const key=saved.headers()['x-request-id']
  const events=await read('q='+key)
  expect(events.total).toBe(1)
  expect(JSON.parse(events.items[0].changes)).toEqual({payload:[10,20]})
  const other=await browser.newContext()
  const org=await prepare(other.request,[1])
  await other.request.post('/api/login',{data:{email:org.admin,password:org.password}})
  expect((await (await other.request.get(history+'?q='+key)).json()).total).toEqual(0)
  await other.close()
  await page.goto('/#Журнал дій')
  await page.getByLabel('Пошук').fill(key)
  await page.getByText('Змінені поля (1)').click()
  await expect(page.getByText('Вантажність, кг · 10 → 20')).toBeVisible()
  await page.getByText('Відкрити об’єкт').click()
  await expect(page.getByText(/KA 7000 AA/)).toBeVisible()
  await request.post(url+'/calculate',{data:{version:1}})
  const route=(await (await request.get(url)).json()).calculation.routes[0]
  await request.post(url+'/assign',{data:{version:2,items:[{routeId:route.id,driverId,vehicleId:-1}]}})
  const dispatcher=(await (await api.get('/api/admin/staff')).json()).find((x:{email:string})=>x.email===email)
  const result=await api.post('/api/admin/staff/'+dispatcher.id+'/deactivate?version='+dispatcher.version,{data:{}})
  expect(result.ok()).toBe(true)
  const period='from=2020-01-01&to=2099-12-31&employee='+dispatcher.id+'&entity=route&number='+route.id
  const series=await read(period+'&oldest=true')
  expect(series.items.map((x:{action:string})=>x.action)).toEqual(['create','assign'])
  const refused=await read(period+'&action=assign&outcome=rejected')
  expect(refused.items[0]).toMatchObject({role:'Dispatcher',name:'Тарас',reason:expect.stringContaining('зміну')})
  expect((await read('q=neverfindthis')).total).toBe(0)
  for(let i=0;i<12;i++)await api.post('/api/admin/vehicles',{data:car})
  const second=await read('page=2')
  expect(second.items.length).toBeGreaterThan(0)
  for(const fragment of [password,email,admin,'password_hash','token_hash'])expect(JSON.stringify(second)).not.toContain(fragment)
})

if(process.env.MATRIX_DELAY_MS==='6000')test('Тайм-аут матриці залишає код запиту в журналі',async({request})=>{
  const {url,admin,password}=await prepare(request,[2])
  const res=await request.post(url+'/calculate',{data:{version:1}})
  expect(res.status()).toBe(409)
  const key=res.headers()['x-request-id']
  await request.post('/api/login',{data:{email:admin,password}})
  const data=await (await request.get('/api/admin/history?q='+key)).json()
  expect(data.items[0].reason).toContain('строк очікування')
  console.log('Timeout request',key)
})
