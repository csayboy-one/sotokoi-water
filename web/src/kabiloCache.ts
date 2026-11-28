import type { Kabilo } from './api/types'

// The Kabilo list is kept for the session; cleared at login and logout so one person never sees another's list.
export const kabiloCache: { current: Promise<Kabilo[]> | null } = { current: null }
