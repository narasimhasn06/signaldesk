import { createContext, useContext } from 'react'
import type { Workspace } from './types'

export type WorkspaceState = {
  workspaces: Workspace[]
  current: Workspace | null
  select: (slug: string) => void
}

export const WorkspaceContext = createContext<WorkspaceState | null>(null)

export function useWorkspace() {
  const ctx = useContext(WorkspaceContext)
  if (!ctx) throw new Error('useWorkspace must be used inside WorkspaceProvider')
  return ctx
}

export const canEdit = (w: Workspace | null) => !!w && (w.role === 'Owner' || w.role === 'Editor')
