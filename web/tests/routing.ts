import {expect,type APIRequestContext} from '@playwright/test'
import {randomUUID} from 'node:crypto'
import {office} from './dispatch'

export async function prepare(api:APIRequestContext,loads:number[],reserve=false,late=false){
  const {driverId,vehicleId,depotId,...credentials}=await office(api,reserve)
  const date='2026-11-07'
  const shift={driverId,date,start:'08:00:00',end:'18:00:00',work:true,pause:30}
  if(reserve) {
    const {drivers}=await (await api.get('/api/dispatcher/calendar')).json()
    const second=drivers.find((d:{id:number})=>d.id!==driverId)
    await api.post('/api/dispatcher/shifts',{data:{shift:{...shift,driverId:second.id},days:1}})
  }
  expect((await api.post('/api/dispatcher/shifts',{data:{shift,days:1}})).ok()).toBeTruthy()
  const rows=loads.map((n,i)=>({number:i+1,data:{
    name:'Одержувач '+(i+1),phone:'0501122334',address:'Адреса '+i,latitude:50.01+i*.01,longitude:30.01+i*.02,
    weight:String(n),volume:'0.1',start:i&&late?'06:00':'10:00',end:i&&late?'07:00':'16:00',minutes:'10'
  }}))
  const saved=await (await api.post('/api/dispatcher/orders',{data:{date,rows,key:randomUUID().replaceAll('-','')}})).json()
  const orders=saved.map((o:{id:number})=>o.id)
  const data={orders,key:randomUUID(),date,depotId,pairs:[{vehicleId,driverId}]}
  const {id}=await (await api.post('/api/dispatcher/plans',{data})).json()
  expect(id).toBeTruthy()
  const url='/api/dispatcher/plans/'+id
  return {url,id,orders,date,driverId,vehicleId,...credentials}
}
