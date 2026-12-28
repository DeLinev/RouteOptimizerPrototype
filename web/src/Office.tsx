import { useEffect, useState, type FormEvent } from 'react'
import { request, roles } from './api'

export function useRecords<T>(path: string) {
  const [data, set] = useState<T>()
  const [error, fail] = useState('')
  const [notice, tell] = useState('')
  const [busy, wait] = useState(false)
  async function run(action: () => Promise<unknown>, message: string, done?: () => void) {
    if (busy) return
    wait(true)
    fail('')
    tell('')
    try {
      await action()
      set(await request(path))
      done?.()
      tell(message)
    } catch (e) { fail((e as Error).message) }
    finally { wait(false) }
  }
  useEffect(() => { request(path).then(set).catch(e => fail(e.message)) }, [path])
  const feedback = error ? <p role="alert">{error}</p> : notice ? <p role="status">{notice}</p> : null
  return { data, run, feedback, busy, clear: () => { fail(''); tell('') } }
}

export function fields(e: FormEvent<HTMLFormElement>) {
  e.preventDefault()
  return Object.fromEntries(new FormData(e.currentTarget)) as Record<string,string>
}

export function Hours({ hours }: { hours: string }) {
  const [start,end] = hours.split('–')
  return <div className="coords">
    <label>Початок роботи<input required type="time" name="start" defaultValue={start}/></label>
    <label>Кінець роботи<input required type="time" name="end" defaultValue={end}/></label>
  </div>
}

export function Company({ rename }: { rename: (name: string) => void }) {
  const { data, feedback, run, busy } = useRecords<{name:string, contact:string, hours:string, version:number}>('admin/company')
  return <><h2>Компанія</h2>
    {data && <form className="sheet" key={data.version} onSubmit={e => {
      const values = fields(e)
      run(() => request('admin/company', {...values, version:data.version}, 'PUT'), 'Дані компанії оновлено.', () => rename(values.name.trim()))
    }}>
      <fieldset disabled={busy}>
        <label>Назва компанії<input name="name" defaultValue={data.name} maxLength={120} required/></label>
        <label>Контактні дані<input name="contact" defaultValue={data.contact} maxLength={120} required/></label>
        <Hours hours={data.hours}/>
        <button>Зберегти зміни</button>
      </fieldset>
    </form>}{feedback}</>
}

type Person = { id:number, name:string, email:string, role:keyof typeof roles, phone:string, license:string,
  category:string, version:number, status:keyof typeof states, mailbox?:string, expires?:string }
