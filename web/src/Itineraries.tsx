import {progress,useLivePlan} from './Monitoring'
import { useState,useEffect } from 'react'
import { request } from './api'
import { fields } from './Office'
import { MapBase } from './Address'
import { amount, type Order } from './Orders'

type Point={latitude:number,longitude:number}
type Car={id:number,plate:string,payload:number,volume:number}
type Person={id:number,name:string}
type Visit={order:Order,arrival:string,travel:number,km:number,wait:number}
export type Trip={execution?:import('./DriverDay').Execution,assignedDriver?:Person,assignedCar?:Car,id:string,car:Car,driver:Person,start:string,end:string,duration:number,distance:number,
  weight:number,volume:number,stops:Visit[],warnings:string[],status:string}
export type Result={depot:Point & {name:string,address:string},routes:Trip[],remaining:{order:Order,reasons:string[]}[],
  reserveCars:Car[],reserveDrivers:Person[],matrix:{id:string,points:(Point & {normalizedAddress:string})[],km:number[][],minutes:number[][]}}
export type Job={id:string,started:string,finished?:string,error?:string}
const clock=(s:string)=>s.slice(11,16)
const km=(n:number)=>amount(Math.round(n*100)/100)
const colors=['#006457','#964217','#5047a5','#94526a','#336d9d']

function MapView({result}:{result:Result}) {
  const [index,focus]=useState(-1)
  const {routes,depot}=result
  const [now,tick]=useState(Date.now)
  useEffect(()=>{const timer=setInterval(()=>tick(Date.now()),30000);return ()=>clearInterval(timer)},[])
  const visible=routes.map((route,i)=>({route,i,...progress(route,now)})).filter(({i})=>index<0||i===index)
  const pts=[depot,...visible.flatMap(({route})=>route.stops.map(s=>s.order))]
  const lat=pts.map(p=>p.latitude),lon=pts.map(p=>p.longitude)
  const a=(Math.min(...lat)+Math.max(...lat))/2,b=(Math.min(...lon)+Math.max(...lon))/2
  const f=Math.max(.01,Math.cos(a*Math.PI/180))
  const scale=Math.min(60000,210/(Math.max(...lat)-Math.min(...lat)),430/(f*(Math.max(...lon)-Math.min(...lon))))
  const x=(n:number)=>250+(n-b)*scale*f
  const y=(n:number)=>135-(n-a)*scale
  const xy=(p:Point)=>x(p.longitude)+','+y(p.latitude)
  return <>
    <div className="bar"><h3>Карта рейсів</h3>
      <select aria-label="Показати рейс" value={index} onChange={e=>focus(+e.target.value)}>
        <option value="-1">Усі рейси</option>
        {routes.map((r,i)=><option key={r.id} value={i}>{i+1} · {(r.assignedCar||r.car).plate}</option>)}
      </select></div>
    <svg className="trips" viewBox="0 0 500 270" aria-label="Карта рейсів">
      <MapBase x={x} y={y} scale={scale}/>
      {visible.map(({route,i,last,forecast})=><g key={route.id} fill={colors[i%colors.length]}>
        <polyline points={[depot,...route.stops.map(s=>s.order),depot].map(xy).join(' ')}
          fill="none" stroke={colors[i%colors.length]} strokeWidth="3" strokeLinejoin="round"/>
        {route.stops.map(({order,arrival},j)=><g key={order.id} transform={'translate('+xy(order)+')'}>
          <title>{order.address} · {clock(arrival)} · {order.name}</title>
          {j===last&&<circle r="17" fill="none" stroke="#133d38" strokeWidth="3"/>}
          {forecast[j]?.risk&&<circle r="14" fill="none" stroke="#ce4d1b" strokeWidth="3"/>}
          <circle r="10" stroke="white" strokeWidth="2"/>
          <text textAnchor="middle" y="4" fontSize="11" fill="white">{j+1}</text>
        </g>)}
      </g>)}
      <g transform={'translate('+xy(depot)+')'}><title>{depot.address}</title>
        <rect x="-11" y="-11" width="22" height="22" fill="#103e42" rx="4"/><text fill="#bbf279" textAnchor="middle" y="5">Д</text></g>
    </svg>
    <div className="monitor">
      {visible.map(({route:r,i,last,phase,forecast})=><div key={r.id}>
        <strong>Рейс {i+1} · {(r.assignedCar||r.car).plate} · {phase||labels[r.status]}</strong>
        {r.execution&&<div>Опрацьовано {r.execution.index} з {r.stops.length} · {last<0?'Виїзд із депо ще не підтверджено зупинкою':'Остання підтверджена зупинка № '+(last+1)}</div>}
        {forecast.map((f,j)=>f&&<div key={j} className={f.risk?'risk':''}>
          № {j+1} · Прогноз {f.time} · Вікно {r.stops[j].order.start.slice(0,5)}–{r.stops[j].order.end.slice(0,5)}{f.risk?' · Ризик запізнення':''}
        </div>)}
      </div>)}
      <small>Темне кільце – остання підтверджена зупинка. Помаранчеве – ризик запізнення.</small>
    </div>
    <small>Д · {depot.name}. Лінії показують порядок зупинок без деталізації доріг.</small>
  </>
}

