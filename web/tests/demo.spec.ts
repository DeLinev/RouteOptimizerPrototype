import {test,expect} from '@playwright/test'

// Run only against a disposable demo after --reset-demo.
if(process.env.DEMO_FIXTURES==='1') test('Демонстрація. Імпорт, два водії, рейс № 37 та звіти', async({page,browser})=>{
  test.setTimeout(90000)
  page.on('dialog',d=>d.accept())
  const api=page.request
  expect((await api.post('/api/login',{data:{email:'dispatcher@north.example.test',password:process.env.NORTH_DISPATCHER_PASSWORD}})).ok()).toBe(true)
  await page.goto('/#Сьогодні')
  await expect(page.locator('.kpis button').first()).toContainText('1Плани в роботі')
  await page.goto('/#Аналітика')
  await expect(page.locator('.dayRow')).toHaveCount(7)
  await expect(page.locator('.reports')).not.toContainText('Немає даних')
  for(const mixed of [false,true]){
    await page.goto('/#Замовлення')
    await page.getByText('Імпорт із файлу').click()
    await page.locator('[type=file]').setInputFiles(mixed?'public/orders-mixed.csv':'public/orders.csv')
    await page.getByText('Перевірити рядки').click()
    await expect(page.getByText('Усього 3')).toContainText('Готові '+(mixed?2:3))
    await page.getByText('Підтвердити імпорт').click()
    if(mixed){
      await page.locator('article').filter({hasText:'Рядок 3'}).getByText('Виправити').click()
      await page.locator('[name=address]').fill('Контрактова')
      await page.getByRole('button',{name:/^Київ, Контрактова/}).click()
      await page.getByText('Зберегти рядок').click()
    }
    await expect(page.getByText('Усього 3')).toContainText('Створено 3')
    await page.getByText('До замовлень').click()
  }
  await page.goto('/#plans/new')
  const depot=page.getByLabel('Початкове депо')
  await depot.selectOption(await depot.locator('option').filter({hasText:'Північне'}).getAttribute('value') as string)
  await page.getByLabel('Пошук замовлень').fill('050 730')
  await expect(page.locator('tbody input[type=checkbox]')).toHaveCount(6)
  await page.getByLabel('Вибрати всі видимі').check()
  for(const [plate,person] of [['KA 6040 AK','Данило Бойко'],['KA 6041 AK','Ірина Савченко']]){
    const select=page.getByLabel('Водій для '+plate)
    await select.selectOption(await select.locator('option').filter({hasText:person}).getAttribute('value') as string)
  }
  await page.getByText('Зберегти чернетку').click()
  for(const [id,n] of [['import',2],['37',1]] as const){
    if(id==='37')await page.goto('/#plans/37')
    await page.getByText('Розрахувати рейси').click()
    await expect(page.locator('.trip')).toHaveCount(n)
    await expect(page.locator('.capacity')).toContainText('Без рейсу 0')
    await expect(page.locator('[name=chosen]')).toHaveCount(n)
    for(const c of await page.locator('[name=chosen]').all())await c.check()
    const result=page.waitForResponse(r=>r.url().endsWith('/assign'))
    await page.getByText('Призначити вибрані рейси').click()
    const batch=await (await result).json()
    expect(batch.outcomes.map((o:{ok:boolean})=>o.ok)).toEqual(Array(n).fill(true))
  }
  for(const login of ['reserve','courier','driver']){
    const mobile=await browser.newPage()
    mobile.on('dialog',d=>d.accept())
    expect((await mobile.request.post('/api/login',{data:{email:login+'@north.example.test',password:process.env.NORTH_DRIVER_PASSWORD}})).ok()).toBe(true)
    await expect.poll(async()=> (await (await mobile.request.get('/api/driver/inbox')).json()).length).toBe(1)
    await mobile.goto('/#Мої рейси')
    const action=(name:string)=>mobile.getByRole('button',{name}).click()
    await action('Розпочати зміну')
    await action('Розпочати рейс')
    await action('Виїхати з депо')
    for(let i=0;i<(login==='driver'?2:3);i++){
      await action('Прибув на зупинку')
      if(login==='driver'&&i===1){
        await mobile.getByLabel('Результат доставки').selectOption('fail')
        await mobile.getByLabel('Причина невдачі').fill('Клієнт відсутній')
      }
      await action('Зберегти результат')
    }
    await action('Завершити рейс')
    await mobile.close()
  }
})
