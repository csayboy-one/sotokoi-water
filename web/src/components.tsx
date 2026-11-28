import { kabiloCache } from './kabiloCache'
import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { Link, NavLink, useNavigate } from 'react-router-dom'
import { api } from './api/client'
import type { Kabilo, Status } from './api/types'
import { useAuth } from './auth'
import { statusName } from './format'

// ---------- Data loading ----------

/** Loads data once (and again when `deps` change). Returns { data, error, loading, reload }. */
export function useLoad<T>(load: () => Promise<T>, deps: unknown[] = []) {
  const [data, setData] = useState<T | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const run = useCallback(load, deps)
  const reload = useCallback(() => {
    setLoading(true)
    setError(null)
    run().then(setData).catch((e: Error) => setError(e.message)).finally(() => setLoading(false))
  }, [run])
  useEffect(reload, [reload])
  return { data, error, loading, reload }
}

export function useKabilos() {
  return useLoad(() => (kabiloCache.current ??= api<Kabilo[]>('/kabilos')), [])
}

// ---------- Layout ----------

const icons: Record<string, ReactNode> = {
  home: <><path d="M3 11l9-7 9 7" /><path d="M5 10v10h14V10" /></>,
  taps: <><circle cx="11" cy="11" r="7" /><path d="M20 20l-4-4" /></>,
  read: <><circle cx="12" cy="13" r="8" /><path d="M12 13l4-4" /><path d="M9 3h6" /></>,
  alerts: <><path d="M12 3l10 18H2z" /><path d="M12 10v5M12 18v.5" /></>,
  more: <><circle cx="5" cy="12" r="1.5" /><circle cx="12" cy="12" r="1.5" /><circle cx="19" cy="12" r="1.5" /></>,
  register: <><circle cx="12" cy="12" r="9" /><path d="M12 8v8M8 12h8" /></>,
  reports: <><path d="M4 20V10M10 20V4M16 20v-7M22 20H2" /></>,
  trash: <><path d="M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3" /></>,
  admin: <><circle cx="12" cy="12" r="3" /><path d="M12 2v3M12 19v3M4.2 4.2l2.1 2.1M17.7 17.7l2.1 2.1M2 12h3M19 12h3M4.2 19.8l2.1-2.1M17.7 6.3l2.1-2.1" /></>
}

function Icon({ name }: { name: string }) {
  return (
    <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round"
      strokeLinejoin="round" aria-hidden="true">{icons[name]}</svg>
  )
}

export function Layout({ title, sub, back, right, children }: {
  title: ReactNode; sub?: ReactNode; back?: string; right?: ReactNode; children: ReactNode
}) {
  const { session, logout } = useAuth()
  const navigate = useNavigate()
  const isAdmin = session?.role === 'admin'
  return (
    <div className="shell">
      <nav className="nav" aria-label="Main">
        <span className="brand">Sotokoi Water Collection App</span>
        <NavLink to="/" end><Icon name="home" />Home</NavLink>
        <NavLink to="/taps"><Icon name="taps" />Taps</NavLink>
        {session?.role !== 'viewer' && <NavLink to="/read"><Icon name="read" />Read meters</NavLink>}
        <NavLink to="/disconnections"><Icon name="alerts" />Alerts</NavLink>
        <NavLink to="/more" className="more-link"><Icon name="more" />More</NavLink>
        {isAdmin && <NavLink to="/register" className="wide-only"><Icon name="register" />Register</NavLink>}
        <NavLink to="/reports" className="wide-only"><Icon name="reports" />{isAdmin ? 'Reports' : 'My collections'}</NavLink>
        {isAdmin && <NavLink to="/deleted" className="wide-only"><Icon name="trash" />Deleted</NavLink>}
        {isAdmin && <NavLink to="/admin" className="wide-only"><Icon name="admin" />Admin</NavLink>}
      </nav>
      <div className="page">
        <header className="topbar">
          <div className="topbar-row">
            <div className="row" style={{ minWidth: 0 }}>
              {back && <Link to={back} className="btn secondary" aria-label="Back"
                style={{ minHeight: 44, width: 44, padding: 0, background: '#13486B', border: 'none', color: '#fff' }}>‹</Link>}
              <div style={{ minWidth: 0 }}>
                {sub && <div className="sub">{sub}</div>}
                <h1>{title}</h1>
              </div>
            </div>
            <div className="row" style={{ flexShrink: 0 }}>
              {right}
              <button type="button" className="topbar-logout" onClick={() => { logout(); navigate('/login') }}>Log out</button>
            </div>
          </div>
        </header>
        <main className="content">{children}</main>
      </div>
    </div>
  )
}

// ---------- Small pieces ----------

export const StatusChip = ({ status }: { status: Status }) =>
  <span className={`status ${status}`}>{statusName[status] ?? status}</span>

export const Notice = ({ kind = 'error', children }: { kind?: 'error' | 'warn' | 'ok'; children: ReactNode }) =>
  children ? <div className={`notice ${kind}`} role={kind === 'error' ? 'alert' : 'status'}>{children}</div> : null

export const Loading = () => <p className="muted">Loading…</p>

/** Kabilo filter: "All Sotokoi" plus one button per Kabilo. value = null means all. */
export function KabiloChips({ value, onChange, onDark = false }: {
  value: string | null; onChange: (k: string | null) => void; onDark?: boolean
}) {
  const { data } = useKabilos()
  const options: (string | null)[] = [null, ...(data ?? []).map((k) => k.name)]
  return (
    <div className="chips" role="group" aria-label="Kabilo" style={onDark ? { marginTop: 12 } : undefined}>
      {options.map((k) => (
        <button key={k ?? 'all'} type="button" className="chip-btn" aria-pressed={value === k}
          onClick={() => onChange(k)}>{k ?? 'All Sotokoi'}</button>
      ))}
    </div>
  )
}

/** A bottom sheet (phone) or centred box (laptop) asking the member to confirm. */
export function Sheet({ title, children, onClose }: { title: string; children: ReactNode; onClose: () => void }) {
  useEffect(() => {
    const key = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    window.addEventListener('keydown', key)
    return () => window.removeEventListener('keydown', key)
  }, [onClose])
  return (
    <div className="sheet-backdrop" onClick={onClose}>
      <div className="sheet stack" role="dialog" aria-modal="true" aria-label={title} onClick={(e) => e.stopPropagation()}>
        <h2>{title}</h2>
        {children}
      </div>
    </div>
  )
}

export function Field({ label, children }: { label: string; children: ReactNode }) {
  return <label className="field">{label}{children}</label>
}
