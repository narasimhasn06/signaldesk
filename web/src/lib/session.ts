import { createContext, useContext } from 'react'
import type { Me } from './types'

export type AuthState = {
  me: Me | null
  ready: boolean
  login: (email: string, password: string) => Promise<void>
  logout: () => void
  /** Reads /api/me again, after something in it changed (a workspace's permission level). */
  refresh: () => Promise<void>
}

export const AuthContext = createContext<AuthState | null>(null)

export function useAuth() {
  const ctx = useContext(AuthContext)
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider')
  return ctx
}
