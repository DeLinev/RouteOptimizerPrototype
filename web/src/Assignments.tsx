import {useEffect,useState} from 'react'
import {request} from './api'
import type {Result,Trip} from './Itineraries'

type Options={vehicles:{id:number,depotId:number,status:string,plate:string,payload:number,volume:number}[],
  drivers:{id:number,name:string,hours:string,reason?:string}[]}
type Outcome={routeId:string,message:string,ok:boolean}
export const labels:Record<string,string>={Draft:'Чернетка',Optimized:'Оптимізовано',Assigned:'Призначено',
  InProgress:'У роботі',Suspended:'Пауза',Completed:'Завершено'}

export function Assignments({id,depotId,date,routes,revision,refresh,busy,wait}:{
  id:number,depotId:number,date:string,routes:Trip[],revision:number,refresh:(data:Result,v:number)=>void,
  busy:boolean,wait:(b:boolean)=>void}){
  const [options,set]=useState<Options>()
  const [outcomes,show]=useState<Outcome[]>([])
  const [error,fail]=useState('')
  useEffect(()=>{request('dispatcher/resources?date='+date).then(set).catch(e=>fail(e.message))},[date,revision])
  async function submit(items:object[]){
    if(!items.length){fail('Позначте потрібні рейси.');return}
    if(busy || !confirm('Підтвердити дію для рейсів ('+items.length+')?'))return
    wait(true);fail('');show([])
    const url='dispatcher/plans/'+id
    try{
      const result=await request(url+'/assign',{version:revision,items})
      refresh(result.calculation,result.version)
      show(result.outcomes)
    }catch(e){
      fail((e as Error).message)
      const current=await request(url).catch(()=>null)
      if(current?.calculation) refresh(current.calculation,current.plan.version)
    }finally{wait(false)}
  }
  return <form className="original" key={revision} onSubmit={e=>{
    e.preventDefault()
    const f=new FormData(e.currentTarget)
    submit(f.getAll('chosen').map(routeId=>({routeId,driverId:Number(f.get('d'+routeId)),vehicleId:Number(f.get('v'+routeId))})))
  }}>
    <h3>Призначення рейсів</h3>
    <fieldset disabled={busy}>
      {routes.map((r,i)=>{
        const outcome=outcomes.find(o=>o.routeId===r.id)
        return <div className="leg" key={r.id}>
          <strong>Рейс {i+1} · {r.start.slice(11,16)}–{r.end.slice(11,16)} · {r.weight.toFixed(1)} кг</strong>
          {r.status==='Draft'?options&&<>
            <label><input type="checkbox" name="chosen" value={r.id} defaultChecked={routes.length===1}/> Вибрати рейс {i+1}</label>
            <div className="coords">
              <label>Водій<select name={'d'+r.id} defaultValue={r.driver.id}>
                {options.drivers.map(d=><option key={d.id} disabled={!!d.reason} value={d.id}>{d.name} № {d.id} · {d.reason||d.hours}</option>)}
              </select></label>
              <label>Автомобіль<select name={'v'+r.id} defaultValue={r.car.id}>
                {options.vehicles.filter(v=>v.depotId===depotId).map(v=><option key={v.id} disabled={v.status!=='Active'} value={v.id}>
                  {v.plate} · {v.status==='Active'?v.payload+' кг / '+v.volume+' м³':'Недоступне'}</option>)}
              </select></label>
            </div>
          </>:<div>{r.assignedDriver?.name} · {r.assignedCar?.plate} · {labels[r.status]}
            {r.status==='Assigned'&&<button className="sub" type="button" onClick={()=>submit([{routeId:r.id,revoke:true}])}>Зняти призначення</button>}
          </div>}
          {outcome&&<p role={outcome.ok?'status':'alert'}>Рейс {i+1} · {outcome.message}</p>}
        </div>
      })}
      {options&&routes.some(r=>r.status==='Draft')&&<button>Призначити вибрані рейси</button>}
    </fieldset>
    {error&&<p role="alert">{error}</p>}
  </form>
}

export type Message={id:string,planId:number,delivered:string,depot:Result['depot'],route:Trip}
export function Inbox(){
  const [items,set]=useState<Message[]>()
  const [error,fail]=useState('')
  useEffect(()=>{
    let active=true
    async function read(){
      try{const data=await request('driver/inbox');if(active){set(data);fail('')}}
      catch(e){if(active)fail((e as Error).message)}
    }
    read()
    const timer=setInterval(read,5000)
    return ()=>{active=false;clearInterval(timer)}
  },[])
  return <><h2>Сповіщення</h2>{error&&<p role="alert">{error}</p>}
    {items?.length===0&&<p>Сповіщень поки немає.</p>}
    {items?.map(({id,delivered,planId,depot,route:r})=><div className="trip" key={id}>
      <small>{new Date(delivered).toLocaleString('uk-UA',{timeZone:'Europe/Kyiv'})}</small>
      <h3>Призначено рейс · план № {planId}</h3>
      <p>{r.start.slice(0,10)} · {r.start.slice(11,16)}–{r.end.slice(11,16)} · {r.assignedCar?.plate}</p>
      <div>{depot.name} · {depot.address}</div>
      <details><summary>Зупинки ({r.stops.length}) · {labels[r.status]}</summary>
        {r.stops.map(s=><div key={s.order.id}>{s.arrival.slice(11,16)} · {s.order.address}</div>)}
      </details>
      <a href={'#trips/'+id}>Відкрити рейс</a>
    </div>)}</>
}
