import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { api, post, sessionKey } from './api/client'
import { kabiloCache } from './kabiloCache'
import type { Session } from './api/types'

// Keeps the logged-in user (and their token) for the whole app.

interface AuthValue {
  session: Session | null
  login: (phone: string, memberId: string, password: string) => Promise<Session>
  createFirstAdmin: (fullName: string, phone: string, password: string, email: string) => Promise<Session>
  logout: () => void
  passwordChanged: () => void
}

const IDLE_MS = 20 * 60 * 1000
const AuthContext = createContext<AuthValue | null>(null)

function load(): Session | null {
  try {
    const raw = localStorage.getItem(sessionKey)
    return raw ? (JSON.parse(raw) as Session) : null
  } catch {
    return null
  }
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(load)

  const save = (s: Session | null) => {
    kabiloCache.current = null
    if (s) localStorage.setItem(sessionKey, JSON.stringify(s))
    else localStorage.removeItem(sessionKey)
    setSession(s)
  }

  // Pick up privileges the administrator changed since this person logged in
  useEffect(() => {
    if (!session) return
    api<Pick<Session, 'role' | 'canDisconnect' | 'canViewReports' | 'canDownloadCollections'>>('/auth/me')
      .then((m) => {
        if (m.canViewReports !== session.canViewReports || m.canDownloadCollections !== session.canDownloadCollections || m.canDisconnect !== session.canDisconnect)
          save({ ...session, canViewReports: m.canViewReports, canDownloadCollections: m.canDownloadCollections, canDisconnect: m.canDisconnect })
      }).catch(() => undefined)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [session?.userId])

  // Logs out by itself after 20 minutes without a tap, click or key press (a phone left on a table).
  const signedIn = session !== null
  useEffect(() => {
    if (!signedIn) return
    const out = () => { localStorage.removeItem(sessionKey); window.location.href = '/login' }
    let timer = window.setTimeout(out, IDLE_MS)
    const reset = () => { window.clearTimeout(timer); timer = window.setTimeout(out, IDLE_MS) }
    const events = ['pointerdown', 'keydown', 'scroll', 'touchstart']
    events.forEach((e) => window.addEventListener(e, reset, { passive: true }))
    return () => { window.clearTimeout(timer); events.forEach((e) => window.removeEventListener(e, reset)) }
  }, [signedIn])

  const value: AuthValue = {
    session,
    async login(phone, memberId, password) {
      const s = await post<Session>('/auth/login', { phone, memberId, password })
      save(s)
      return s
    },
    async createFirstAdmin(fullName, phone, password, email) {
      const s = await post<Session>('/setup/first-admin', { fullName, phone, password, email })
      save(s)
      return s
    },
    logout: () => save(null),
    passwordChanged: () => session && save({ ...session, mustChangePassword: false })
  }
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

export function useAuth() {
  const ctx = useContext(AuthContext)
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider')
  return ctx
}
