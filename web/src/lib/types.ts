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
  /** Off: only the owner's own videos, without News, Topics, Studio and Echo. */
  newsShift: boolean
  accentColor: string
  language: string
}

export type Me = User & { workspaces: Workspace[]; canAddWorkspace: boolean }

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

export type TopicStatus = 'Candidate' | 'Card' | 'Picked' | 'Skipped' | 'Combined' | 'NeedsLook'
export type ScorePart = { factor: string; points: number; max: number; reason: string }

/** Day 11: what Echo proved from the source pages, word for word. */
export type TopicFacts = {
  facts: { text: string; quote: string; site: string; url: string; ownFigure: boolean; saidBy: string }[]
  unproven: number
  limits: string[]
  conflicts: string[]
  notRead: string[]
}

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
  trust: number | null
  trustBreakdown: ScorePart[]
  factSheet: TopicFacts | null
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
  minTrust: number
  minInterest: number
  blockedSites: string[]
  allowedSites: string[]
}

// Day 5: content packs, claims and channels

export type ChannelName = 'linkedin' | 'script' | 'youtube' | 'instagram'
export type PackStatus = 'Writing' | 'NeedsFixes' | 'AwaitingApproval' | 'ReadyToPublish' | 'Publishing' | 'Published' | 'PublishFailed' | 'Failed'

export type Draft = {
  channel: ChannelName
  version: number
  versions: number
  title: string
  body: string
  comment: string
  tags: string[]
  lines: string[]
  createdAt: string
  origin: string
  createdByName: string
  issues: string[]
  characters: number
  words: number
  editable: boolean
}

export type PackClaim = {
  id: string
  channel: ChannelName
  text: string
  verdict: 'Supported' | 'Unsupported'
  sourceUrl: string | null
  sourceName: string | null
  reason: string
  checkedBy: string
}

export type Pack = {
  id: string
  topicId: string
  topicTitle: string
  status: PackStatus
  statusReason: string | null
  createdAt: string
  updatedAt: string
  writtenBy: string
  checkedBy: string
  checkedAt: string | null
  notes: string[]
  drafts: Draft[]
  claims: PackClaim[]
  sources: { number: number; url: string; name: string; title: string }[]
  publications: { channel: ChannelName; succeeded: boolean; url: string | null; error: string | null; createdAt: string }[]
  approval: { decision: 'Publish' | 'ReadyOnly' | 'Blocked'; reason: string }
  canEdit: boolean
  canApprove: boolean
  telegramReady: boolean
  sentAt: string | null
  approvedAt: string | null
  approvedVia: string | null
  approvedByName: string | null
  video: VideoApproval
  canRequestApproval: boolean
  youTube: YouTubeState
  instagram: InstagramState
  schedules: ScheduledPost[]
  signal: { ready: boolean; trust: number | null; reasons: string[] }
}

// Day 10: the Short on Instagram, scheduled posts and the calendar
export type InstagramState = {
  state: 'NotAllowed' | 'NotReady' | 'Ready' | 'Failed' | 'Scheduled' | 'Queued' | 'Publishing' | 'Published'
  reason: string
  connected: boolean
  account: string | null
  canPublish: boolean
  mediaId: string | null
  url: string | null
  publishedAt: string | null
  publishedByName: string | null
  lastError: string | null
  coverSet: boolean
  scheduledFor: string | null
}

export type ScheduleChannel = 'linkedin' | 'youtube' | 'instagram'
export type ScheduleStatus = 'Scheduled' | 'Publishing' | 'Done' | 'Failed' | 'Cancelled'
export type ScheduledPost = {
  id: string
  channel: ScheduleChannel
  at: string
  status: ScheduleStatus
  privacy: YouTubePrivacy | null
  shareToFeed: boolean
  warning: string | null
  canCancel: boolean
}

export type CalendarItem = {
  scheduleId: string | null
  packId: string | null
  /** Set for the owner's own videos. */
  uploadId: string | null
  topicTitle: string
  channel: ScheduleChannel
  at: string
  status: ScheduleStatus
  url: string | null
  note: string | null
  warning: string | null
  canCancel: boolean
}
export type Calendar = { from: string; to: string; items: CalendarItem[]; canSchedule: boolean }

// Day 9: the Short on YouTube
export type YouTubePrivacy = 'private' | 'unlisted' | 'public'
export type YouTubeState = {
  state: 'NotAllowed' | 'NotReady' | 'Ready' | 'Failed' | 'Uploading' | 'Uploaded'
  reason: string
  connected: boolean
  remaining: number
  maxPerDay: number
  audited: boolean
  canUpload: boolean
  videoId: string | null
  url: string | null
  studioUrl: string | null
  privacy: YouTubePrivacy | null
  scheduledAt: string | null
  uploadedAt: string | null
  checkedAt: string | null
  uploadedByName: string | null
  lastError: string | null
  byHand: boolean
  thumbnailSet: boolean
  playlistTitle: string | null
  account: string | null
}

