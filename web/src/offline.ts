import { get, set } from 'idb-keyval'
import { ApiError, post } from './api/client'

// Readings typed with no signal wait here (in the phone's browser storage)
// and are sent to the central database as soon as the phone is back online.

export interface QueuedReading {
  id: string
  tapId: string
  period: string
  currentReading: number
  note?: string
  householdName: string
  savedAt: string
  error?: string        // set if the API refused it, so the member can fix it
}

const KEY = 'sotokoi.readingQueue'
const listeners = new Set<() => void>()

export async function queued(): Promise<QueuedReading[]> {
  return (await get<QueuedReading[]>(KEY)) ?? []
}

async function write(items: QueuedReading[]) {
  await set(KEY, items)
  listeners.forEach((l) => l())
}

export async function enqueue(item: Omit<QueuedReading, 'id' | 'savedAt'>) {
  const items = await queued()
  items.push({ ...item, id: crypto.randomUUID(), savedAt: new Date().toISOString() })
  await write(items)
}

export async function remove(id: string) {
  await write((await queued()).filter((q) => q.id !== id))
}

let sending = false

/** Tries to send every waiting reading, oldest first. */
export async function flush() {
  if (sending || !navigator.onLine) return
  sending = true
  try {
    const items = await queued()
    const keep: QueuedReading[] = []
    for (const q of items) {
      try {
        await post('/readings', { tapId: q.tapId, period: q.period, currentReading: q.currentReading, note: q.note })
      } catch (e) {
        if (e instanceof ApiError && e.status === 0) { keep.push(q); continue }   // still offline
        keep.push({ ...q, error: (e as Error).message })                          // refused: show it
      }
    }
    await write(keep)
  } finally {
    sending = false
  }
}

export function onQueueChange(listener: () => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

// Send automatically when the connection returns and when the app starts.
window.addEventListener('online', () => { void flush() })
void flush()
