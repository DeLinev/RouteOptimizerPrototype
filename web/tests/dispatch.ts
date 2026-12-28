import { expect, type APIRequestContext } from '@playwright/test'
import { randomUUID } from 'node:crypto'

export async function office(api:APIRequestContext,reserve=false) {
  const account = {company:'Доставка',name:'Олена',email:randomUUID()+'@example.test',password:randomUUID(),
    address:'Київ',latitude:50,longitude:30}
  expect((await api.post('/api/register',{data:account})).ok()).toBeTruthy()
  await api.post('/api/login',{data:account})
  const depotId=(await (await api.get('/api/admin/fleet')).json()).depots[0].id
  const email=randomUUID()+'@example.test'
  const logins:string[]=[]
  for(const role of (reserve?['Driver','Driver','Dispatcher']:['Driver','Dispatcher'])) {
    const data={name:'Тарас',role,email:role==='Driver'?randomUUID()+'@example.test':email,phone:'',category:'',license:''}
    if(role==='Driver') logins.push(data.email)
    await api.post('/api/admin/staff',{data})
    const key=(await (await api.get('/api/admin/staff')).json()).find((p:{email:string})=>p.email===data.email).mailbox
    const {token}=await (await api.post('/api/mail',{data:{key}})).json()
    await api.post('/api/activate',{data:{token,password:account.password}})
  }
  expect((await api.get('/api/dispatcher/orders')).status()).toBe(403)
  const vehicle = {plate:'KA 7000 AA',make:'Ford',model:'Transit',payload:reserve?100:10,volume:1,category:'B',status:'Active',depotId}
  const {id:vehicleId}=await (await api.post('/api/admin/vehicles',{data:vehicle})).json()
  if(reserve) await api.post('/api/admin/vehicles',{data:{...vehicle,plate:'KA 7001 AA'}})
  await api.post('/api/login',{data:{email,password:account.password}})
  const driverId=(await (await api.get('/api/dispatcher/calendar')).json()).drivers[0].id
  return {depotId,driverId,vehicleId,logins,password:account.password,email,admin:account.email}
}
