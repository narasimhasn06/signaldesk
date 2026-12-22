import { read, write } from './storage'

const TOKEN_KEY = 'sd-token'
// The token lives for this browser tab only (sessionStorage), and is cleared on sign-out.
let token: string | null = read('session', TOKEN_KEY)
let onUnauthorized: (() => void) | null = null

export const getToken = () => token
export function setToken(value: string | null) {
  token = value
  write('session', TOKEN_KEY, value)
}
export const setUnauthorizedHandler = (fn: (() => void) | null) => { onUnauthorized = fn }

export class ApiError extends Error {
  status: number
  /** Field name → problems, from a 400 validation answer. */
  fields: Record<string, string[]>
  constructor(message: string, status: number, fields: Record<string, string[]> = {}) {
    super(message)
    this.status = status
    this.fields = fields
  }
}

async function toError(res: Response) {
  const p = await res.json().catch(() => null)
  const fields: Record<string, string[]> = p?.errors ?? {}
  const fallback =
    res.status === 403 ? 'Your role cannot do this.'
    : res.status === 429 ? 'Too many attempts. Wait a minute and try again.'
    : `Request failed (${res.status})`
  return new ApiError(p?.detail ?? fallback, res.status, fields)
}

export async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  if (token) headers.set('Authorization', `Bearer ${token}`)
  if (init.body && !headers.has('Content-Type')) headers.set('Content-Type', 'application/json')
  const res = await fetch(path, { ...init, headers })
  if (res.status === 401 && token) onUnauthorized?.()   // expired or revoked: back to sign-in
  if (!res.ok) throw await toError(res)
  return (res.status === 204 ? null : await res.json()) as T
}

export const apiPut = <T>(path: string, body: unknown) => api<T>(path, { method: 'PUT', body: JSON.stringify(body) })
export const apiPost = <T>(path: string, body?: unknown) =>
  api<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })
export const apiDelete = (path: string) => api<null>(path, { method: 'DELETE' })
