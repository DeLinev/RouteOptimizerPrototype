import { useEffect, useState } from 'react'
import {labels} from './Assignments'
import { Itineraries, type Result, type Job } from './Itineraries'
import { request } from './api'
import { amount, today, type Order } from './Orders'
import { useRecords } from './Office'

type Summary = { id:number,date:string,depotId:number,depot:string,creator:string,creatorId:number,
  createdAt:string,status:string,version:number,totalOrders:number,totalVehicles:number }
type Pair = {vehicleId:number,driverId:number}
type Details = {plan:Summary,orders:number[],pairs:Pair[],snapshot?:string,calculation?:Result,job?:Job}
type Vehicle = {id:number,depotId:number,plate:string,make:string,model:string,payload:number,volume:number,status:string}
type Resources = { depots:{id:number,name:string,hours:string,active:boolean}[], orders:Order[],
  vehicles:Vehicle[],drivers:{id:number,name:string,reason:string|null,hours:string}[] }
type Original = {date:string,createdAt:string,dispatcher:{id:number,name:string,email:string,phone:string,workPhone:string},
  depot:{id:number,name:string,address:string,hours:string,contact:string},orders:Order[],vehicle:Vehicle}
const fmt=(s:string)=>s.split('-').reverse().join('.')

function Snapshot({json}:{json:string}) {
  const {date,createdAt,depot,dispatcher,orders,vehicle}:Original=JSON.parse(json)
  return <details className="original">
    <summary>Початковий склад плану № 42</summary>
    <p>Доставка {fmt(date)} · створено {fmt(createdAt.slice(0,10))} о {createdAt.slice(11,16)}</p>
    <p>Диспетчер № {dispatcher.id} · {dispatcher.name} · {dispatcher.email}<br/>{dispatcher.phone} · {dispatcher.workPhone}</p>
    <p>Депо № {depot.id} · {depot.name} · {depot.address}<br/>{depot.hours} · {depot.contact}</p>
    <p>Авто № {vehicle.id} · {vehicle.plate} · {vehicle.make} {vehicle.model} · {vehicle.payload} кг · {amount(vehicle.volume)} м³</p>
    {orders.map(o=><p key={o.id}>№ {o.id} · {o.name} · {o.phone} · {o.address}<br/>
      {o.start}–{o.end} · {o.minutes} хв · {amount(o.weight)} кг · {amount(o.volume)} м³</p>)}
  </details>
}

export function Plans({route}:{route:string}) {
  const id=route.split('/')[1]
  if (id==='new') return <Editor/>
  if (id) return <OpenPlan id={id}/>
  return <Directory/>
}

function Directory() {
  const {data,feedback}=useRecords<Summary[]>('dispatcher/plans')
  const [filter,set]=useState('')
  return <>
    <div className="bar"><h2>Планування</h2><button onClick={()=>location.hash='plans/new'}>Новий план</button></div>
    <label>Дата доставки<input type="date" value={filter} onChange={e=>set(e.target.value)}/></label>
    {filter && <button className="sub" onClick={()=>set('')}>Усі дати</button>}
    {feedback}
    {data?.filter(p=>!filter||p.date===filter).map(p=><article key={p.id}>
      <div><strong>План № {p.id} · {fmt(p.date)}</strong> · {p.depot}
        <div>Замовлень {p.totalOrders} · Автомобілів {p.totalVehicles}</div>
        <small>{p.creator} · {labels[p.status]}</small>
      </div><a href={'#plans/'+p.id}>Відкрити план</a>
    </article>)}
    {data && !data.some(p=>!filter||p.date===filter) && <p>Планів ще немає.</p>}
  </>
}

function OpenPlan({id}:{id:string}) {
  const {data,feedback}=useRecords<Details>('dispatcher/plans/'+id)
  useEffect(()=>{
    if (!data?.job || data.job.finished) return
    const timer=window.setInterval(async()=>{
      const next=await request('dispatcher/plans/'+id)
      if(next.job?.finished) location.reload()
    },1000)
    return ()=>clearInterval(timer)
  },[data,id])
  if (data?.calculation) return <>
    <Itineraries depotId={data.plan.depotId} initial={data.calculation} id={data.plan.id} version={data.plan.version} date={data.plan.date}/>
    {data.snapshot && <Snapshot json={data.snapshot}/>}
  </>
  return data?<Editor initial={data}/>:<>{feedback||<p>Завантаження…</p>}<a href="#plans">Усі плани</a></>
}

