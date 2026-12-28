import {stamp,type Period} from './DriverDay'
import { useState } from 'react'
import { request } from './api'
import { useRecords } from './Office'

type Shift = {id:number, driverId:number, date:string, start:string, end:string, work:boolean, pause:number, version:number}
type Driver = {id:number,name:string,email:string}
function add(date:string,i:number) {
  const d=new Date(date+'T00:00:00Z')
  d.setUTCDate(d.getUTCDate()+i)
  return d.toISOString().slice(0,10)
}
const today = () => new Date().toLocaleDateString('sv-SE',{timeZone:'Europe/Kyiv'})
const time = (s:string)=>s.slice(0,5)
const dateLabel = (date:string)=>new Date(date+'T12:00:00').toLocaleDateString('uk-UA',{weekday:'short',day:'numeric',month:'long'})

export function Calendar() {
  const {data, run, busy, feedback, clear} = useRecords<{drivers:Driver[], shifts:Shift[],actual:Period[],hours:string}>('dispatcher/calendar')
  const [driver,setDriver] = useState(0)
  const [first,week] = useState(today)
  const [draft,edit] = useState<Shift>()
  const [days,count] = useState(1)
  if (!data) return feedback || <p>Завантаження…</p>
  if (!data.drivers.length) return <><h2>Графік змін</h2><p>У компанії ще немає водіїв з активним обліковим записом.</p></>
  const driverId=driver||data.drivers[0].id
  const list=data.shifts.filter(s=>s.driverId===driverId)
  function open(date:string, existing?:Shift) {
    clear()
    count(1)
    const [start,end]=data!.hours.split('–')
    edit(existing ? {...existing,date,start:existing.work?time(existing.start):start,end:existing.work?time(existing.end):end}
      : {id:0,driverId,date,start,end,work:true,pause:0,version:0})
  }
  const conflict=draft && draft.date && list.find(s=>s.id!==draft.id && s.date>=draft.date &&
    s.date<add(draft.date,Math.min(366,days||1)) &&
    (!s.work || !draft.work || (time(s.start)<draft.end && draft.start<time(s.end))))
  const minutes=(s:string)=>+s.slice(0,2)*60 + +s.slice(3,5)
  const invalid=draft?.work && (draft.end<=draft.start || minutes(draft.end)-minutes(draft.start)<draft.pause)
  return <>
    <div className="bar"><h2>Графік змін</h2>{!draft && <button onClick={()=>open(first)}>Додати зміну</button>}</div>
    <label>Водій<select disabled={!!draft} value={driverId} onChange={e=>{setDriver(+e.target.value);clear()}}>
      {data.drivers.map(d=><option key={d.id} value={d.id}>{d.name} · {d.email}</option>)}
    </select></label>
    {draft ? <form className="sheet" onSubmit={e=>{
      e.preventDefault()
      if (conflict || invalid) return
      run(()=>request('dispatcher/shifts',{shift:{...draft,start:draft.start+':00',end:draft.end+':00'},days}),
        'Графік збережено.',()=>{week(draft.date);edit(undefined)})
    }}>
      <fieldset disabled={busy}>
        <label>Дата<input type="date" value={draft.date} required onChange={e=>edit({...draft,date:e.target.value})}/></label>
        <label>Тип дня<select value={String(draft.work)} onChange={e=>edit({...draft,work:e.target.value==='true'})}>
          <option value="true">Робочий день</option><option value="false">Вихідний</option>
        </select></label>
        {draft.work && <>
          <div className="coords">
            <label>Початок<input type="time" value={draft.start} required onChange={e=>edit({...draft,start:e.target.value})}/></label>
            <label>Кінець<input type="time" value={draft.end} required onChange={e=>edit({...draft,end:e.target.value})}/></label>
          </div>
          <label>Перерва, хв<input type="number" min="0" required value={draft.pause} onChange={e=>edit({...draft,pause:+e.target.value})}/></label>
        </>}
        {draft.id===0 && <label>Кількість днів поспіль<input required type="number" min="1" max="366" value={days||''} onChange={e=>count(+e.target.value)}/></label>}
        {invalid ? <p role="alert">Кінець зміни має бути пізніше початку з урахуванням перерви.</p> :
          conflict && <p role="alert">Накладання на {dateLabel(conflict.date)} · {conflict.work?time(conflict.start)+'–'+time(conflict.end):'Вихідний'}</p>}
        <div className="actions">
          <button disabled={!!conflict || invalid}>Зберегти графік</button>
          <button type="button" className="sub" onClick={()=>{clear();edit(undefined)}}>Скасувати</button>
        </div>
      </fieldset>
    </form> : <div className="bar">
      <button className="sub" onClick={()=>week(add(first,-7))}>← 7 днів</button>
      <input aria-label="Початок тижня" type="date" value={first} onChange={e=>week(e.target.value||today())}/>
      <button className="sub" onClick={()=>week(today())}>Сьогодні</button>
      <button className="sub" onClick={()=>week(add(first,7))}>7 днів →</button>
    </div>}
    {feedback}
    {!draft && Array.from({length:7},(_,i)=>{
      const date=add(first,i)
      const rows=list.filter(s=>s.date===date)
      return <article key={date} className="day">
        <div className="bar"><strong>{dateLabel(date)}</strong>
          {!rows.some(s=>!s.work) && <button className="sub" onClick={()=>open(date)}>Додати</button>}</div>
        {!rows.length && <small>Без зміни</small>}
        {rows.map(s=>{
          const actual=data.actual.find(x=>x.id===s.id)
          return <div key={s.id} className="bar">
          <span>{s.work?time(s.start)+'–'+time(s.end)+' · Перерва '+s.pause+' хв':'Вихідний'}</span>
          {actual?.actualStart?<span>Фактично · {stamp(actual.actualStart)} – {actual.actualEnd?stamp(actual.actualEnd):'триває'}</span>:<div className="actions">
            <button className="sub" onClick={()=>open(date,s)}>Редагувати</button>
            <button className="sub" onClick={()=>open(add(date,1),{...s,id:0,version:0})}>Копіювати</button>
            <button className="danger" disabled={busy} onClick={()=>{
              if(confirm('Вилучити запис із графіка?')) run(()=>request('dispatcher/shifts/'+s.id+'?version='+s.version,undefined,'DELETE'),'Запис вилучено.')
            }}>Вилучити</button>
          </div>}
        </div>})}
      </article>
    })}
  </>
}
