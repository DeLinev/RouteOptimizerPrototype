import {Reports} from './Reports'
import {History} from './History'
import {Outbox} from './Outbox'
import {DriverDay} from './DriverDay'
import {Inbox} from './Assignments'
import { createRoot } from 'react-dom/client'
import { useEffect, useState, type FormEvent } from 'react'
import { RouteMap } from './RouteMap'
import './style.css'
import { Address } from './Address'
import { Fleet } from './Fleet'
import { Plans } from './Plans'
import { Orders } from './Orders'
import { Calendar } from './Calendar'

type User = {
  id:number, companyId: number, name: string, phone: string, role: keyof typeof roles, company: string,
  email: string, version: number
}
import { roles, request } from './api'
import { Company, Invitation, Staff } from './Office'
const titles = { login: 'Вхід у систему', register: 'Реєстрація компанії', profile: 'Мій профіль', password: 'Зміна пароля' }
type Screen = keyof typeof titles

function CompanyDetails({ id }: { id: number }) {
  const [depots, setDepots] = useState<string[]>()
  const [failed, setFailed] = useState(false)
  useEffect(() => {
    request('companies/' + id).then(info => setDepots(info.depots)).catch(() => setFailed(true))
  }, [id])
  return <details>
    <summary>Депо компанії</summary>
    {failed ? <p role="alert">Не вдалося отримати перелік депо.</p> :
      depots?.map(depot => <p key={depot}>{depot}</p>) ?? 'Завантаження…'}
  </details>
}

