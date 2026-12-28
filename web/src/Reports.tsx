import {useEffect,useState} from 'react'
import {request} from './api'
import {today} from './Orders'
import {progress} from './Monitoring'
import type {Trip} from './Itineraries'
import './reports.css'

type Plan={id:number,day:string,depotId:number,depot:string,status:string,routes:Trip[]}
type Item={id:number,label:string}
type Data={plans:Plan[],orders:Item[],cars:Item[],latest?:string}
const zone='Europe/Kyiv'
const empty='Немає даних'
const shift=(s:string,n:number)=>new Date(Date.parse(s)+86400000*n).toISOString().slice(0,10)
const local=(s:string)=>new Date(s).toLocaleString('sv-SE',{timeZone:zone})
const number=(n:number)=>n.toLocaleString('uk-UA',{maximumFractionDigits:2})
const percent=(a:number,b:number)=>b?number(100*a/b)+' %':empty
const ratio=(a:number,b:number)=>b?a+'/'+b+' · '+percent(a,b):empty

function trips(plans:Plan[]){
  return plans.flatMap(p=>p.routes.map(r=>({...r,plan:p.id,day:p.day,depot:p.depot,depotId:p.depotId})))
}
type Row=ReturnType<typeof trips>[number]
function stops(r:Row){
  const receipts=new Map(r.execution?.receipts.map(x=>[x.orderId,x]))
  return r.stops.map(({order:o},i)=>{
    const result=receipts.get(o.id)
    const at=result?.arrival?local(result.arrival):null
    const timely=result?.success&&at?at>=r.day+' '+o.start&&at<=r.day+' '+o.end:null
    return {position:i+1,id:o.id,address:o.address,start:o.start,end:o.end,arrival:at,
      recorded:result?local(result.time):null,success:result?.success??null,reason:result?.reason,timely}
  })
}
function totals(rows:Row[]){
  const points=rows.flatMap(stops)
  const attempts=points.filter(x=>x.success!==null)
  const delivered=attempts.filter(x=>x.success)
  const sum=(fn:(r:Row)=>number)=>rows.reduce((a,r)=>a+fn(r),0)
  const reasons=new Map<string,number>()
  for(const x of attempts)if(!x.success){
    const why=x.reason?.trim()||'Без пояснення'
    reasons.set(why,(reasons.get(why)||0)+1)
  }
  return {routes:rows.length,completed:rows.filter(r=>r.status==='Completed').length,stops:points.length,
    attempts:attempts.length,delivered:delivered.length,known:delivered.filter(x=>x.timely!==null).length,
    timely:delivered.filter(x=>x.timely).length,km:sum(r=>r.distance),kg:sum(r=>r.weight),volume:sum(r=>r.volume),
    payload:sum(r=>(r.assignedCar||r.car).payload),capacity:sum(r=>(r.assignedCar||r.car).volume),
    reasons:Object.fromEntries(reasons)}
}
function metrics(t:ReturnType<typeof totals>){
  return [
    ['Опрацьовано зупинок',ratio(t.attempts,t.stops)],['Успішні доставки',ratio(t.delivered,t.attempts)],
    ['Завершено рейсів',ratio(t.completed,t.routes)],['Вчасно',ratio(t.timely,t.known)],
    ['Плановий пробіг',t.routes?number(t.km)+' км':empty],
    ['Маса',t.routes?number(t.kg)+' / '+number(t.payload)+' кг · '+percent(t.kg,t.payload):empty],
    ['Об’єм',t.routes?number(t.volume)+' / '+number(t.capacity)+' м³ · '+percent(t.volume,t.capacity):empty]]
}

