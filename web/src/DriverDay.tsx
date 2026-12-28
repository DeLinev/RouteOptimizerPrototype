import {enqueue} from './Outbox'
import {useState,useEffect} from 'react'
import {request} from './api'
import {useRecords} from './Office'
import {labels,type Message} from './Assignments'
import {today} from './Orders'

export type Period={id:number,date:string,start:string,end:string,pause:number,actualStart?:string,actualEnd?:string}
type Receipt={orderId:number,arrival:string,time:string,success:boolean,reason?:string,comment?:string,photo:boolean}
export type Execution={index:number,version:number,phase:string,started:string,departed?:string,paused?:string,
  arrival?:string,finished?:string,receipts:Receipt[]}
export const stamp=(s:string)=>new Date(s).toLocaleString('uk-UA',{timeZone:'Europe/Kyiv'})
const phases:Record<string,string>={Loading:'Завантаження',InTransit:'У дорозі',AtStop:'На зупинці',Returning:'Повернення в депо'}
const dateLabel=(s:string)=>s.slice(0,10).split('-').reverse().join('.')
function Navigate({point}:{point:{latitude:number,longitude:number,address:string}}){
  const coords=point.latitude+','+point.longitude
  return <div className="destination">
    <div>{point.address}</div>
    <a target="_blank" rel="noreferrer" href={'https://www.google.com/maps/dir/?api=1&destination='+coords}>Відкрити в навігаторі ↗</a>
    <details><summary>Координати</summary><input aria-label="Координати" readOnly value={coords} onFocus={e=>e.target.select()}/></details>
  </div>
}

async function compress(file:File){
  if(!file.size)return
  const bitmap=await createImageBitmap(file).catch(()=>{throw Error('Не вдалося відкрити зображення. Виберіть інше фото.')})
  const scale=Math.min(1,960/Math.max(bitmap.width,bitmap.height))
  const canvas=document.createElement('canvas')
  canvas.width=Math.max(1,Math.round(bitmap.width*scale))
  canvas.height=Math.max(1,Math.round(bitmap.height*scale))
  canvas.getContext('2d')!.drawImage(bitmap,0,0,canvas.width,canvas.height)
  bitmap.close()
  return canvas.toDataURL('image/jpeg',.76).split(',')[1]
}

function TripCard({item,ready,blocked,busy,send,owner}:{owner:string,item:Message,ready:boolean,blocked:boolean,busy:boolean,
  send:(action:()=>Promise<unknown>,message:string)=>void}){
  const {route:r,id,planId,depot}=item
  const [failed,choose]=useState(false)
  const s=r.execution
  const paused=r.status==='Suspended',done=r.status==='Completed'
  const current=s?.index??0
  const next=r.stops[current]?.order
  const phase=s?.phase
  const [queued,mark]=useState(false)
  const [problem,fail]=useState('')
  async function act(action:string,form?:FormData){
    if(form&&next&&s){
      mark(true);fail('')
      try{
        const attempt=new Date().toISOString()
        const photo=await compress(form.get('photo') as File)
        const body={action,orderId:next.id,version:s.version,attempt,operation:crypto.randomUUID(),photo,
          reason:form.get('reason'),comment:form.get('comment')}
        if(action==='fail'&&!String(body.reason||'').trim())throw Error('Укажіть причину невдачі.')
        await enqueue(owner,id,body)
        choose(false)
      }catch(e){fail((e as Error).message)}
      finally{mark(false)}
      return
    }
    send(()=>request('driver/trips/'+id,{action,version:s?.version??0,orderId:next?.id}),'')

  }
  return <div className="trip workday">
    <h3>План № {planId} · {r.assignedCar?.plate}</h3>
    <small>{dateLabel(r.start)} · {r.start.slice(11,16)}–{r.end.slice(11,16)} · {r.distance.toFixed(1)} км · {r.weight.toFixed(1)} кг</small>
    <p>{done||paused||!phase?labels[r.status]:phases[phase]} · Опрацьовано {current} з {r.stops.length} · Доставлено {s?.receipts.filter(x=>x.success).length??0}</p>
    {s?.paused&&<p>Зупинено о {stamp(s.paused)} · {phases[s.phase]}</p>}
    {!done&&<div className="capacity">
      {next&&phase!=='Loading'?<>
        <strong>{phase==='AtStop'?'Поточна':'Наступна'} зупинка · № {next.id}</strong>
        <Navigate point={next}/>
        <p>{next.name} · <a href={'tel:'+next.phone}>{next.phone}</a><br/>
          {next.start.slice(0,5)}–{next.end.slice(0,5)} · {next.weight} кг · {next.volume} м³ · {next.minutes} хв</p>
      </>:<><strong>Депо · {depot.name}</strong><Navigate point={depot}/></>}
    </div>}
    {problem&&<p role="alert">{problem}</p>}
    <fieldset disabled={busy||queued}>
      {r.status==='Assigned'&&<>
        {!ready&&<p>Для початку рейсу відкрийте відповідну зміну.</p>}
        <button disabled={!ready||blocked} onClick={()=>act('start')}>Розпочати рейс</button>
      </>}
      {paused&&<button onClick={()=>act('resume')}>Продовжити рух</button>}
      {r.status==='InProgress'&&<>
        {phase==='Loading'&&<button onClick={()=>act('depart')}>Завантажено · Виїхати з депо</button>}
        {phase==='InTransit'&&<button onClick={()=>act('arrive')}>Прибув на зупинку</button>}
        {phase==='Returning'&&<button onClick={()=>act('complete')}>Повернувся в депо · Завершити рейс</button>}
        {(phase==='InTransit'||phase==='Returning')&&<button className="sub" onClick={()=>act('pause')}>Призупинити рейс</button>}
        {phase==='AtStop'&&<form key={current} onSubmit={e=>{
          e.preventDefault()
          if(confirm('Зберегти результат? Після підтвердження його не можна змінити.'))
            act(failed?'fail':'deliver',new FormData(e.currentTarget))
        }}>
          <label>Результат доставки<select value={failed?'fail':'deliver'} onChange={e=>choose(e.target.value==='fail')}>
            <option value="deliver">Доставлено</option><option value="fail">Не доставлено</option>
          </select></label>
          {failed&&<label>Причина невдачі<input name="reason" list="reasons" required maxLength={300}/></label>}
          <datalist id="reasons"><option>Клієнт відсутній</option><option>Клієнт відмовився від вантажу</option></datalist>
          <label>Коментар<input name="comment" maxLength={1000}/></label>
          <label>Фото<input type="file" name="photo" accept="image/*"/></label>
          <button>Зберегти результат</button>
        </form>}
      </>}
    </fieldset>
    {s&&<p>Початок рейсу · {stamp(s.started)}
      {s.departed&&<><br/>Виїзд · {stamp(s.departed)}</>}
      {s.arrival&&<><br/>Прибуття · {stamp(s.arrival)}</>}
      {s.finished&&<><br/>Завершення · {stamp(s.finished)}</>}</p>}
    <details open={done}><summary>Маршрут і результати ({r.stops.length})</summary>
      <h4>{depot.name}</h4><Navigate point={depot}/>
      {r.stops.map(({order:o,arrival},i)=>{
        const entry=s?.receipts[i]
        return <div key={o.id} className="leg"><strong>{i+1}. {arrival.slice(11,16)} · № {o.id} · {o.name}</strong>
          <Navigate point={o}/>
          <p>{o.start.slice(0,5)}–{o.end.slice(0,5)} · {o.weight} кг · {o.volume} м³ · {o.minutes} хв</p>
          {entry&&<><div>Прибуття · {stamp(entry.arrival)}</div>
            <div>{entry.success?'Доставлено':'Не доставлено'} · {stamp(entry.time)}</div>
            <div>{entry.reason}</div><div>{entry.comment}</div>
            {entry.photo&&<a target="_blank" rel="noreferrer" href={'/api/driver/trips/'+id+'/photo/'+o.id}>Переглянути фото</a>}</>}
        </div>
      })}
    </details>
  </div>
}