const states = { Active:'Активний', PendingActivation:'Очікує активації', Deactivated:'Деактивований' }
export function Staff() {
  const { data, feedback, run, busy, clear } = useRecords<Person[]>('admin/staff')
  const [query, search] = useState(()=>location.hash.split('/')[1]?'№'+location.hash.split('/')[1]:'')
  const [editing, edit] = useState<Person | 'new'>()
  const [role, choose] = useState('Driver')
  const person = editing === 'new' ? undefined : editing
  const list = data?.filter(p => query.startsWith("№")?query==="№"+p.id:[p.name,p.email,p.phone,roles[p.role],states[p.status]].join(' ').toLowerCase().includes(query.trim().toLowerCase()))
  function open(p?:Person) {
    edit(p || 'new')
    choose(p?.role || 'Driver')
    clear()
  }
  function access(p:Person, action:string) {
    if (action==='deactivate' && !confirm('Деактивувати обліковий запис? Працівник втратить доступ.')) return
    run(() => request('admin/staff/'+p.id+'/'+action+'?version='+p.version, {}),
      action==='resend' ? 'Новий лист надіслано. Попереднє посилання втратило чинність.' : 'Доступ припинено.')
  }
  return <>
    <div className="bar"><h2>Працівники</h2>
      {!editing && <button onClick={() => open()}>Запросити працівника</button>}</div>
    {editing ? <form className="sheet" onSubmit={e => {
      const f = fields(e)
      const body = { ...f, role, license:f.license || '', category:f.category || '', version:person?.version || 0 }
      run(() => person ? request('admin/staff/'+person.id, body,'PUT') : request('admin/staff',body),
        person ? 'Дані збережено.' : 'Запрошення надіслано.', () => {edit(undefined); search('')})
    }}>
      <fieldset disabled={busy}>
        <label>Ім’я та прізвище<input name="name" defaultValue={person?.name} maxLength={120} required/></label>
        <label>Електронна адреса<input name="email" type="email" defaultValue={person?.email} readOnly={!!person} required/></label>
        <label>Телефон<input name="phone" type="tel" maxLength={32} defaultValue={person?.phone}/></label>
        <label>Роль<select value={role} disabled={!!person} onChange={e => choose(e.target.value)}>
          <option value="Driver">Водій</option><option value="Dispatcher">Диспетчер</option>
        </select></label>
        {role==='Driver' && <div className="coords">
          <label>Посвідчення<input name="license" maxLength={40} defaultValue={person?.license}/></label>
          <label>Категорія<input name="category" maxLength={20} defaultValue={person?.category}/></label>
        </div>}
        <div className="actions"><button>{person ? 'Зберегти зміни' : 'Надіслати запрошення'}</button>
        <button type="button" className="sub" onClick={() => { edit(undefined); clear() }}>Скасувати</button></div>
      </fieldset>
    </form> : <input type="search" aria-label="Пошук працівників" placeholder="Ім’я, адреса, телефон або роль" value={query} onChange={e=>search(e.target.value)}/>}
    {feedback}
    {!editing && list?.map(p => <article key={p.id}>
      <div><strong>{p.name}</strong><div>{roles[p.role]} · {states[p.status]}</div>
        <small>{p.email} {p.phone}</small>
        {p.expires && <div>{Date.parse(p.expires)<Date.now() ? 'Строк минув' : 'Чинне до '+new Date(p.expires).toLocaleString('uk-UA')}</div>}</div>
      {p.role!=='Admin' && p.status!=='Deactivated' && <div className="actions">
        {p.mailbox && <a target="_blank" rel="noreferrer" href={'#mail/'+p.mailbox}>Відкрити лист</a>}
        {p.status==='PendingActivation' && <button className="sub" disabled={busy} onClick={()=>access(p,'resend')}>Надіслати знову</button>}
        <button className="sub" disabled={busy} onClick={()=>open(p)}>Редагувати</button>
        <button className="danger" disabled={busy} onClick={()=>access(p,'deactivate')}>Деактивувати</button>
      </div>}
    </article>)}
    {!editing && list?.length===0 && <p>Працівників не знайдено.</p>}
  </>
}

type Message = { letter:{name:string, email:string, company:string, sent:string, expires:string}, token:string }
export function Invitation() {
  const [mode,key] = location.hash.slice(1).split('/')
  const [mail,set] = useState<Message>()
  const [error,fail] = useState('')
  const [busy,wait] = useState(false)
  const [email,activated] = useState('')
  useEffect(() => {
    if (mode==='mail') request('mail',{ key }).then(set).catch(e => fail(e.message))
  }, [mode,key])
  return <main className="workspace"><section className="sheet">
    {mode==='mail' ? mail && <>
      <h2>Запрошення до компанії «{mail.letter.company}»</h2>
      <small>Одержувач · {mail.letter.email} · {new Date(mail.letter.sent).toLocaleString('uk-UA')}</small>
      <p>Вітаємо, {mail.letter.name}! Задайте пароль для входу до системи «Рейс». Посилання діє до {new Date(mail.letter.expires).toLocaleString('uk-UA')}.</p>
      <a href={'#activate/'+mail.token}>Активувати обліковий запис</a>
    </> : email ? <><h2>Обліковий запис активовано</h2><p>Тепер ви можете увійти за адресою {email}.</p><a href="/">До входу</a></> :
      <form onSubmit={async e=>{
        const f=fields(e)
        if (f.password!==f.repeat) return fail('Паролі не збігаються.')
        wait(true)
        fail('')
        try { activated((await request('activate',{token:key,password:f.password})).email) }
        catch(e) { fail((e as Error).message) }
        finally { wait(false) }
      }}><h2>Активація облікового запису</h2>
        <fieldset disabled={busy}>
          <label>Новий пароль<input type="password" name="password" autoComplete="new-password" minLength={8} maxLength={128} required/></label>
          <label>Повторіть пароль<input type="password" name="repeat" autoComplete="new-password" required/></label>
          <button>Активувати</button>
        </fieldset>
      </form>}
    {error && <p role="alert">{error}</p>}
  </section></main>
}
