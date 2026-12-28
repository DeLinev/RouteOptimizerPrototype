import { useEffect, useRef, useState, type PointerEvent } from 'react'
import { request } from './api'

type Point = { latitude:number, longitude:number }
type Match = Point & {normalizedAddress:string}
type Location = Point & {address:string}
const kyiv = {latitude:50.45,longitude:30.52}

// Власна схематична підкладка у локальній рівнопроміжній проєкції.
const roads = [
  [[30.519,50.439],[30.520,50.442],[30.523,50.447],[30.5234,50.4501],[30.528,50.453]],
  [[30.511,50.438],[30.511,50.441],[30.512,50.454],[30.517,50.46],[30.515,50.465]],
  [[30.505,50.467],[30.515,50.465],[30.526,50.459],[30.528,50.453]],
  [[30.53,50.474],[30.533,50.479],[30.535,50.49]],
  [[30.475,50.448],[30.486,50.447],[30.50,50.446],[30.511,50.442],[30.520,50.442]],
  [[30.498,50.457],[30.512,50.454],[30.5234,50.4501]],
  [[28.65,50.253],[28.658,50.254],[28.664,50.255],[28.68,50.258]]
]
const labels = [
  [30.523,50.447,'Хрещатик'],[30.515,50.465,'Поділ'],[30.533,50.479,'Електриків'],
  [30.511,50.441,'Володимирська'],[30.486,50.447,'Берестейський просп.'],
  [30.5234,50.4501,'Майдан Незалежності'],[28.658,50.254,'Соборний майдан'],[28.664,50.255,'Київська']
] as const

