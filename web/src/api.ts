export const roles = { Admin: 'Адміністратор', Dispatcher: 'Диспетчер', Driver: 'Водій' }
export async function request(path: string, data?: object, method = data ? 'POST' : 'GET') {
  const response = await fetch('/api/' + path, {
    method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(data),
  })
  const payload = await response.json().catch(() => null)
  if (!response.ok) {
    if (response.status === 401 && path === 'me' && method === 'GET') return null
    if (response.status === 401 && path !== 'login') throw new Error('Сесію завершено. Оновіть сторінку.')
    throw new Error(typeof payload === 'string' ? payload : 'Не вдалося виконати дію. Спробуйте ще раз.')
  }
  return payload
}