export type YouTubePlaylist = { id: string; title: string; videos: number; privacy: string | null }
export type YouTubePlaylists = { playlists: YouTubePlaylist[]; selectedId: string | null; selectedTitle: string | null; canManage: boolean }

export type PackSummary = {
  id: string
  topicId: string
  topicTitle: string
  status: PackStatus
  createdAt: string
  updatedAt: string
  claims: number
  unsupported: number
  writtenBy: string
  publishedUrl: string | null
}

export type PackList = { packs: PackSummary[]; canEdit: boolean }
export type PackAction = { message: string; pack: Pack }
export type DraftInput = { title?: string; body?: string; comment?: string; tags?: string[]; lines?: string[] }

export type ContentSettings = { linkPlacement: 'Body' | 'FirstComment'; allowEmoji: boolean; canEdit: boolean }

export type ChannelState = {
  channel: string
  connected: boolean
  accountName: string | null
  expiresAt: string | null
  expiresSoon: boolean
  expired: boolean
  connectedAt: string | null
  canConnect: boolean
  reason: string | null
}
export type ChannelList = {
  channels: ChannelState[]
  canManage: boolean
  youTube?: { audited: boolean; maxUploadsPerDay: number; refreshTokenDays: number }
}

// Day 6: avatar renders and the presenter

export type RenderStatus = 'Queued' | 'Rendering' | 'Ready' | 'Failed'
export type RenderAsset = { part: 'hook' | 'body' | 'close'; kind: 'voice' | 'timing' | 'face'; url: string; durationSeconds: number; bytes: number }
export type RenderCost = { item: string; units: number; unit: string; credits: number; estimatedUsd: number }
export type RenderInfo = {
  id: string
  status: RenderStatus
  step: string
  engine: 'VoiceOnly' | 'Lipsync'
  voiceId: string
  baseClip: string | null
  draftVersion: number
  error: string | null
  createdAt: string
  startedAt: string | null
  finishedAt: string | null
  measuredCredits: number | null
  estimatedCredits: number
  estimatedUsd: number
  assets: RenderAsset[]
  costs: RenderCost[]
}
export type Composition = {
  id: string
  renderId: string
  status: RenderStatus
  step: string
  error: string | null
  url: string | null
  thumbnailUrl: string | null
  durationSeconds: number
  bytes: number
  music: string | null
  draftVersion: number
  encodeSeconds: number | null
  createdAt: string
  finishedAt: string | null
}
export type RenderList = {
  renders: RenderInfo[]; canRender: boolean; problem: string | null; engine: string; totalCredits: number; totalUsd: number
  compositions: Composition[]; canCompose: boolean
}

export type Presenter = {
  voiceId: string
  avatarEngine: 'VoiceOnly' | 'Lipsync'
  baseClips: string[]
  pronunciations: string[]
  availableClips: string[]
  canEdit: boolean
  problem: string | null
  fictional: boolean
  shortLanguage: 'en' | 'hi' | 'kn'
  accentColor: string
  endTitle: string
  endSubtitle: string
  youTubeHandle: string
  instagramHandle: string
}

// Day 8: Studio review

export type VideoApproval = {
  state: 'Approved' | 'Pending' | 'Blocked'
  decision: 'Publish' | 'ReadyOnly' | 'Blocked'
  reason: string
  approvedAt: string | null
  approvedByName: string | null
  approvedVia: string | null
  compositionId: string | null
  latestCompositionId: string | null
}
export type DraftVersion = {
  version: number; isCurrent: boolean; title: string; body: string; comment: string; tags: string[]; lines: string[]
  createdAt: string; createdByName: string; origin: string
}
export type RenderEstimate = { characters: number; faceSeconds: number; credits: number; usd: number; engine: string; scriptVersion: number }

// Day 11: the employee layer

export type EchoKpis = { days: number; published: Record<string, number>; packs: number; readyUntouched: number; medianApprovalMinutes: number | null; usdPerStory: number | null }

export type EchoSettings = { standupEnabled: boolean; standupAt: string; reportEnabled: boolean; reportEmail: string; autoPostTopics: string[]; topicsEmailEnabled: boolean }