export function Address({ initial, text='', title='Адреса' }: { initial?:Location, text?:string, title?:string }) {
  const [address,write] = useState(initial?.address || text)
  const [lat,setLat] = useState(initial ? String(initial.latitude) : '')
  const [lon,setLon] = useState(initial ? String(initial.longitude) : '')
  const [center,move] = useState<Point>(initial || kyiv)
  const [scale,zoom] = useState(11000)
  const [list,suggest] = useState<Match[]>([])
  const [hint,tell] = useState('')
  const [previous,remember] = useState<Point>()
  const [near,nearest] = useState('')
  const generation = useRef(0)
  const timer = useRef<number>(0)
  useEffect(()=>{
    if (!initial && text) search(text)
    return ()=>{clearTimeout(timer.current); generation.current++}
  },[])
  const valid = lat!=='' && lon!=='' && Math.abs(+lat)<=90 && Math.abs(+lon)<=180
  function reset() {
    clearTimeout(timer.current)
    tell(''); suggest([]); nearest('')
    return ++generation.current
  }
  function search(value:string) {
    write(value)
    const key=reset()
    if (valid) remember({latitude:+lat,longitude:+lon})
    setLat(''); setLon('')
    if (value.trim().length<2) return
    timer.current=window.setTimeout(async()=>{
      try {
        const hits:Match[]=await request('addresses',{text:value})
        if (generation.current!==key) return
        suggest(hits)
        if (!hits.length) tell('Збігу немає. Вкажіть точку на карті або введіть координати.')
        if (hits.length>1) tell('Виберіть потрібну адресу або уточніть точку на карті.')
      } catch(e) { if (generation.current===key) tell((e as Error).message) }
    },250)
  }
  function choose(m:Match) {
    reset(); remember(undefined); write(m.normalizedAddress); setLat(String(m.latitude)); setLon(String(m.longitude)); move(m)
  }
  function reverse(a:string,b:string) {
    const key=reset()
    setLat(a);setLon(b)
    if (!a || !b || Math.abs(+a)>90 || Math.abs(+b)>180) return
    const point={latitude:+a,longitude:+b}
    move(point); remember(undefined)
    timer.current=window.setTimeout(async()=>{
      try {
        const result=await request('addresses',{point})
        if (key!==generation.current) return
        if (result.address) nearest(result.address)
        else tell('Адресу точки не знайдено. Перевірте назву вручну.')
      } catch(e) { if (key===generation.current) tell((e as Error).message) }
    },250)
  }
  const factor = scale*Math.max(0.01,Math.cos(center.latitude*Math.PI/180))
  const x=(lon:number)=>250+(lon-center.longitude)*factor
  const y=(lat:number)=>135-(lat-center.latitude)*scale

  function position(event:PointerEvent<SVGSVGElement>,finish:boolean) {
    const svg=event.currentTarget
    const p=new DOMPoint(event.clientX,event.clientY).matrixTransform(svg.getScreenCTM()!.inverse())
    const a=Math.max(-90,Math.min(90,center.latitude+(135-p.y)/scale)).toFixed(6)
    const b=Math.max(-180,Math.min(180,center.longitude+(p.x-250)/factor)).toFixed(6)
    if (finish) reverse(a,b)
    else { setLat(a);setLon(b) }
  }
  return <div className="address">
    <label>{title}<input required name="address" autoComplete="off" maxLength={250} value={address}
      onChange={e=>search(e.target.value)} placeholder="Місто, вулиця, будинок"/></label>
    {!valid && previous && <button type="button" className="sub" onClick={()=>reverse(String(previous.latitude),String(previous.longitude))}>Залишити попередню точку</button>}
    {list.map(m=><button className="sub" type="button" key={m.latitude+':'+m.longitude+m.normalizedAddress}
      onClick={()=>choose(m)}>{m.normalizedAddress}</button>)}
    {hint && <small>{hint}</small>}
    <div className="map">
      <svg viewBox="0 0 500 270" aria-label="Карта адреси" onPointerDown={e=>{
        reset(); e.currentTarget.setPointerCapture(e.pointerId); position(e,false)
      }} onPointerMove={e=>{if(e.currentTarget.hasPointerCapture(e.pointerId))position(e,false)}}
        onPointerUp={e=>position(e,true)}>
        <MapBase x={x} y={y} scale={scale}/>
        {valid && <g transform={'translate('+x(+lon)+' '+y(+lat)+')'} data-testid="marker">
          <path d="M0 0Q-16 -17 -16 -26A16 16 0 1 1 16 -26Q16 -17 0 0" fill="#08665d" stroke="white" strokeWidth="2"/>
          <circle cy="-26" r="6" fill="#bbf279"/>
        </g>}
      </svg>
      <div><button type="button" aria-label="Наблизити" onClick={()=>zoom(Math.min(176000,scale*2))}>+</button>
      <button type="button" aria-label="Віддалити" onClick={()=>zoom(Math.max(1375,scale/2))}>−</button></div>
    </div>
    <small>Схема місцевості · натисніть на карту або перетягніть маркер.</small>
    {near && near!==address && <button type="button" className="sub" onClick={()=>{write(near);nearest('')}}>Використати адресу «{near}»</button>}
    <div className="coords">
      <label>Широта<input name="latitude" type="number" min="-90" max="90" step="any" required value={lat} onChange={e=>reverse(e.target.value,lon)}/></label>
      <label>Довгота<input name="longitude" type="number" min="-180" max="180" step="any" required value={lon} onChange={e=>reverse(lat,e.target.value)}/></label>
    </div>
  </div>
}

export function MapBase({x,y,scale}:{x:(b:number)=>number,y:(a:number)=>number,scale:number}) {
  const points=(path:number[][])=>path.map(([b,a])=>x(b)+','+y(a)).join(' ')
  return <>
        <defs><pattern id="grid" width="40" height="40" patternUnits="userSpaceOnUse">
          <path d="M0 40V0H40" fill="none" stroke="#cbdfd8"/></pattern></defs>
        <rect width="500" height="270" fill="url(#grid)"/>
        <polyline fill="none" stroke="#a5d9e6" strokeWidth={scale*.004}
          points={points([[30.54,50.50],[30.532,50.47],[30.533,50.46],[30.55,50.445],[30.57,50.43]])}/>
        {roads.map((r,i)=><polyline key={i} points={points(r)} fill="none" stroke="white" strokeWidth="8"/>)}
        {labels.map(([b,a,name],i)=> Math.abs(x(b)-250)<300 && Math.abs(y(a)-135)<150 &&
          (scale>=10000 || i<3) && <g key={name} transform={'translate('+x(b)+' '+y(a)+')'}>
          <circle r="4" fill="#357368"/><text x={x(b)>305?-8:8} textAnchor={x(b)>305?'end':'start'} y="5" fontSize="15" fill="#245459">{name}</text>
        </g>)}
  </>
}
