import type { Upload, UploadFields, UploadTexts, YouTubePlaylists } from './types'

export type Picked = { videos: File[]; image: File | null; text: File | null }

const ext = (f: File) => f.name.toLowerCase().split('.').pop() ?? ''

/** Sorts what was dropped or chosen: the videos, the best picture for the thumbnail, and the project's text file. */
export function sortFiles(files: File[]): Picked {
  const images = files.filter(f => ['jpg', 'jpeg', 'png', 'webp'].includes(ext(f)))
  const rank = (f: File) => (/clean/i.test(f.name) ? 3 : /thumb/i.test(f.name) ? 0 : /cover/i.test(f.name) ? 1 : 2)
  const texts = files.filter(f => ['md', 'txt'].includes(ext(f)))
  return {
    videos: files.filter(f => ['mp4', 'mov', 'm4v'].includes(ext(f))),
    image: [...images].sort((a, b) => rank(a) - rank(b))[0] ?? null,
    text: texts.find(f => /pack|upload/i.test(f.name)) ?? texts[0] ?? null,
  }
}

const WORKING = /(_reel|_16x9|_1x1|video_only|preview|lipsync|[-_]base|^seg\d|[-_]raw)/i

/** A project folder also holds working clips: the finished video is the one its text file names, or else the largest that isn't one of those. */
export async function fromFolder(files: File[]): Promise<File[]> {
  const { videos, image, text } = sortFiles(files)
  const words = text ? await text.text() : ''
  const finished = videos.filter(f => !WORKING.test(f.name))
  const video = finished.find(f => words.includes(f.name)) ?? [...(finished.length > 0 ? finished : videos)].sort((a, b) => b.size - a.size)[0]
  const picture = image && /thumb|cover/i.test(image.name) ? image : null
  return [video, picture, text].filter(f => f != null)
}

const readEntry = (e: FileSystemEntry) => new Promise<File>((done, fail) => (e as FileSystemFileEntry).file(done, fail))
async function filesIn(folder: FileSystemDirectoryEntry): Promise<File[]> {
  const reader = folder.createReader()
  const all: FileSystemEntry[] = []
  for (;;) {   // the browser hands out a long list in parts
    const part = await new Promise<FileSystemEntry[]>((done, fail) => reader.readEntries(done, fail))
    if (part.length === 0) break
    all.push(...part)
  }
  return Promise.all(all.filter(e => e.isFile).map(readEntry))
}

/** What was dropped, as groups of files that belong together: one per folder, and the loose files. */
export async function droppedGroups(data: DataTransfer): Promise<File[][]> {
  const loose = [...data.files]
  const folders = [...data.items].map(i => i.webkitGetAsEntry?.()).filter(e => e?.isDirectory) as FileSystemDirectoryEntry[]   // before the first await: the list is emptied after the drop
  if (folders.length === 0) return [loose]
  const names = new Set(folders.map(f => f.name))
  const rest = loose.filter(f => !names.has(f.name))
  const groups = await Promise.all(folders.map(async f => fromFolder(await filesIn(f))))
  return rest.length > 0 ? [...groups, rest] : groups
}

/** Sends a file straight to storage with a signed address, reporting 0–1. */
export function putFile(url: string, body: Blob, contentType: string, onProgress?: (part: number) => void): Promise<void> {
  return new Promise((resolve, reject) => {
    const x = new XMLHttpRequest()
    x.open('PUT', url)
    x.setRequestHeader('Content-Type', contentType)
    x.upload.onprogress = e => { if (e.lengthComputable) onProgress?.(e.loaded / e.total) }
    x.onload = () => (x.status >= 200 && x.status < 300 ? resolve() : reject(new Error(`Storage refused the file (${x.status}). Remove the card and add the video again.`)))
    x.onerror = () => reject(new Error('The file could not be sent. Check your connection; if it keeps happening, check the upload (CORS) rule of the storage bucket.'))
    x.send(body)
  })
}

const MAX_JPEG = 2 * 1024 * 1024

/** YouTube and Instagram both take a JPEG under 2 MB, so every picture becomes one. */
export async function toJpeg(file: File): Promise<Blob> {
  const picture = await createImageBitmap(file).catch(() => { throw new Error('That picture could not be read. Use a JPG or PNG.') })
  const scale = Math.min(1, 1920 / Math.max(picture.width, picture.height))
  const canvas = document.createElement('canvas')
  canvas.width = Math.round(picture.width * scale)
  canvas.height = Math.round(picture.height * scale)
  const g = canvas.getContext('2d')!
  g.fillStyle = '#fff'
  g.fillRect(0, 0, canvas.width, canvas.height)
  g.drawImage(picture, 0, 0, canvas.width, canvas.height)
  for (const quality of [0.92, 0.85, 0.75, 0.6]) {
    const blob = await new Promise<Blob | null>(done => canvas.toBlob(done, 'image/jpeg', quality))
    if (blob && blob.size <= MAX_JPEG) return blob
  }
  throw new Error('That picture could not be made smaller than 2 MB.')
}

export const LIMITS = { title: 100, caption: 2200, pinnedComment: 500 }

export const fieldsOf = (u: Upload): UploadFields => ({
  title: u.title, description: u.description, tags: u.tags, playlistId: u.playlistId, playlistTitle: u.playlistTitle, categoryId: u.categoryId,
  madeForKids: u.madeForKids, privacy: u.privacy, aiContent: u.aiContent, toYouTube: u.toYouTube, toInstagram: u.toInstagram,
  caption: u.caption, shareToFeed: u.shareToFeed, pinnedComment: u.pinnedComment,
})

/** Puts what the text file says into the card's fields. Text over a channel's limit is shortened, and the notes say so. */
const plain = (s: string) => s.toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim()

/** The channel's playlist that a text file names: "🐀 Plans That Backfired (why it fits)" is the playlist "🐀 Plans That Backfired". */
export function playlistNamed<T extends { title: string }>(name: string, lists: T[]): T | undefined {
  const n = `${plain(name)} `
  return lists.filter(p => plain(p.title) && n.startsWith(`${plain(p.title)} `)).sort((a, b) => b.title.length - a.title.length)[0]
}

export function withTexts(f: UploadFields, t: UploadTexts, playlists: YouTubePlaylists['playlists'] | null): { fields: UploadFields; notes: string[] } {
  const notes: string[] = []
  const fit = (value: string | null, now: string, max: number, name: string) => {
    if (!value) return now
    if (value.length <= max) return value
    notes.push(`The ${name} was longer than ${max} characters and is shortened: check it.`)
    return value.slice(0, max).trimEnd()
  }
  const fields = {
    ...f,
    title: fit(t.title, f.title, LIMITS.title, 'title'),
    description: t.description ?? f.description,
    tags: t.tags ?? f.tags,
    caption: fit(t.caption, f.caption, LIMITS.caption, 'caption'),
    pinnedComment: fit(t.pinnedComment, f.pinnedComment, LIMITS.pinnedComment, 'pinned comment'),
  }
  if (t.playlist && playlists) {
    // A new card starts with the last video's playlist; the text file knows better.
    const list = playlistNamed(t.playlist, playlists)
    fields.playlistId = list?.id ?? null
    fields.playlistTitle = list?.title ?? null
    if (!list) notes.push(`Your channel has no playlist called “${t.playlist}”: choose one on the card.`)
  }
  const missing = [!t.title && 'title', !t.description && 'description', !t.caption && 'Instagram caption'].filter(Boolean)
  if (missing.length > 0) notes.push(`Not found in the text file: ${missing.join(', ')}.`)
  return { fields, notes }
}
