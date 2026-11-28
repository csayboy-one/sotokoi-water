import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api, download } from '../api/client'
import { useAuth } from '../auth'
import type { MyCollections, PeriodRow } from '../api/types'
import { Field, Layout, Loading, Notice, useLoad } from '../components'
import { methodName, money, monthName, thisPeriod } from '../format'

/** A member's own collections for a month: total, count, by payment method, and their receipts. */
export function MyCollectionsPanel({ period, compact = false }: { period: string; compact?: boolean }) {
  const mine = useLoad(() => api<MyCollections>(`/reports/my-collections?period=${period}`), [period])
  const d = mine.data
  return (
    <section className="card stack" aria-label="My collections">
      <div className="row between">
        <h2>My collections</h2>
        <span className="muted">{monthName(period)}</span>
      </div>
      <Notice>{mine.error}</Notice>
      {!d && !mine.error && <Loading />}
      {d && (
        <>
          <div className="row between">
            <span><span className="big-number" style={{ color: 'var(--ok)' }}>{money(d.total)}</span></span>
            <span className="muted">{d.count} receipt{d.count === 1 ? '' : 's'}</span>
          </div>
          {d.byMethod.length > 0 && (
            <table className="data"><tbody>
              {d.byMethod.map((m) => (
                <tr key={m.method}><td>{methodName[m.method] ?? m.method} ({m.count})</td>
                  <td style={{ textAlign: 'right' }}><strong>{money(m.amount)}</strong></td></tr>))}
            </tbody></table>
          )}
          {d.lines.length === 0 && <p className="muted">You have not collected any payments this month.</p>}
          {!compact && d.lines.length > 0 && (
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th>Receipt</th><th>Date</th><th>Household</th><th>Tap</th><th style={{ textAlign: 'right' }}>Amount</th></tr></thead>
                <tbody>{d.lines.map((l) => (
                  <tr key={l.receiptNo} style={l.reversed || l.isReversal ? { opacity: 0.6 } : undefined}>
                    <td>{String(l.receiptNo).padStart(5, '0')}</td>
                    <td>{new Date(l.paidOn).toLocaleDateString()}</td>
                    <td>{l.householdName}<div className="muted small">{l.compoundName}</div></td>
                    <td><Link to={`/taps/${l.tapId}`}>{l.tapId}</Link></td>
                    <td style={{ textAlign: 'right' }}>{money(l.amount)}{l.reversed ? ' (reversed)' : l.isReversal ? ' (reversal)' : ''}</td>
                  </tr>))}
                </tbody>
              </table>
            </div>
          )}
          {compact && d.lines.length > 0 && <Link to="/reports" className="btn secondary full">See my receipts</Link>}
        </>
      )}
    </section>
  )
}

/** The Reports page for committee members who are not administrators. */
export function MyCollectionsPage() {
  const periods = useLoad(() => api<PeriodRow[]>('/periods'), [])
  const [chosen, setChosen] = useState<string | null>(null)
  const period = chosen ?? periods.data?.[0]?.period ?? thisPeriod()
  const { session } = useAuth()
  const [err, setErr] = useState<string | null>(null)
  const today = useLoad(() => api<MyCollections>(`/reports/my-collections?period=${thisPeriod()}`), [])
  const todayKey = new Date().toISOString().slice(0, 10)
  const todayLines = (today.data?.lines ?? []).filter((l) => l.paidOn.slice(0, 10) === todayKey && !l.reversed && !l.isReversal)
  const todayTotal = todayLines.reduce((s, l) => s + l.amount, 0)
  async function csv() {
    setErr(null)
    try { await download(`/reports/my-collections.csv?period=${period}`, `My-collections-${period}.csv`) }
    catch (e) { setErr((e as Error).message) }
  }
  return (
    <Layout sub="Your receipts only" title="My collections">
      <div className="stack" style={{ maxWidth: 760 }}>
        <Field label="Month">
          <select value={period} onChange={(e) => setChosen(e.target.value)}>
            {periods.data?.map((p) => <option key={p.period} value={p.period}>{monthName(p.period)}{p.closedAt ? '' : ' (open)'}</option>)}
          </select>
        </Field>
        <section className="card row between" aria-label="Today">
          <span><strong>Collected today</strong><div className="muted small">{todayLines.length} receipt{todayLines.length === 1 ? '' : 's'}</div></span>
          <span className="big-number" style={{ color: 'var(--ok)' }}>{money(todayTotal)}</span>
        </section>
        <MyCollectionsPanel period={period} />
        <Link to="/taps?status=owing" className="btn secondary full">Households still owing in my Kabilos</Link>
        {session?.canDownloadCollections && <button className="btn secondary full" onClick={csv}>Download my collections (read-only copy)</button>}
        <Notice>{err}</Notice>
        {session?.canViewReports
          ? <Link to="/reports/all" className="btn secondary full">Community reports (view only)</Link>
          : <p className="muted small">Community reports are for the administrator. Ask the administrator if you need access.</p>}
      </div>
    </Layout>
  )
}