export type EchoProfile = {
  permissionLevel: 'L1' | 'L2' | 'L3'
  kind: 'Fictional' | 'Real'
  reportsTo: string
  timezone: string
  pausedAt: string | null
  heldPosts: number
  workingSince: string | null
  channels: { channel: string; account: string }[]
  settings: EchoSettings | null
  canManage: boolean
  telegramReady: boolean
  emailReady: boolean
  kpis: EchoKpis
}

export type EchoMessage = { message: string; echo: EchoProfile }

export type Standup = { day: string; yesterday: string; today: string; next: string[]; waiting: { text: string; link: string }[]; paused: string | null }

export type ShiftLog = { date: string; entries: { at: string; who: string; text: string; packId: string | null; problem: boolean }[] }

export type Timesheet = {
  week: string
  lines: { task: string; title: string; packId: string | null; startedAt: string; finishedAt: string; minutes: number; succeeded: boolean; aiCalls: number; credits: number; usd: number }[]
  totals: { task: string; count: number; minutes: number; credits: number; usd: number }[]
  minutes: number
  credits: number
  usd: number
  publishedStories: number
  usdPerStory: number | null
}

// Day 12: metrics and learning

export type PostNumbers = {
  id: string; packId: string | null; title: string; channel: string; url: string | null; liveAt: string
  views: number | null; reach: number | null; likes: number | null; comments: number | null; shares: number | null; saves: number | null
  engagement: number | null; readAt: string | null; byHand: boolean
}
export type DayViews = { day: string; views: number }
export type ChannelNumbers = {
  channel: string; posts: number; measured: number; views: number; likes: number | null; comments: number | null; engagement: number | null
  followers: number | null; followerChange: number | null; trend: DayViews[]
}
export type WeightReview = { at: string; before: number[]; after: number[]; stories: number; reason: string }
export type Metrics = {
  overview: { days: number; channels: ChannelNumbers[]; posts: PostNumbers[]; views: number; usd: number; usdPerThousandViews: number | null }
  lastReadAt: string | null
  notes: string[]
  learning: { enabled: boolean; factors: string[]; weights: number[]; ownerWeights: number[] | null; stories: number; needed: number; reviews: WeightReview[] }
  canManage: boolean
  timezone: string
}
export type MetricsMessage = { message: string; metrics: Metrics }

// Day 12 Part B: activity, outside services and LinkedIn's pasted numbers

export type ActivityEntry = { id: number; actor: string; action: string; details: string; requestId: string | null; createdAt: string; text: string | null }
export type ServiceHealth = { provider: string; state: 'Working' | 'Problem' | 'Down' | 'Unused'; lastOkAt: string | null; lastProblemAt: string | null; lastProblem: string | null; pausedUntil: string | null }
export type ServiceCall = {
  id: number; at: string; provider: string; method: string; target: string; status: number | null; milliseconds: number; attempts: number; error: string | null; requestId: string | null
}
export type PasteResult = { numbers: { views: number | null; likes: number | null; comments: number | null; shares: number | null }; warning: string | null }

// Day 13: the owner's own videos
export type UploadChannel = {
  channel: 'youtube' | 'instagram'
  state: 'Off' | 'NotReady' | 'Ready' | 'Scheduled' | 'Publishing' | 'Published' | 'Failed'
  account: string | null
  problems: string[]
  note: string | null
  url: string | null
  studioUrl: string | null
  at: string | null
  publicAt: string | null
  privacy: YouTubePrivacy | null
  scheduleId: string | null
  thumbnail: 'Waiting' | 'Set' | 'NotSet' | null
}
export type UploadFields = {
  title: string; description: string; tags: string[]; playlistId: string | null; playlistTitle: string | null; categoryId: string
  madeForKids: boolean; privacy: YouTubePrivacy; aiContent: boolean | null; toYouTube: boolean; toInstagram: boolean
  caption: string; shareToFeed: boolean; pinnedComment: string
}
export type Upload = UploadFields & {
  id: string; fileName: string; ready: boolean; bytes: number; durationSeconds: number; width: number; height: number; isShort: boolean
  videoUrl: string | null; thumbnailUrl: string | null; createdAt: string; approvedAt: string | null; canEdit: boolean
  channels: UploadChannel[]; hints: string[]
}
export type UploadList = { uploads: Upload[]; canEdit: boolean; canApprove: boolean; notHere: string | null; maxBytes: number; categories: { id: string; name: string }[] }
export type UploadAction = { message: string; upload: Upload | null; uploadUrl: string | null; contentType: string | null; warning: string | null }
export type UploadTexts = { title: string | null; description: string | null; tags: string[] | null; pinnedComment: string | null; caption: string | null; playlist: string | null }
