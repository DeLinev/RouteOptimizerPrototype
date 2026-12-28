import {useEffect,useState} from 'react'
import {request,roles} from './api'
import {stamp} from './DriverDay'
import {labels} from './Assignments'

type Row={id:number,time:string,actorId:number,name:string,role:keyof typeof roles,action:string,entity:string,number:number,
  route?:string,outcome:string,reason?:string,request:string,changes:string}
type Page={items:Row[],total:number,employees:{id:number,name:string}[],actions:string[]}
const entities:Record<string,string>={company:'Компанія',employee:'Працівник',depot:'Депо',vehicle:'Автомобіль',shift:'Зміна',
  order:'Замовлення',plan:'План',route:'Рейс',request:'Запит'}
const actions:Record<string,string>={login:'Вхід',logout:'Вихід',register:'Реєстрація',activate:'Активація',profile:'Зміна профілю',
  password:'Зміна пароля',invite:'Запрошення',deactivate:'Деактивація',resend:'Повторне запрошення',create:'Створення',
  update:'Редагування',delete:'Видалення',calculate:'Розрахунок',assign:'Призначення',revoke:'Зняття призначення',
  start:'Початок',end:'Кінець зміни',depart:'Виїзд',pause:'Пауза',resume:'Відновлення',arrive:'Прибуття',
  deliver:'Доставлено',fail:'Не доставлено',complete:'Завершення рейсу',import:'Імпорт',discard:'Вилучення рейсу',
  reorder:'Зміна порядку',add:'Додавання зупинки',remove:'Вилучення зупинки',cancel:'Скасування',postpone:'Перенесення',reserve:'Залучення резерву'}
const fields:Record<string,string>={status:'Стан',role:'Роль',active:'Активний',category:'Категорія',payload:'Вантажність, кг',
  volume:'Об’єм, м³',depot_id:'Депо',weight:'Маса, кг',delivery:'Дата доставки',starts:'Початок',ends:'Кінець',minutes:'Хвилини',
  driver_id:'Водій',vehicle_id:'Автомобіль',work_date:'Дата',work:'Робочий день',pause:'Перерва, хв',actual_start:'Фактичний початок',
  actual_end:'Фактичний кінець',hours:'Години роботи',name:'Назва',plate:'Номерний знак',make:'Марка',model:'Модель',
  full_name:'Ім’я',phone:'Телефон',contact:'Контакти',address:'Адреса',customer:'Одержувач',license:'Посвідчення',
  latitude:'Широта',longitude:'Довгота',phase:'Фаза',stops:'Замовлення',processed:'Опрацьовано',attempt:'Час спроби'}
const values:Record<string,string>={...roles,...labels,true:'Так',false:'Ні',Active:'Активний',InRepair:'У ремонті',Decommissioned:'Списано',
  InTransit:'У дорозі',Loading:'Завантаження',Returning:'Повернення в депо',AtStop:'На зупинці',Unassigned:'Без рейсу',Cancelled:'Скасовано'}
