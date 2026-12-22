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
  bannedTopics: string[]
  defaultHashtags: string[]
  languages: string[]
  updatedAt: string
  canEdit: boolean
}

export type BrandProfileInput = Omit<BrandProfile, 'updatedAt' | 'canEdit'>

// Day 3: the news radar

export type ShiftStatus = 'Running' | 'Succeeded' | 'Partial' | 'Failed'

export type SourceRun = {
  sourceId: string
  name: string
  kind: string
  status: 'ok' | 'failed' | 'skipped'
  fetched: number
  kept: number
  error: string | null
  ms: number
}

export type Shift = {
  id: string
  workspace: string
  trigger: 'Manual' | 'Schedule'
  startedBy: string
  startedAt: string
  finishedAt: string | null
  status: ShiftStatus
  sourcesTotal: number
  sourcesFailed: number
  sourcesSkipped: number
  itemsFetched: number
  itemsFiltered: number
  itemsNew: number
  itemsMerged: number
  sources: SourceRun[]
  filtered: Record<string, number>
  topics?: PipelineTopics | null
}

export type PipelineTopics = { topics: number; cards: number; sentToTelegram: number; notes: string[] }

export type NewsItem = {
  id: string
  title: string
  summary: string
  url: string
  publishedAt: string
  firstSeenAt: string
  sources: string[]
  maxSourceWeight: number
  origin: string
}

export type SourceCategory = 'Vendor' | 'News' | 'Developer' | 'Search'

export type NewsSource = {
  id: string
  name: string
  kind: 'Rss' | 'HackerNews' | 'GitHubTrending' | 'GroundedSearch'
  category: SourceCategory
  url: string
  weight: number
  enabled: boolean
  requireAiKeywords: boolean
  lastRunAt: string | null
  lastStatus: 'ok' | 'failed' | 'skipped' | null
  lastError: string | null
  lastItemCount: number
  consecutiveFailures: number
}

export type SourceList = { sources: NewsSource[]; canEdit: boolean }

// Day 4: topics

export type TopicStatus = 'Candidate' | 'Card' | 'Picked' | 'Skipped' | 'Combined'
export type ScorePart = { factor: string; points: number; max: number; reason: string }

export type Topic = {
  id: string
  shiftId: string
  rank: number
  status: TopicStatus
  title: string
  whatHappened: string
  whyItMatters: string
  angle: string
  score: number
  breakdown: ScorePart[]
  links: string[]
  sourceNames: string[]
  itemCount: number
  newestAt: string
  builtAt: string
  sentAt: string | null
  decidedAt: string | null
  decidedVia: string | null
  decidedByName: string | null
  combinedIntoId: string | null
}

export type TopicList = { date: string | null; dates: string[]; topics: Topic[]; canDecide: boolean; canBuild: boolean; telegramReady: boolean }

export type TopicSettings = {
  weightRecency: number
  weightSources: number
  weightDepth: number
  weightFit: number
  weightNovelty: number
  cardsPerBuild: number
  sendToTelegram: boolean
  focusKeywords: string[]
  canEdit: boolean
}
