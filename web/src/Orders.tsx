import { useState } from 'react'
import { request } from './api'
import { Address } from './Address'
import { fields, useRecords } from './Office'

export const today = () => new Date().toLocaleDateString('sv-SE',{timeZone:'Europe/Kyiv'})
export const amount = (n:number) => n.toLocaleString('uk-UA',{maximumFractionDigits:6})
export type Order = {id:number,version:number,date:string,name:string,phone:string,address:string,
  weight:number,volume:number,start:string,end:string,minutes:number,latitude:number,longitude:number,status:string}
const labels = {name:'Одержувач',phone:'Телефон',address:'Адреса',weight:'Маса, кг',volume:'Об’єм, м³',
  start:'Початок',end:'Кінець',minutes:'Обслуговування, хв'}
const columns=Object.keys(labels) as (keyof typeof labels)[]
type Input = Record<keyof typeof labels,string> & {latitude?:number,longitude?:number}
type Line = {number:number,data:Input,error?:string,id?:number,existing?:boolean}
type Table = {operation:string,headers:string[],mapping:number[],rows:string[][],key:string}
const status:Record<string,string>={Unassigned:'Без маршруту',NeedsGeocoding:'Уточнити адресу',Assigned:'У маршруті',
  InProgress:'У дорозі',Delivered:'Доставлено',Failed:'Не доставлено',Cancelled:'Скасовано'}

function OrderForm({value,date,fixed,busy,save,cancel}:{
  value?:Input|Order,date:string,fixed:boolean,busy:boolean,save:(row:Input,date:string)=>void,cancel:()=>void
}) {
  const point=value && value.latitude!=null && value.longitude!=null ?
    {latitude:value.latitude,longitude:value.longitude,address:value.address}:undefined
  return <form className="sheet" onSubmit={e=>{
    const f=fields(e)
    save({...f,latitude:+f.latitude,longitude:+f.longitude} as Input,f.date)
  }}><fieldset disabled={busy}>
    <label>Дата доставки<input type="date" required name="date" readOnly={fixed} defaultValue={date}/></label>
    <label>Одержувач<input name="name" required maxLength={120} defaultValue={value?.name}/></label>
    <label>Телефон<input name="phone" type="tel" required maxLength={32} defaultValue={value?.phone}/></label>
    <Address title="Адреса доставки" initial={point} text={value?.address}/>
    <div className="coords">{(['weight','volume'] as const).map(k=>
      <label key={k}>{labels[k]}<input inputMode="decimal" required name={k} defaultValue={value?.[k]} placeholder="0,00"/></label>)}
      <label>Початок<input type="time" required name="start" defaultValue={value?.start?.slice(0,5)??'09:00'}/></label>
      <label>Кінець<input type="time" required name="end" defaultValue={value?.end?.slice(0,5)??'18:00'}/></label>
    </div>
    <label>Обслуговування, хв<input type="number" required min="0" name="minutes" defaultValue={value?.minutes??10}/></label>
    <div className="actions"><button>{fixed?'Зберегти рядок':'Зберегти замовлення'}</button>
      <button type="button" className="sub" onClick={cancel}>Скасувати</button></div>
  </fieldset></form>
}