export function DriverDay({focus,owner}:{owner:string,focus?:string}){
  const trips=useRecords<Message[]>('driver/inbox')
  useEffect(()=>{
    const refresh=()=>trips.run(async()=>{},'Результат доставки збережено.')
    window.addEventListener('delivered',refresh)
    return ()=>window.removeEventListener('delivered',refresh)
  },[trips.run])
  const periods=useRecords<Period[]>('driver/shifts')
  const [chosen,pick]=useState(0)
  const active=periods.data?.find(s=>s.actualStart&&!s.actualEnd)
  const working=trips.data?.some(x=>['InProgress','Suspended'].includes(x.route.status))??false
  const busy=periods.busy||trips.busy
  const list=trips.data?.filter(item=>!focus||focus===item.id).sort((a,b)=>Number(a.route.status==='Completed')-Number(b.route.status==='Completed')||
    a.route.start.localeCompare(b.route.start))
  const matches=(s:Period,r:Message['route'])=>r.start.slice(0,10)===s.date&&r.start.slice(11,19)>=s.start&&
    Date.parse(r.end+'Z')+60000*s.pause<=Date.parse(s.date+'T'+s.end+'Z')
  const target=list?.find(x=>x.route.status==='Assigned')
  const selected=active||periods.data?.find(s=>s.id===chosen)||
    periods.data?.find(s=>!s.actualStart&&target&&matches(s,target.route))||
    periods.data?.find(s=>!s.actualStart&&s.date===today())||periods.data?.[0]
  return <><div className="bar"><h2>{focus?'Мій рейс':'Мої рейси'}</h2>{focus&&<a href="#Мої рейси">Усі рейси</a>}<button className="sub" disabled={busy} onClick={()=>location.reload()}>Оновити</button></div>
    {selected?<div className="original">
      <label>Зміна за графіком<select disabled={!!active||busy} value={selected.id} onChange={e=>pick(+e.target.value)}>
        {periods.data?.map(s=><option key={s.id} value={s.id}>{dateLabel(s.date)} · {s.start.slice(0,5)}–{s.end.slice(0,5)} {s.actualEnd?'· Закрито':''}</option>)}
      </select></label>
      <small>Перерва {selected.pause} хв · Час за Києвом</small>
      {selected.actualStart&&<div>Початок зміни · {stamp(selected.actualStart)}</div>}
      {selected.actualEnd?<div>Кінець зміни · {stamp(selected.actualEnd)}</div>:
        <button disabled={busy||working} onClick={()=>{
          if(active&&!confirm('Завершити зміну? Відкрити її повторно не можна.'))return
          pick(selected.id)
          periods.run(()=>request('driver/shifts/'+selected.id+(active?'/end':'/start'),{}),'')
        }}>{active?'Завершити зміну':'Розпочати зміну'}</button>}
    </div>:periods.data&&<p>Немає запланованих змін.</p>}
    <div className="trip-feedback">{periods.feedback}{trips.feedback}</div>
    {list?.length===0&&<p>Призначених рейсів немає.</p>}
    {list?.map(item=><TripCard owner={owner} key={item.id} item={item} blocked={working} busy={busy} ready={!!active&&matches(active,item.route)} send={trips.run}/>)}
  </>
}
