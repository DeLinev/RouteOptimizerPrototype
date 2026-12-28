import {useEffect,useState} from 'react'
import type {Result,Trip} from './Itineraries'
import {request} from './api'

export function useLivePlan(id:number,version:number,apply:(r:Result,v:number)=>void){
  const [live,status]=useState('Підключення…')
  useEffect(()=>{
    let active=true,socket:WebSocket,timer:number,latest=version
    function connect(){
      if(!active)return
      const path='dispatcher/plans/'+id
      const ws=socket=new WebSocket((location.protocol==='https:'?'wss://':'ws://')+location.host+'/api/'+path+'/live')
      ws.onmessage=async e=>{
        if(ws!==socket||!active)return
        try{
          if(+e.data>latest){
            const current=await request(path)
            if(!active||ws!==socket)return
            if(current.plan.version>latest&&current.calculation){
              latest=current.plan.version
              apply(current.calculation,latest)
            }
          }
          status('Оновлення підключено')
        }catch{ws.close()}
      }
      ws.onclose=()=>{
        if(active&&socket===ws){
          status('Немає зв’язку · Відновлюємо підключення…')
          timer=window.setTimeout(connect,2000)
        }
      }
    }
    function reconnect(){clearTimeout(timer);socket.close();connect()}
    function disconnect(){socket.close()}
    connect()
    window.addEventListener('online',reconnect)
    window.addEventListener('offline',disconnect)
    return ()=>{active=false;clearTimeout(timer);socket.close();window.removeEventListener('online',reconnect);window.removeEventListener('offline',disconnect)}
  },[id,version])
  return live
}

const phases:Record<string,string>={Loading:'Завантаження',InTransit:'У дорозі',AtStop:'На зупинці',Returning:'Повернення в депо'}
const minutes=(s:string)=>Number(s.slice(0,2))*60+Number(s.slice(3,5))
const clock=(m:number)=>new Date(m*60000).toISOString().slice(11,16)+(m>=1440?' (+1 доба)':'')
export function progress(r:Trip,now:number){
  const e=r.execution
  const last=e?e.index-(e.arrival?0:1):-1
  const phase=r.status==='Completed'?'Завершено':e?(e.paused?'Пауза · ':'')+phases[e.phase]:''
  const base=e?.receipts.at(-1)?.time||e?.departed||e?.started
  // Для архівного плану порівнюємо час доби за Києвом з вікнами дня доставки.
  const kyiv=(ms:number)=>minutes(new Date(ms).toLocaleTimeString('uk-UA',{timeZone:'Europe/Kyiv',hour:'2-digit',minute:'2-digit'}))
  let cursor=base?kyiv(Date.parse(base)):minutes(r.start.slice(11))
  const elapsed=base?Math.max(0,Math.floor((now-Date.parse(base))/60000)):0
  const forecast=r.stops.map(({order:o,travel},i)=>{
    if(i<(e?.index||0))return null
    let eta=cursor+travel
    if(e&&i===e.index){
      if(e.arrival)eta=kyiv(Date.parse(e.arrival))
      else eta=cursor+(e.phase==='Loading'||e.paused?elapsed+travel:Math.max(travel,elapsed))
    }
    eta=Math.max(eta,minutes(o.start))
    cursor=Math.max(eta+o.minutes,e?.arrival&&i===e.index?cursor+elapsed:0)
    return {time:clock(eta),risk:eta>minutes(o.end)}
  })
  return {last,phase,forecast}
}
