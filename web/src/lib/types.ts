export type Role = 'Owner' | 'Editor' | 'Viewer'

export type User = { id: string; email: string; name: string; isDemo: boolean }

export type Workspace = {
  id: string
  slug: string
  name: string
  kind: 'Fictional' | 'Real'
  role: Role
  permissionLevel: 'L1' | 'L2' | 'L3'
  timezone: string
}

export type Me = User & { workspaces: Workspace[] }

export type BrandProfile = {
  voice: string
  audience: string
  toneFormal: number
  toneTechnical: number
  toneOpinion: number
  bannedWords: string[]
  defaultHashtags: string[]
  languages: string[]
  updatedAt: string
  canEdit: boolean
}

export type BrandProfileInput = Omit<BrandProfile, 'updatedAt' | 'canEdit'>
