import { useCallback, useMemo, useState, type ReactNode } from 'react'
import { useAuth } from './session'
import { read, write } from './storage'
import { WorkspaceContext } from './workspaceContext'

const KEY = 'sd-workspace'

/** Remembers the last workspace per browser; falls back to the first one the user belongs to. */
export function WorkspaceProvider({ children }: { children: ReactNode }) {
  const { me } = useAuth()
  const [slug, setSlug] = useState<string | null>(() => read('local', KEY))
  const workspaces = useMemo(() => me?.workspaces ?? [], [me])
  const current = workspaces.find(w => w.slug === slug) ?? workspaces[0] ?? null

  const select = useCallback((next: string) => {
    setSlug(next)
    write('local', KEY, next)
  }, [])

  return <WorkspaceContext.Provider value={{ workspaces, current, select }}>{children}</WorkspaceContext.Provider>
}