function Editor({initial}:{initial?:Details}) {
  const p=initial?.plan
  const [date,setDate]=useState(p?.date||today())
  const [base,setBase]=useState(p?.depotId||0)
  const [orders,select]=useState(initial?.orders||[])
  const [pairs,assign]=useState(initial?.pairs||[])
  const [version,update]=useState(p?.version||0)
  const [key]=useState(()=>crypto.randomUUID())
  const [resources,load]=useState<Resources>()
  const [query,search]=useState('')
  const [busy,wait]=useState(false)
  const [error,fail]=useState('')
  const [saved,notify]=useState(false)
  useEffect(()=>{
    let active=true
    if (date) request('dispatcher/resources?date='+date).then((r:Resources)=>{
      if (active) {
        load(r)
        setBase(b=>b||r.depots.find(d=>d.active)?.id||0)
      }
    }).catch(e=>{if(active) fail(e.message)})
    return ()=>{active=false}
  },[date])
  const depot=resources?.depots.find(d=>d.id===base)
  const available=resources?.orders.filter(o=>o.status==='Unassigned')||[]
  const shown=available.filter(o=>[o.id,o.name,o.phone,o.address].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const selected=available.filter(o=>orders.includes(o.id))
  const cars=resources?.vehicles.filter(v=>v.depotId===base)||[]
  const drivers=resources?.drivers||[]
  const validCars=cars.filter(v=>v.status==='Active' && pairs.some(pair=>pair.vehicleId===v.id &&
    drivers.some(d=>d.id===pair.driverId&&!d.reason)))
  const kg=selected.reduce((s,o)=>s+o.weight,0)
  const volume=selected.reduce((s,o)=>s+o.volume,0)
  const capacity=validCars.reduce((s,v)=>s+v.payload,0)
  const space=validCars.reduce((s,v)=>s+v.volume,0)
  const stale=resources && (selected.length!==orders.length||validCars.length!==pairs.length)
  const all=shown.length>0 && shown.every(o=>orders.includes(o.id))
  const [dirty,mark]=useState(false)
  const [running,launch]=useState(false)
  const pending=running || !!(initial?.job && !initial.job.finished)
  function change() {fail('');notify(false);mark(true)}
  async function calculate(){
    launch(true);fail('')
    try {
      await request('dispatcher/plans/'+p!.id+'/calculate',{version})
      location.reload()
    } catch(e) {fail((e as Error).message);launch(false)}
  }
  async function save(){
    wait(true);change()
    try {
      const result=await request('dispatcher/plans',{id:p?.id||0,version,key,date,depotId:base,orders,pairs})
      if (!p) location.hash='plans/'+result.id
      else {update(version+1);notify(true);mark(false)}
    } catch(e) {fail((e as Error).message)}
    finally {wait(false)}
  }
  return <>
    <div className="bar"><h2>{p?'План № '+p.id:'Новий план'}</h2><a href="#plans">Усі плани</a></div>
    {p && <p>Чернетка · {p.creator} · {new Date(p.createdAt).toLocaleString('uk-UA',{timeZone:'Europe/Kyiv'})}</p>}
    {initial?.snapshot && <Snapshot json={initial.snapshot}/>}
    <fieldset disabled={busy||pending} onChange={e=>{if (!(e.target instanceof HTMLInputElement && e.target.type==='search'))change()}}>
      <div className="coords">
        <label>Дата доставки<input type="date" required value={date} onChange={e=>{
          setDate(e.target.value);load(undefined);select([]);assign([]);search('')
        }}/></label>
        <label>Початкове депо<select value={base} onChange={e=>{setBase(+e.target.value);assign([])}}>
          <option value={0} disabled>Оберіть депо</option>
          {resources?.depots.map(d=><option key={d.id} value={d.id} disabled={!d.active}>{d.name} · {d.active?d.hours:'Неактивне'}</option>)}
        </select></label>
      </div>
      {resources && <>
        {stale && <div className="problem">Деякі замовлення або пари стали недоступними.
          <button className="sub" onClick={()=>{select(selected.map(o=>o.id));assign(pairs.filter(pair=>validCars.some(v=>v.id===pair.vehicleId)));change()}}>Вилучити недоступні</button></div>}
        <div className="bar"><h3>Замовлення · {selected.length} із {available.length}</h3>
          <input aria-label="Пошук замовлень" type="search" value={query} onChange={e=>search(e.target.value)} placeholder="Номер, ім’я, адреса"/></div>
        {!shown.length ? <small>Немає нерозподілених замовлень за цими умовами.</small> :
          <div className="grid-scroll"><table className="loads">
            <thead><tr><th><input type="checkbox" aria-label="Вибрати всі видимі" checked={all}
              onChange={()=>select(all?orders.filter(id=>!shown.some(o=>o.id===id)):[...new Set([...orders,...shown.map(o=>o.id)])])}/></th>
              <th>Одержувач і адреса</th><th>Час доставки</th><th>Маса, кг</th><th>Об’єм, м³</th></tr></thead>
            <tbody>{shown.map(o=><tr key={o.id}>
              <td><input id={'order-'+o.id} type="checkbox" checked={orders.includes(o.id)}
                onChange={e=>select(e.target.checked?[...orders,o.id]:orders.filter(i=>i!==o.id))}/></td>
              <td><label htmlFor={'order-'+o.id}>№ {o.id} · {o.name}</label><br/><small>{o.address}</small></td>
              <td>{o.start.slice(0,5)}–{o.end.slice(0,5)}<br/><small>{o.minutes} хв</small></td>
              <td>{amount(o.weight)}</td><td>{amount(o.volume)}</td>
            </tr>)}</tbody>
          </table></div>}
        <h3>Автомобілі та водії</h3>
        {!depot?.active && <div className="problem">Виберіть активне депо.</div>}
        {!cars.length && <small>В обраному депо немає автомобілів.</small>}
        {!drivers.some(d=>!d.reason) && <div className="problem">На цю дату немає доступних водіїв. Перевірте графік змін.</div>}
        {cars.map(v=><div className="coords pairing" key={v.id}>
          <div><strong>{v.plate}</strong> · {v.make} {v.model}<br/><small>{amount(v.payload)} кг · {amount(v.volume)} м³</small></div>
          {v.status!=='Active'?<small>{v.status==='InRepair'?'У ремонті':'Списаний'}</small>:
            <select aria-label={'Водій для '+v.plate} disabled={!depot?.active} value={pairs.find(pair=>pair.vehicleId===v.id)?.driverId||0}
              onChange={e=>{
                const rest=pairs.filter(pair=>pair.vehicleId!==v.id)
                const id=+e.target.value
                assign(id?[...rest,{vehicleId:v.id,driverId:id}]:rest)
              }}>
              <option value="0">Без водія</option>
              {drivers.map(d=>{
                const reason=d.reason||(pairs.some(pair=>pair.vehicleId!==v.id&&pair.driverId===d.id)?'Вже вибрано':null)
                return <option key={d.id} disabled={!!reason} value={d.id}>{d.name} · {reason||d.hours}</option>
              })}
            </select>}
        </div>)}
        <div className="capacity">
          <div>Замовлень {selected.length} · Пар {validCars.length}</div>
          <div>Маса {amount(kg)} / {amount(capacity)} кг · Об’єм {amount(volume)} / {amount(space)} м³</div>
          {!!validCars.length && (kg>capacity+1e-9||volume>space+1e-9) &&
            <p className="problem">Вантаж перевищує місткість. Можна зберегти чернетку або додати автомобіль з водієм.</p>}
        </div>
        <button disabled={!depot?.active||!selected.length||!validCars.length||!!stale} onClick={save}>Зберегти чернетку</button>
      </>}
    </fieldset>
    {p && <div className="bar">
      <button disabled={busy||pending||dirty||!resources||!!stale||!depot?.active} onClick={calculate}>Розрахувати рейси</button>
      {dirty && <small>Спочатку збережіть зміни плану.</small>}
      {pending && <p role="status">Отримуємо матрицю та перевіряємо доступність пар…</p>}
      {!pending && !error && initial?.job?.error && <p role="alert">{initial.job.error}</p>}
    </div>}
    {saved && <p role="status">Чернетку оновлено.</p>}
    {error && <p role="alert">{error}</p>}
  </>
}