function Daily({data}:{data:Data}){
  const [selected,set]=useState(0)
  const rows=trips(data.plans)
  const ids=new Map(rows.flatMap(r=>r.stops.map(s=>[s.order.id,r.plan] as const)))
  const points=rows.flatMap(r=>{
    const {forecast}=progress(r,Date.now())
    return stops(r).map((s,i)=>({...s,plan:r.plan,risk:forecast[i]?.risk,eta:forecast[i]?.time}))
  })
  type Entry={label:string,plan?:number}
  const orders=(assigned:boolean)=>data.orders.filter(o=>ids.has(o.id)===assigned)
    .map(o=>({label:'#'+o.id+' · '+o.label,plan:ids.get(o.id)}))
  const visits=(list:typeof points)=>list.map(s=>({label:'#'+s.id+' · '+s.address+' · '+
    (s.recorded?(s.success?'Доставлено':s.reason)+' · '+s.recorded:'Прогноз '+s.eta+' · до '+s.end.slice(0,5)),plan:s.plan}))
  const groups:[string,Entry[]][]=[
    ['Плани в роботі',data.plans.filter(p=>p.status==='InProgress').map(p=>({plan:p.id,label:p.depot}))],
    ['Розподілені замовлення',orders(true)],['Без рейсу',orders(false)],['Доступні авто',data.cars],
    ['Завершені рейси',rows.filter(r=>r.status==='Completed').map(r=>({plan:r.plan,label:r.depot+' · '+(r.assignedCar||r.car).plate}))],
    ['Опрацьовані зупинки',visits(points.filter(s=>s.recorded))],['Невдалі спроби',visits(points.filter(s=>s.success===false))],
    ['Ризик запізнення',visits(points.filter(s=>s.risk))]]
  const [title,list]=groups[selected]
  return <>
    <div className="kpis">{groups.map(([name,items],i)=><button key={name} aria-pressed={selected===i} onClick={()=>set(i)}>
      <span>{items.length}</span>{name}</button>)}</div>
    <p>Вільними вважаємо активні авто без призначення на цей день. Ризик виникає, якщо прогноз прибуття пізніший за кінець вікна.</p>
    <h3>{title}</h3>
    {!list.length&&empty}
    {list.map(({label,plan},i)=><p className="lineItem" key={i}>{label} {plan&&<a href={'#plans/'+plan}>План № {plan}</a>}</p>)}
  </>
}

function Analytics({data,from,to,admin}:{data:Data,from:string,to:string,admin:boolean}){
  const rows=trips(data.plans)
  const [filters,set]=useState(['','',''])
  const controls:[string,(r:Row)=>[number,string]|undefined][]=[
    ['Депо',r=>[r.depotId,r.depot]],['Водій',r=>r.assignedDriver&&[r.assignedDriver.id,r.assignedDriver.name]],
    ['Автомобіль',r=>[(r.assignedCar||r.car).id,(r.assignedCar||r.car).plate]]]
  const filtered=rows.filter(r=>controls.every(([,fn],i)=>!filters[i]||String(fn(r)?.[0])===filters[i]))
  const current=filtered.filter(r=>r.day>=from),previous=filtered.filter(r=>r.day<from)
  const days=1+(Date.parse(to)-Date.parse(from))/86400000
  const before=shift(from,-days),until=shift(from,-1)
  const summary=totals(current),past=totals(previous),comparison=metrics(past)
  const groups=new Map<string,Row[]>()
  for(const r of current)groups.set(r.day,[...(groups.get(r.day)||[]),r])
  const series=[...groups].reverse().map(([day,list])=>({day,...totals(list)}))
  const peak=Math.max(1,...series.map(d=>d.stops))
  function download(){
    const detail=current.map(r=>({day:r.day,plan:r.plan,depot:r.depot,id:r.id,status:r.status,
      driver:r.assignedDriver,car:r.assignedCar||r.car,kg:r.weight,m3:r.volume,km:r.distance,stops:stops(r)}))
    const report={from,to,zone,filters,summary,previous:{from:before,to:until,summary:past},series,detail}
    const a=document.createElement('a')
    a.href=URL.createObjectURL(new Blob([JSON.stringify(report,null,2)],{type:'application/json'}))
    a.download='routes-'+from+'-'+to+'.json'
    a.click()
    setTimeout(()=>URL.revokeObjectURL(a.href),10000)
  }
  return <>
    <div className="kpis">{controls.map(([name,fn],i)=><label key={name}>{name}
      <select value={filters[i]} onChange={e=>set(filters.map((x,j)=>i===j?e.target.value:x))}>
        <option value="">Усі</option>
        {[...new Map(rows.flatMap(r=>{const x=fn(r);return x?[x]:[]}))].map(([id,label])=>
          <option key={id} value={id}>{label}</option>)}
      </select></label>)}</div>
    <div className="bar"><h3>Виконання планів</h3><button disabled={!current.length} onClick={download}>Завантажити JSON</button></div>
    <div className="kpis">{metrics(summary).map(([key,value],i)=><div key={key}>{key}<span>{value}</span>
      <small>Раніше · {comparison[i][1]}</small></div>)}</div>
    <p>Попередній період · {before} – {until}. Порівнюємо рейси за датою плану. Для чернеток враховано запропоноване авто. Фільтр водія охоплює лише призначені рейси.</p>
    <p>Успіх рахуємо серед зафіксованих спроб, своєчасність – за прибуттям у вікно серед успішних доставок із відомим часом прибуття. Планове завантаження порівнюємо із сумарною місткістю авто за всі рейси.</p>
    <h3>Зупинки за днями</h3>
    <p>Доставлено / опрацьовано / заплановано · дні з рейсами. Зеленим показано успішні спроби, помаранчевим – невдалі, сірим – решту зупинок.</p>
    {!series.length&&empty}
    {series.map(d=><div key={d.day} className="dayRow">{d.day} · {d.delivered} / {d.attempts} / {d.stops}
      <div style={{width:100*d.stops/peak+'%'}}><b style={{width:100*d.delivered/d.stops+'%'}}/>
        <em style={{width:100*(d.attempts-d.delivered)/d.stops+'%'}}/></div></div>)}
    <h3>Причини невдалих спроб</h3>
    {Object.entries(summary.reasons).map(([reason,n])=><p key={reason}>{reason} · {n}</p>)}
    {!Object.keys(summary.reasons).length&&empty}
    <h3>Рейси та зупинки</h3>
    {current.map(r=><details key={r.id}><summary>{r.day} · № {r.plan} · {r.depot} · {(r.assignedCar||r.car).plate} · {r.assignedDriver?.name||'Без призначення'}</summary>
      {!admin&&<a href={'#plans/'+r.plan}>Відкрити план</a>}
      {stops(r).map(s=><p className="lineItem" key={s.id}>{s.position}. #{s.id} · {s.address} · {s.start.slice(0,5)}–{s.end.slice(0,5)}<br/>
        {s.recorded?<>{s.success?'Доставлено':s.reason} · Прибуття {s.arrival||empty} · Запис {s.recorded}
        {s.timely!==null&&(s.timely?' · Вчасно':' · Поза вікном')}</>:'Очікує результату'}</p>)}
    </details>)}
  </>
}

