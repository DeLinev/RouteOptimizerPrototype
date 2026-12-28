import { useState } from 'react'
import { Address } from './Address'
import { request } from './api'
import { fields, Hours, useRecords } from './Office'

type Row = {id:number, version:number}
type Depot = Row & {name:string, hours:string, contact:string, address:string, latitude:number, longitude:number, active:boolean}
type Vehicle = Row & {plate:string, make:string, model:string, category:string, depotId:number,
  payload:number, volume:number, status:keyof typeof statuses}
const statuses = {Active:'Активний',InRepair:'У ремонті',Decommissioned:'Списаний'}

export function Fleet({ depot }: { depot:boolean }) {
  const { data, run, feedback, busy, clear } = useRecords<{depots:Depot[],vehicles:Vehicle[],hours:string}>('admin/fleet')
  const [id, edit] = useState<number>()
  const [query, search] = useState(()=>location.hash.split('/')[1]?'№'+location.hash.split('/')[1]:'')
  const [status, filter] = useState('')
  const [base, choose] = useState('')
  if (!data) return feedback || <p>Завантаження…</p>
  const {depots,vehicles,hours}=data
  const d=depots.find(d=>d.id===id)
  const v=vehicles.find(v=>v.id===id)
  const current=depot?d:v
  const label=depot?'Депо':'Автопарк'
  const match=(s:string)=>s.toLowerCase().includes(query.trim().toLowerCase())
  const bases=depots.filter(d=>query.startsWith('№')?query==='№'+d.id:match(d.name+' '+d.address))
  const cars=vehicles.filter(v=>(!status || v.status===status) && (!base || +base===v.depotId)
    && (query.startsWith('№')?query==='№'+v.id:match([v.plate,v.make,v.model,v.category].join(' '))))
  function open(id?:number) { clear(); edit(id) }
  return <>
    <div className="bar"><h2>{label}</h2>{id===undefined &&
      <button onClick={()=>open(0)}>{depot?'Додати депо':'Додати автомобіль'}</button>}</div>
    {id!==undefined ? <form className="sheet" onSubmit={e=>{
      const f=fields(e)
      const body=depot ? {...f, active:f.active==='true',hours:f.start+'–'+f.end,latitude:+f.latitude,longitude:+f.longitude}
        : {...f,depotId:+f.depotId,payload:+f.payload,volume:+f.volume}
      run(()=>request(depot?'admin/depots':'admin/vehicles',{...body,id,version:current?.version||0}),
        'Зміни збережено.',()=>{edit(undefined);search('');filter('');choose('')})
    }}>
      <fieldset disabled={busy}>
        {depot ? <>
          <label>Назва депо<input name="name" defaultValue={d?.name} required maxLength={120}/></label>
          <label>Контакти<input name="contact" defaultValue={d?.contact} maxLength={120}/></label>
          <Hours hours={d?.hours||hours}/>
          <label>Стан депо<select name="active" defaultValue={String(d?.active??true)}>
            <option value="true">Активне</option><option value="false">Неактивне</option>
          </select></label>
          <Address initial={d}/>
        </> : <>
          <label>Номерний знак<input name="plate" defaultValue={v?.plate} required placeholder="AA 0000 AA"/></label>
          <div className="coords">
            <label>Марка<input name="make" defaultValue={v?.make} required/></label>
            <label>Модель<input name="model" defaultValue={v?.model} required/></label>
            <label>Вантажність, кг<input name="payload" type="number" min="0.001" step="any" defaultValue={v?.payload} required/></label>
            <label>Об’єм, м³<input name="volume" type="number" min="0.001" step="any" defaultValue={v?.volume} required/></label>
          </div>
          <label>Категорія<input name="category" list="categories" defaultValue={v?.category||'B'} required/></label>
          <datalist id="categories">{['B','C1','C','CE'].map(c=><option key={c}>{c}</option>)}</datalist>
          <label>Депо<select name="depotId" defaultValue={v?.depotId||base||depots[0].id}>
            {depots.map(d=><option key={d.id} value={d.id}>{d.name}{!d.active?' (неактивне)':''}</option>)}
          </select></label>
          <label>Стан автомобіля<select name="status" defaultValue={v?.status}>
            {Object.entries(statuses).map(([k,s])=><option key={k} value={k}>{s}</option>)}
          </select></label>
        </>}
        <div className="actions"><button>Зберегти зміни</button>
          <button type="button" className="sub" onClick={()=>open()}>Скасувати</button></div>
      </fieldset>
    </form> : <>
      <input type="search" aria-label="Пошук" placeholder={depot?'Назва або адреса':'Номер, марка, модель або категорія'} value={query} onChange={e=>search(e.target.value)}/>
      {!depot && <div className="coords">
        <select aria-label="Фільтр депо" value={base} onChange={e=>choose(e.target.value)}>
          <option value="">Усі депо</option>{depots.map(d=><option key={d.id} value={d.id}>{d.name}</option>)}
        </select>
        <select aria-label="Фільтр стану" value={status} onChange={e=>filter(e.target.value)}>
          <option value="">Усі стани</option>{Object.entries(statuses).map(([k,s])=><option key={k} value={k}>{s}</option>)}
        </select>
      </div>}
    </>}
    {feedback}
    {id===undefined && (depot?bases:cars).length===0 && <p>Записів немає.</p>}
    {id===undefined && (depot ? bases.map(d=><article key={d.id}>
      <div><strong>{d.name}</strong> · {d.active?'Активне':'Неактивне'}
        <div>{d.address}</div><small>{d.hours} · Активних авто {vehicles.filter(v=>v.depotId===d.id && v.status==='Active').length} {d.contact}</small></div>
      <button className="sub" onClick={()=>open(d.id)}>Редагувати</button>
    </article>) : cars.map(v=><article key={v.id}>
      <div><strong>{v.plate}</strong> · {v.make} {v.model}
        <div>{depots.find(d=>d.id===v.depotId)?.name} · {statuses[v.status]}</div>
        <small>{v.payload} кг · {v.volume} м³ · Категорія {v.category}</small></div>
      <button className="sub" onClick={()=>open(v.id)}>Редагувати</button>
    </article>))}
  </>
}