export function Orders() {
  const {data,feedback,busy,run,clear}=useRecords<Order[]>('dispatcher/orders')
  const [day,setDay]=useState('')
  const [query,search]=useState('')
  const [mode,show]=useState<'list'|'edit'|'import'>('list')
  const [current,edit]=useState<Order>()
  const [key,setKey]=useState('')
  const [table,load]=useState<Table>()
  const [lines,report]=useState<Line[]>()
  const [correction,fix]=useState<Line>()
  const [confirmed,confirmImport]=useState(false)
  const [loading,wait]=useState(false)
  const [error,fail]=useState('')
  const list=data?.filter(o=>(!day||o.date===day)&&[o.id,o.name,o.address,o.phone].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  const rejected=lines?.filter(l=>l.error).length||0
  const ready=lines?.filter(l=>!l.error&&!l.id).length||0
  const back=()=>{show('list');fix(undefined);load(undefined);report(undefined);confirmImport(false);fail('');clear()}
  function manual(o?:Order) {
    clear();edit(o);setKey(crypto.randomUUID().replaceAll('-',''));show('edit')
  }
  function save(row:Input,date:string) {
    const number=correction?.number??1
    run(async()=>{
      const [line]:Line[]=await request('dispatcher/orders',{operation:correction?table?.operation:undefined,key:correction?table!.key:key,date,
        rows:[{number,data:row}],id:correction?0:current?.id||0,version:current?.version||0})
      if (line.error) throw new Error(line.error)
      if (correction) {report(lines!.map(l=>l.number===number?line:l));fix(undefined)}
      else {show('list');setDay(date);search('')}
    },'Замовлення збережено.')
  }
  async function upload(file?:File) {
    load(undefined);fail('');report(undefined);confirmImport(false)
    if (!file) return
    const format=file.name.split('.').pop()?.toLowerCase()
    if (!['csv','xlsx'].includes(format||'') || !file.size || file.size>5242880) return fail('Виберіть CSV або XLSX до 5 МБ.')
    wait(true)
    try {
      const res=await fetch('/api/dispatcher/orders/file?format='+format,{method:'POST',body:file})
      const parsed=await res.json()
      if (!res.ok) throw new Error(typeof parsed==='string'?parsed:'Не вдалося прочитати файл.')
      load(parsed)
    } catch(e) {fail((e as Error).message)}
    finally {wait(false)}
  }
  function process(preview:boolean) {
    if (!table) return
    const rows=preview?table.rows.map((r,i)=>({number:i+2,data:Object.fromEntries(columns.map((k,j)=>[k,r[table.mapping[j]]||'']))})):lines
    run(async()=>{
      report(await request('dispatcher/orders',{date:day,key:table.key,operation:table.operation,rows,preview}))
      confirmImport(!preview)
    },preview?'Перевірку завершено.':'Імпорт завершено.')
  }
  if (mode==='edit'||correction) return <>
    <h2>{correction?'Виправлення рядка '+correction.number:current?'Замовлення № '+current.id:'Нове замовлення'}</h2>
    <OrderForm value={correction?.data??current} date={correction?day:current?.date||day||today()} fixed={!!correction}
      busy={busy} save={save} cancel={()=>{clear();if(correction)fix(undefined);else back()}}/>
    {feedback}</>
  if (mode==='import') return <>
    <div className="bar"><h2>Імпорт замовлень</h2><button className="sub" disabled={busy||loading} onClick={back}>До замовлень</button></div>
    <p>Приклади імпорту <a href="/orders.csv" download>CSV з готовими адресами</a> · <a href="/orders-mixed.csv" download>CSV з адресою для уточнення</a> · <a href="/orders.xlsx" download>Шаблон XLSX</a></p>
    <fieldset disabled={busy||loading||confirmed}>
      <div className="coords">
        <label>Дата доставки<input type="date" value={day} onChange={e=>{setDay(e.target.value);report(undefined)}}/></label>
        <label>Файл замовлень<input type="file" accept=".csv,.xlsx" onChange={e=>upload(e.target.files?.[0])}/></label>
      </div>
      {table && !lines && <>
        <h3>Відповідність стовпців</h3>
        <div className="coords">{columns.map((k,i)=><label key={k}>{labels[k]}
          <select value={table.mapping[i]} onChange={e=>load({...table,mapping:table.mapping.map((v,j)=>i===j?+e.target.value:v)})}>
            <option value="-1">Виберіть стовпець</option>
            {table.headers.map((h,j)=><option key={j} value={j}>{j+1}. {h} · {table.rows[0][j]}</option>)}
          </select></label>)}</div>
        <button disabled={!day||table.mapping.includes(-1)||new Set(table.mapping).size!==columns.length} onClick={()=>process(true)}>Перевірити рядки</button>
      </>}
    </fieldset>
    {loading && <p>Читаємо файл…</p>}{error && <p role="alert">{error}</p>}{feedback}
    {lines && <>
      <h3>{confirmed?'Результат імпорту':'Попередній перегляд'}</h3>
      <p>Усього {lines.length} · {confirmed?'Створено '+lines.filter(l=>l.id&&!l.existing).length:'Готові '+ready} · Уже в базі {lines.filter(l=>l.existing).length} · Помилки імпорту {rejected}</p>
      {!confirmed && <div className="actions">
        <button disabled={busy} onClick={()=>process(false)}>Підтвердити імпорт</button>
        <button disabled={busy} className="sub" onClick={()=>{report(undefined);clear()}}>Змінити відповідність</button>
      </div>}
      {lines.map(({data:r,...l})=><article key={l.number}>
        <div><strong>Рядок {l.number} · {r.name}</strong> · {r.phone}
          <div>{r.address}</div><small>{r.weight} кг · {r.volume} м³ · {r.start}–{r.end} · {r.minutes} хв</small>
          {l.error && <div className="problem">{l.error}</div>}
        </div>
        {l.id ? <span>{l.existing?'Уже в базі':'Створено'} № {l.id}</span> : l.error ?
          confirmed && <button disabled={busy} onClick={()=>{clear();fix({...l,data:r})}}>Виправити</button> : 'Готово'}
      </article>)}
    </>}
  </>
  return <>
    <div className="bar"><h2>Замовлення</h2><div className="actions">
      <button className="sub" onClick={()=>{clear();setDay(day||today());show('import')}}>Імпорт із файлу</button>
      <button onClick={()=>manual()}>Нове замовлення</button></div></div>
    <div className="coords">
      <label>Пошук<input type="search" placeholder="Номер, ім’я, адреса або телефон" value={query} onChange={e=>search(e.target.value)}/></label>
      <label>Дата доставки<input type="date" value={day} onChange={e=>setDay(e.target.value)}/></label>
    </div>
    <div className="bar"><small>Знайдено {list?.length??0}</small>{(query||day)&&<button className="sub" onClick={()=>{search('');setDay('')}}>Очистити фільтри</button>}</div>
    {feedback}
    {list?.map(o=><article key={o.id}>
      <div><strong>№ {o.id} · {o.name}</strong> · {o.phone}
        <div>{o.address}</div><div>{o.date} · {o.start.slice(0,5)}–{o.end.slice(0,5)} · {o.minutes} хв</div>
        <small>{amount(o.weight)} кг · {amount(o.volume)} м³ · {status[o.status]}</small></div>
      {['Unassigned','NeedsGeocoding'].includes(o.status)&&<div className="actions">
        <button className="sub" disabled={busy} onClick={()=>manual(o)}>Редагувати</button>
        <button className="danger" disabled={busy} onClick={()=>{
          if(confirm('Видалити замовлення № '+o.id+'?'))run(()=>request('dispatcher/orders/'+o.id+'?version='+o.version,undefined,'DELETE'),'Замовлення видалено.')
        }}>Видалити</button></div>}
    </article>)}
  </>
}