const display=(x:unknown)=>x==null?'–':/^\d{4}-\d\d-\d\dT/.test(String(x))?stamp(String(x)):values[String(x)]||String(x)
const links:Record<string,string>={company:'Компанія',employee:'Працівники',vehicle:'Автопарк',depot:'Депо'}
const empty={from:'',to:'',employee:'',action:'',entity:'',number:'',outcome:'',q:'',oldest:'false'}
export function History(){
  const [data,set]=useState<Page>()
  const [error,fail]=useState('')
  const [filters,change]=useState(empty)
  const [page,move]=useState(1)
  const [busy,wait]=useState(true)
  const [refresh,reload]=useState(0)
  useEffect(()=>{
    let active=true
    wait(true);fail('')
    const timer=setTimeout(async()=>{
      const params=new URLSearchParams({page:String(page)})
      for(const [k,v] of Object.entries(filters))if(v.trim())params.set(k,v.trim())
      try{const next=await request('admin/history?'+params);if(active)set(next)}
      catch(e){if(active)fail((e as Error).message)}
      finally{if(active)wait(false)}
    },180)
    return ()=>{clearTimeout(timer);active=false}
  },[page,filters,refresh])
  function bind(k:keyof typeof empty){
    return {value:filters[k],onChange:(e:{target:{value:string}})=>{move(1);change({...filters,[k]:e.target.value})}}
  }
  function reset(number=''){change({...empty,number});move(1)}
  return <>
    <div className="bar"><h2>Журнал дій</h2><button className="sub" onClick={()=>reload(refresh+1)}>Оновити</button></div>
    <div className="coords">
      <label>Від<input type="date" {...bind('from')}/></label><label>До включно<input type="date" {...bind('to')}/></label>
      <label>Працівник<select {...bind('employee')}><option value="">Усі працівники</option>
        {data?.employees.map(p=><option key={p.id} value={p.id}>{p.name} № {p.id}</option>)}</select></label>
      <label>Дія<select {...bind('action')}><option value="">Усі дії</option>
        {data?.actions.map(a=><option key={a} value={a}>{actions[a]||a}</option>)}</select></label>
      <label>Об’єкт<select {...bind('entity')}><option value="">Усі типи</option>
        {Object.entries(entities).map(([k,v])=><option key={k} value={k}>{v}</option>)}</select></label>
      <label>Номер об’єкта або ключ рейсу<input {...bind('number')}/></label>
      <label>Результат<select {...bind('outcome')}><option value="">Усі результати</option>
        <option value="success">Виконано</option><option value="rejected">Відхилено</option></select></label>
      <label>Порядок<select {...bind('oldest')}><option value="false">Спочатку нові</option><option value="true">Спочатку давні</option></select></label>
    </div>
    <label>Пошук<input type="search" placeholder="Виконавець, причина, номер або код запиту" {...bind('q')}/></label>
    <div className="bar"><span>{busy?'Пошук…':'Знайдено подій · '+(data?.total??0)}</span><button className="sub" onClick={()=>reset()}>Очистити фільтри</button></div>
    {error?<p role="alert">{error}</p>:data&&!busy&&<>
      {!data.total&&<p>За цими критеріями подій немає.</p>}
      {data.items.map(row=>{
        const delta=Object.entries(JSON.parse(row.changes) as Record<string,[unknown,unknown]>)
        const link=links[row.entity]
        return <div className="leg" key={row.id}>
          <small>{stamp(row.time)} · {row.name||'Невідомий виконавець'} · {roles[row.role]||'–'} · № {row.actorId}</small>
          <h3>{actions[row.action]||row.action} · {entities[row.entity]} {row.route?'· план ':''}{row.number?'№ '+row.number:''}</h3>
          {row.route&&<div>{row.route} <button className="sub" onClick={()=>reset(row.route)}>Історія рейсу</button></div>}
          {row.outcome==='success'?<span>Виконано</span>:<div className="risk">Відхилено · {row.reason||'Причину не записано'}</div>}
          {link&&row.number>0&&row.action!=='delete'&&<> · <a href={'#'+link+(row.entity==='company'?'':'/'+row.number)}>Відкрити об’єкт</a></>}
          {delta.length>0?<details><summary>Змінені поля ({delta.length})</summary>
            {delta.map(([field,[a,b]])=><div key={field}>{fields[field]||field} · {display(a)} → {display(b)}</div>)}
          </details>:<div><small>Змін полів не зафіксовано</small></div>}
          <small>Код запиту · {row.request}</small>
        </div>
      })}
      {data.total>20&&<div className="bar"><button disabled={page===1} onClick={()=>move(page-1)}>Назад</button>
        {page} / {Math.ceil(data.total/20)}<button disabled={page*20>=data.total} onClick={()=>move(page+1)}>Далі</button></div>}
    </>}
  </>
}