function Matrix({matrix}:{matrix:Result['matrix']}) {
  const [from,choose]=useState(0)
  return <details className="original">
    <summary>Матриця відстаней і часу · точок {matrix.points.length}</summary>
    <label>Звідки<select value={from} onChange={e=>choose(+e.target.value)}>
      {matrix.points.map((p,i)=><option key={i} value={i}>{p.normalizedAddress}</option>)}
    </select></label>
    {matrix.points.map((p,j)=><div className="leg" key={j}>
      {p.normalizedAddress} · {km(matrix.km[from][j])} км · {matrix.minutes[from][j]} хв
    </div>)}
  </details>
}

type Change = {action:string,routeId?:string,orderId?:number,sequence?:number[],date?:string,
  reserve?:{vehicleId:number,driverId:number}}

import {Assignments,labels} from './Assignments'
export function Itineraries({initial,id,version,date,depotId}:{depotId:number,initial:Result,id:number,version:number,date:string}) {
  const [result,display]=useState(initial)
  const [revision,update]=useState(version)
  const live=useLivePlan(id,revision,(data,v)=>{display(data);update(v)})
  const [busy,wait]=useState(false)
  const [error,fail]=useState('')
  const [message,tell]=useState('')
  const tomorrow=new Date(Date.parse(date)+86400000).toISOString().slice(0,10)
  async function change(data:Change) {
    if (busy) return
    wait(true);fail('');tell('')
    try {
      const submit=(confirm:boolean)=>request('dispatcher/plans/'+id+'/change',{...data,version:revision,confirm})
      let response=await submit(false)
      if (response.warnings?.length) {
        if(!window.confirm(response.warnings.join('\n')+'\nЗберегти зміни в чернетці?')) return
        response=await submit(true)
      }
      display(response.calculation)
      update(response.version)
      tell(data.action==='reserve'?'Рейси розраховано повторно.':'Зміни збережено.')
    } catch (e) {fail((e as Error).message)}
    finally {wait(false)}
  }
  function reorder(route:Trip,from:number,to:number) {
    if (busy||from===to||from<0||to<0||from>=route.stops.length||to>=route.stops.length) return
    const sequence=route.stops.map(s=>s.order.id)
    sequence.splice(to,0,sequence.splice(from,1)[0])
    change({action:'reorder',routeId:route.id,sequence})
  }
  const {routes,remaining}=result
  return <>
    <div className="bar"><h2>План № {id}</h2><a href="#plans">Усі плани</a></div>
    <div className="capacity">{remaining.length?'Потрібне рішення':routes.length&&routes.every(r=>r.status==='Completed')?'Завершено':
      routes.some(r=>r.execution)?'У роботі':routes.length&&routes.every(r=>r.status==='Assigned')?'Призначено':'Оптимізовано'} · Рейсів {routes.length} · Без рейсу {remaining.length}
      <div>Загальний пробіг {km(routes.reduce((sum,r)=>sum+r.distance,0))} км</div></div>
    <p>Дата доставки · {date.split('-').reverse().join('.')} · {result.depot.name}</p>
    <small>{live}</small>
    <div className="trip-feedback">
      {error && <p role="alert">{error}</p>}
      {(busy||message) && <p role="status">{busy?'Оновлюємо рейси…':message}</p>}
    </div>
    {!!routes.length && <MapView key={routes.map(r=>r.id).join()} result={result}/>}
    <Matrix matrix={result.matrix}/>
    {!!routes.length&&<Assignments {...{id,date,depotId,routes,revision,busy,wait}} refresh={(data,v)=>{display(data);update(v);tell('');fail('')}}/>}
    {routes.map((r,i)=><div className="trip" key={r.id}>
      <h3 style={{color:colors[i%colors.length]}}>Рейс {i+1} · {(r.assignedCar||r.car).plate} · {labels[r.status]}</h3>
      <p>{r.assignedDriver?'Водій':'Запропонований водій'} · {(r.assignedDriver||r.driver).name}<br/>
        {clock(r.start)}–{clock(r.end)} · {r.duration} хв · {km(r.distance)} км<br/>
        {amount(r.weight)} / {amount((r.assignedCar||r.car).payload)} кг · {amount(r.volume)} / {amount((r.assignedCar||r.car).volume)} м³</p>
      {r.execution&&<p>Виконано зупинок {r.execution.index} з {r.stops.length} · Доставлено {r.execution.receipts.filter(e=>e.success).length}</p>}
      {r.warnings.map(w=><p className="problem" key={w}>{w}</p>)}
      {r.stops.map((s,j)=><div className="leg movable" key={s.order.id}
        draggable={!busy&&r.status==='Draft'} onDragStart={e=>e.dataTransfer.setData('text/plain',r.id+':'+j)}
        onDragOver={e=>e.preventDefault()} onDrop={e=>{
          e.preventDefault()
          const [route,from]=e.dataTransfer.getData('text/plain').split(':')
          if(r.status==='Draft'&&route===r.id && Number.isInteger(+from)) reorder(r,+from,j)
        }}>
        <strong>{j+1}. {clock(s.arrival)} · № {s.order.id} · {s.order.name}</strong>
        {r.execution?.receipts[j]&&<div>{r.execution.receipts[j].success?'Доставлено':'Не доставлено · '+r.execution.receipts[j].reason}</div>}
        <div>{s.order.address} · {s.order.start.slice(0,5)}–{s.order.end.slice(0,5)}</div>
        <small>Переїзд {km(s.km)} км, {s.travel} хв · Очікування {s.wait} хв · Обслуговування {s.order.minutes} хв</small>
        {r.status==='Draft'&&<div className="actions">
          <button disabled={busy||!j} className="sub" onClick={()=>reorder(r,j,j-1)}>↑ Вище</button>
          <button disabled={busy||j===r.stops.length-1} className="sub" onClick={()=>reorder(r,j,j+1)}>↓ Нижче</button>
          <button disabled={busy} className="danger" onClick={()=>{
            if(r.stops.length>1 || confirm('Це остання зупинка. Вилучити чернетку рейсу?'))
              change({action:'remove',routeId:r.id,orderId:s.order.id})
          }}>Вилучити зупинку</button>
        </div>}
      </div>)}
      <div className="leg">{clock(r.end)} · Повернення в депо «{result.depot.name}»</div>
    </div>)}
    {remaining.length>0 && <>
      <h3>Нерозподілені замовлення</h3>
      {routes.every(r=>r.status==='Draft') && result.reserveCars.length && result.reserveDrivers.length ?
        <form className="original" key={revision} onSubmit={e=>{
          const f=fields(e)
          if(confirm('Замінити попередні чернетки результатом нового розрахунку?'))
            change({action:'reserve',reserve:{vehicleId:+f.vehicle,driverId:+f.driver}})
        }}>
          <fieldset disabled={busy}>
            <div className="coords">
              <label>Резервне авто<select name="vehicle">
                {result.reserveCars.map(v=><option key={v.id} value={v.id}>{v.plate} · {v.payload} кг · {amount(v.volume)} м³</option>)}
              </select></label>
              <label>Вільний водій<select name="driver">
                {result.reserveDrivers.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}
              </select></label>
            </div>
            <button>Додати пару й перерахувати</button>
          </fieldset>
        </form>:<p>Резерв вичерпано. Виберіть дію для кожного замовлення.</p>}
    </>}
    {remaining.map(({order,reasons})=><div key={order.id} className="leg">
      <strong>№ {order.id} · {order.name}</strong><div>{order.address}</div>
      <small>{amount(order.weight)} кг · {amount(order.volume)} м³ · {order.start.slice(0,5)}–{order.end.slice(0,5)}</small>
      {reasons.map(s=><div className="problem" key={s}>{s}</div>)}
      {routes.some(r=>r.status==='Draft') && <form className="actions"  onSubmit={e=>{
        const f=fields(e)
        change({action:'add',routeId:f.route,orderId:order.id})
      }}>
        <select name="route" aria-label="Вибір рейсу">{routes.map((r,i)=>
          <option key={r.id} disabled={r.status!=='Draft'} value={r.id}>Рейс {i+1} · {(r.assignedCar||r.car).plate}</option>)}</select>
        <button disabled={busy}>Додати до рейсу</button>
      </form>}
      <form className="actions" onSubmit={e=>{
        const f=fields(e)
        change({action:'postpone',orderId:order.id,date:f.date})
      }}>
        <input aria-label="Нова дата доставки" required type="date" name="date" min={tomorrow} defaultValue={tomorrow}/>
        <button disabled={busy} className="sub">Перенести</button>
        <button disabled={busy} className="danger" type="button" onClick={()=>{
          if(confirm('Скасувати замовлення № '+order.id+'?')) change({action:'cancel',orderId:order.id})
        }}>Скасувати замовлення</button>
      </form>
    </div>)}
  </>
}
