import {useEffect,useState} from 'react'
import {request} from './api'

type Command={action:string,orderId:number,version:number,attempt:string,operation:string}
type Entry={key:string,owner:string,trip:string,body:Command}
const refresh=()=>window.dispatchEvent(new Event('outbox'))
const channel=typeof BroadcastChannel==='function'?new BroadcastChannel('reis-outbox'):null
channel?.addEventListener('message',()=>refresh())
function changed(){refresh();channel?.postMessage('changed')}

function store<T>(mode:IDBTransactionMode,query:(store:IDBObjectStore)=>IDBRequest<T>){
  return new Promise<T>((resolve,reject)=>{
    const open=indexedDB.open('reis-deliveries',1)
    const fail=()=>reject(Error('Черга недоступна. Перевірте вільне місце та дозволи браузера.'))
    open.onupgradeneeded=()=>open.result.createObjectStore('pending',{keyPath:'key'})
    open.onerror=fail
    open.onsuccess=()=>{
      const db=open.result
      const tx=db.transaction('pending',mode)
      const result=query(tx.objectStore('pending'))
      tx.oncomplete=()=>resolve(result.result)
      tx.onabort=()=>result.error?.name==='ConstraintError'?reject(Error('Результат цієї зупинки вже в черзі.')):fail()
      db.close()
    }
  })
}
const list=async(owner:string)=>(await store<Entry[]>('readonly',s=>s.getAll())).filter(x=>x.owner===owner)
export async function enqueue(owner:string,trip:string,body:Command){
  await store('readwrite',s=>s.add({owner,trip,body,key:[owner,trip,body.orderId].join('/')}))
  changed()
}
async function remove(entry:Entry){
  await store('readwrite',s=>s.delete(entry.key))
  changed()
}
export function Outbox({owner,offline=false}:{owner:string,offline?:boolean}){
  const [rows,set]=useState<Entry[]>([])
  const [error,fail]=useState('')
  const [sending,wait]=useState(false)
  const [online,connect]=useState(navigator.onLine)
  const [retry,tick]=useState(0)
  useEffect(()=>{
    let active=true,running=false,again=false
    async function sync(){
      if(running){again=true;return}
      running=true
      try{
        const entries=await list(owner)
        if(!active)return
        set(entries)
        if(!entries.length||!navigator.onLine||offline)return
        wait(true);fail('')
        for(const entry of entries){
          if(!active)return
          await request('driver/trips/'+entry.trip,entry.body)
          await remove(entry)
          window.dispatchEvent(new Event('delivered'))
        }
      }catch(e){if(active)fail(e instanceof TypeError?'Сервер недоступний. Результат збережено на пристрої.':(e as Error).message)}
      finally{
        running=false
        if(active){wait(false);if(again){again=false;void sync()}}
      }
    }
    function network(){
      connect(navigator.onLine)
      if(offline&&navigator.onLine)location.reload()
      else void sync()
    }
    void sync()
    window.addEventListener('outbox',sync)
    window.addEventListener('online',network)
    window.addEventListener('offline',network)
    return ()=>{active=false;window.removeEventListener('outbox',sync);window.removeEventListener('online',network);window.removeEventListener('offline',network)}
  },[owner,offline,retry])
  return <div className="queue">
    {(!online||offline)&&<p role="status">Немає зв’язку. Результати з черги буде надіслано після підключення.</p>}
    {!!rows.length&&<><h3>Черга доставки · {rows.length}</h3>
      {rows.map(row=><div key={row.key}>№ {row.body.orderId} · {row.body.action==='deliver'?'Доставлено':'Не доставлено'} · {new Date(row.body.attempt).toLocaleString('uk-UA',{timeZone:'Europe/Kyiv'})}
        <div>{sending?'Надсилання…':'Збережено на пристрої'}</div>
        {error&&!sending&&<button className="danger" onClick={()=>{if(confirm('Вилучити непідтверджений запис із пристрою?'))void remove(row)}}>Вилучити з черги</button>}
      </div>)}
      <button className="sub" disabled={sending} onClick={()=>offline?location.reload():tick(n=>n+1)}>Надіслати повторно</button>
    </>}
    {error&&<p role="alert">{error}</p>}
  </div>
}