export function Reports({daily,admin}:{daily:boolean,admin:boolean}){
  const [to,end]=useState(today),[from,start]=useState(()=>daily?today():shift(today(),-6))
  const [snapshot,show]=useState<Data & {path:string}>(),[error,warn]=useState('')
  const path=(admin?'admin':'dispatcher')+'/reports?from='+from+'&to='+to+'&daily='+daily
  const data=snapshot?.path===path?snapshot:undefined
  useEffect(()=>{
    let active=true,timer:number
    show(undefined)
    async function reload(){
      try{
        if(!from||!to||from>to)throw Error('Перевірте дати.')
        const result=await request(path)
        if(active){show({...result,path});warn('')}
      }catch(e){if(active)warn((e as Error).message)}
      if(active)timer=window.setTimeout(reload,5000)
    }
    reload()
    return ()=>{active=false;clearTimeout(timer)}
  },[path])
  function day(s:string){start(s);end(s)}
  return <div className="reports">
    <h2>{daily?'Огляд дня':'Аналітика'}</h2>
    <div className="coords">
      <label>{daily?'Дата плану':'Від'}<input type="date" value={from} onChange={e=>daily?day(e.target.value):start(e.target.value)}/></label>
      {!daily&&<label>До<input type="date" value={to} onChange={e=>end(e.target.value)}/></label>}
    </div>
    <div className="bar"><small>Київ · оновлення кожні 5 с</small>
      {data?.latest&&<button className="sub" onClick={()=>day(data.latest!)}>Останній план із розрахунком або чернетка · {data.latest}</button>}</div>
    {error&&<p role="alert">{error}</p>}
    {!error&&(data?daily?<Daily data={data}/>:<Analytics key={path} data={data} from={from} to={to} admin={admin}/>:'Завантаження…')}
  </div>
}
