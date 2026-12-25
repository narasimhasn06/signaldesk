import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { api, apiPost, getToken, setToken, setUnauthorizedHandler } from './api'
import { AuthContext } from './session'
import type { Me } from './types'

type LoginResponse = { accessToken: string; expiresIn: number }

export function AuthProvider({ children }: { children: ReactNode }) {
  const [me, setMe] = useState<Me | null>(null)
  // With no saved token there is nothing to check, so the app is ready at once.
  const [ready, setReady] = useState(() => !getToken())
  const queryClient = useQueryClient()

  const logout = useCallback(() => {
    setToken(null)
    setMe(null)
    queryClient.clear()   // the next person to sign in must not see this user's data
  }, [queryClient])

  useEffect(() => {
    setUnauthorizedHandler(logout)
    return () => setUnauthorizedHandler(null)
  }, [logout])

  // A token saved in this tab (page reload): find out who it belongs to.
  useEffect(() => {
    if (!getToken()) return
    api<Me>('/api/me')
      .then(setMe)
      .catch(() => setToken(null))
      .finally(() => setReady(true))
  }, [])

  const login = useCallback(async (email: string, password: string) => {
    const r = await apiPost<LoginResponse>('/api/auth/login', { email, password })
    setToken(r.accessToken)
    setMe(await api<Me>('/api/me'))
  }, [])

  const refresh = useCallback(async () => setMe(await api<Me>('/api/me')), [])

  return <AuthContext.Provider value={{ me, ready, login, logout, refresh }}>{children}</AuthContext.Provider>
}