function App() {
  const [offline,local]=useState(false)
  const [ready, setReady] = useState(false)
  const [user, setUser] = useState<User | null>(null)
  const [screen, setScreen] = useState<Screen>('login')
  const [email, setEmail] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)
  const [tab, select] = useState(location.hash.slice(1))
  useEffect(() => {
    function changed() { select(location.hash.slice(1)) }
    window.addEventListener('hashchange',changed)
    return () => window.removeEventListener('hashchange',changed)
  }, [])
  const pages = user?.role === 'Admin' ? ['Компанія','Працівники','Депо','Автопарк','Журнал дій','Аналітика'] : user?.role==='Dispatcher' ? ['Замовлення','Планування','Графік змін','Сьогодні','Аналітика'] : user?.role==='Driver'?['Мої рейси','Сповіщення']:[]
  const page = pages.find(p => encodeURIComponent(p)===tab || (['Працівники','Депо','Автопарк'].includes(p)&&tab.startsWith(encodeURIComponent(p)+'/')) || (p==='Мої рейси' && tab.startsWith('trips/')) || (p==='Планування' && /^plans(\/(new|[0-9]+))?$/.test(tab)))
  const login = screen === 'login'
  const register = screen === 'register'
  const profile = screen === 'profile'

  function show(next: Screen, message = '') {
    setError('')
    setNotice(message)
    setScreen(next)
  }

  useEffect(() => {
    Promise.all([request('health'), request('me')]).then(([, current]) => {
      setReady(true)
      setUser(current)
      if (current) show('profile')
      if(!current)sessionStorage.removeItem('driver')
    }).catch(()=>{local(true);setError('Сервіс недоступний. Перевірте з’єднання.')})
  }, [])

  const owner=user?.role==='Driver'?user.companyId+'/'+user.id:''
  useEffect(()=>{
    if(owner)sessionStorage.setItem('driver',owner)
    else if(ready)sessionStorage.removeItem('driver')
  },[owner,ready])
  async function run(action: () => Promise<void>) {
    if (busy) return
    setBusy(true)
    setError('')
    setNotice('')
    try { await action() }
    catch (err) { setError(err instanceof TypeError ? 'Помилка з’єднання. Повторіть дію.' : (err as Error).message) }
    finally { setBusy(false) }
  }

  async function enter(data: object) {
    setUser(await request('login', data))
    show('profile')
  }

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = Object.fromEntries(new FormData(event.currentTarget))
    run(async () => {
      if (login) return enter(data)
      if (profile) {
        setUser(await request('me', { ...data, version: user?.version }, 'PUT'))
        setNotice('Зміни збережено.')
      } else if (register) {
        await request('register', { ...data, latitude: Number(data.latitude), longitude: Number(data.longitude) })
        setEmail(String(data.email))
        show('login', 'Компанію зареєстровано. Увійдіть із вашим паролем.')
      } else {
        await request('me/password', data)
        setEmail(user!.email)
        setUser(null)
        show('login', 'Пароль змінено. Увійдіть знову.')
      }
    })
  }

  return <>
    <header><strong><span aria-hidden="true">↗</span> Рейс</strong>
      {user && pages.length>0 && <nav className="tabs">{[...pages,'Профіль'].map(p=>
        <a key={p} href={p==='Планування'?'#plans':'#'+p} aria-current={(page || 'Профіль')===p?'page':undefined}>{p}</a>)}</nav>}
    </header>
    {owner&&<Outbox key={owner} owner={owner}/>}
    {offline&&sessionStorage.getItem('driver')&&<Outbox owner={sessionStorage.getItem('driver')!} offline/>}
    {page && user ? <main className="workspace"><section>
      {page==='Компанія' && <Company rename={company=>setUser({...user,company})}/>}
      {page==='Мої рейси' && <DriverDay owner={owner} key={tab} focus={tab.split('/')[1]}/>}
      {page==='Сповіщення' && <Inbox/>}
      {(page==='Сьогодні'||page==='Аналітика') && <Reports key={page} daily={page==='Сьогодні'} admin={user.role==='Admin'}/>}
      {page==='Журнал дій' && <History/>}
      {page==='Працівники' && <Staff key={tab}/>}
      {page==='Депо' && <Fleet key={tab} depot/>}
      {page==='Автопарк' && <Fleet key={tab} depot={false}/>}
      {page==='Планування' && <Plans key={tab} route={tab}/>}
      {page==='Замовлення' && <Orders/>}
      {page==='Графік змін' && <Calendar/>}
    </section></main> :
    <main>
      <aside>
        <RouteMap />
        <div><h1>Планування<br/>доставок</h1>
          <p>{user ? user.company : 'Від замовлення до останньої зупинки'}</p>
        </div>
      </aside>
      <section>
        {!ready ? error ? <><p role="alert">{error}</p><button onClick={() => location.reload()}>Повторити</button></> :
          <p>Перевіряємо з’єднання…</p> : <>
          <h2>{titles[screen]}</h2>
          {user && <p className="identity">{roles[user.role]} · {user.email}</p>}
          {profile && user?.role === 'Admin' && <CompanyDetails id={user.companyId}/>}
          {notice && <p role="status">{notice}</p>}
          <form key={screen} onSubmit={submit}>
            <fieldset disabled={busy}>
              {register && <label>Назва компанії<input name="company" autoComplete="organization" required maxLength={120}/></label>}
              {(profile || register) && <label>Ім’я та прізвище<input name="name" defaultValue={user?.name} required autoComplete="name" maxLength={120}/></label>}
              {profile && <label>Телефон<input name="phone" type="tel" defaultValue={user?.phone} maxLength={32} autoComplete="tel"/></label>}
              {!user && <label>Електронна адреса<input name="email" type="email" autoComplete="username" required defaultValue={email} placeholder="name@company.ua"/></label>}
              {screen === 'password' && <label>Поточний пароль<input name="current" type="password" autoComplete="current-password" required/></label>}
              {!profile && <label>{screen === 'password' ? 'Новий пароль' : 'Пароль'}
                <input name="password" type="password" autoComplete={login ? 'current-password' : 'new-password'}
                  required minLength={8} maxLength={128} placeholder={login ? 'Введіть пароль' : 'Від 8 символів'}/></label>}
              {register && <Address title="Адреса основного депо"/>}
              {error && <p role="alert">{error}</p>}
              <button>{busy ? 'Зачекайте…' : login ? 'Увійти' : register ? 'Зареєструвати компанію' : profile ? 'Зберегти зміни' : 'Змінити пароль'}</button>
            </fieldset>
          </form>
          <nav>
            {!user && <button disabled={busy} onClick={() => show(login ? 'register' : 'login')}>{login ? 'Зареєструвати компанію' : 'Повернутися до входу'}</button>}
            {user && <button disabled={busy} onClick={() => show(profile ? 'password' : 'profile')}>{profile ? 'Змінити пароль' : 'Назад до профілю'}</button>}
            {user && <button disabled={busy} onClick={() => run(async () => {
              await request('logout', {})
              history.replaceState(null,"","/")
              select("")
              setUser(null)
              setEmail('')
              show('login')
            })}>Вийти</button>}
          </nav>
        </>}
      </section>
    </main>}
  </>
}

if('serviceWorker' in navigator)navigator.serviceWorker.register('/sw.js').catch(()=>{})
const root = createRoot(document.getElementById('root')!)
function renderPage() {
  root.render(/^#(mail|activate)[/]/.test(location.hash) ? <Invitation key={location.hash}/> : <App/>)
}
window.addEventListener('hashchange',renderPage)
renderPage()
