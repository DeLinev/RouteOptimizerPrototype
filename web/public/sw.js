// Працюємо лише з оболонкою застосунку. Дані API та фотографії не кешуються.
const bucket='reis-shell'
async function saveShell(){
  const page=await fetch('/',{cache:'no-store'})
  if(!page.ok)throw Error('shell')
  const html=await page.clone().text()
  const assets=[...html.matchAll(/(?:src|href)="(\/assets\/[^"]+)"/g)].map(m=>m[1])
  const cache=await caches.open(bucket)
  await cache.addAll(assets)
  await cache.put('/',page)
  for(const key of await cache.keys()){
    const path=new URL(key.url).pathname
    if(path.startsWith('/assets/')&&!assets.includes(path))await cache.delete(key)
  }
}
self.addEventListener('install',e=>e.waitUntil(saveShell().then(()=>self.skipWaiting())))
self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()))
self.addEventListener('fetch',e=>{
  const url=new URL(e.request.url)
  if(url.origin!==location.origin||e.request.method!=='GET')return
  if(url.pathname==='/'){
    e.waitUntil(saveShell().catch(()=>{}))
    e.respondWith(fetch(e.request).catch(()=>caches.match('/')))
  }else if(url.pathname.startsWith('/assets/')){
    e.respondWith(caches.match(e.request).then(hit=>hit||fetch(e.request)))
  }
})
