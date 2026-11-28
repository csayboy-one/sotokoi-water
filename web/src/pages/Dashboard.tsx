import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { Dashboard as DashboardData, PeriodRow, ResetRequest } from '../api/types'
import { useAuth } from '../auth'
import { KabiloChips, Layout, Loading, Notice, useKabilos, useLoad } from '../components'
import { money, monthName, thisPeriod } from '../format'
import { onQueueChange, queued } from '../offline'
import { MyCollectionsPanel } from './MyCollections'

export function Dashboard() {
  const { session } = useAuth()
  const [kabilo, setKabilo] = useState<string | null>(null)
  const periods = useLoad(() => api<PeriodRow[]>('/periods'), [])
  const open = periods.data?.find((p) => !p.closedAt)
  const period = open?.period ?? periods.data?.[0]?.period ?? thisPeriod()
  const dash = useLoad(
    () => api<DashboardData>(`/reports/dashboard?period=${period}${kabilo ? `&kabilo=${kabilo}` : ''}`),
    [period, kabilo])

  const [waiting, setWaiting] = useState(0)
  useEffect(() => {
    const update = () => void queued().then((q) => setWaiting(q.length))
    update()
    return onQueueChange(update)
  }, [])

  const resets = useLoad(
    () => session?.role === 'admin' ? api<ResetRequest[]>('/users/reset-requests') : Promise.resolve([] as ResetRequest[]),
    [session?.role])
  const d = dash.data
  const myKabilos = useKabilos()
  const isAdmin = session?.role === 'admin'
  const readPct = d && d.metersRead + d.metersRemaining > 0
    ? Math.round((d.metersRead / (d.metersRead + d.metersRemaining)) * 100) : 0

  return (
    <Layout sub={`Hello, ${session?.fullName}`} title={monthName(period)}
      right={<span className="small" style={{ color: '#CFE3F0' }}>{open ? 'Billing month open' : 'No month open'}</span>}>
      <div className="stack">
        <KabiloChips value={kabilo} onChange={setKabilo} />
        {resets.data && resets.data.length > 0 && (
          <Link to="/admin" className="alert-link">
            <strong style={{ fontSize: 17 }}>{resets.data.length} password reset request{resets.data.length > 1 ? 's' : ''} waiting</strong>
            <span style={{ marginLeft: 'auto' }}>Open</span>
          </Link>
        )}
        {waiting > 0 && <Notice kind="warn">{waiting} reading{waiting > 1 ? 's' : ''} waiting to send. They go automatically when there is signal.</Notice>}
        <Notice>{dash.error}</Notice>
        {!isAdmin && myKabilos.data?.length === 0 && (
          <Notice kind="warn">No Kabilo has been assigned to you yet, so there is nothing to show. Ask the administrator to assign your Kabilo.</Notice>
        )}
        {!isAdmin && <MyCollectionsPanel period={period} compact />}
        {!d && !dash.error && <Loading />}
        {d && (isAdmin || (myKabilos.data?.length ?? 0) > 0) && (
          <div className="stack">
            {d.dueForDisconnection > 0 && (
              <Link to="/disconnections" className="alert-link">
                <strong style={{ fontSize: 17 }}>{d.dueForDisconnection} due for disconnection</strong>
                <span style={{ marginLeft: 'auto' }}>View list</span>
              </Link>
            )}
            <section className="card stack" aria-label="Meter reading">
              <div className="row between">
                <h2>Meters read</h2>
                <span><span className="big-number">{d.metersRead}</span> <span className="muted">of {d.metersRead + d.metersRemaining}</span></span>
              </div>
              <div className="progress" aria-hidden="true"><span style={{ width: `${readPct}%` }} /></div>
              <div className="row between muted"><span>{d.metersRemaining} remaining</span><span>{d.totalUnits.toLocaleString()} units</span></div>
              {open && session?.role !== 'viewer' && <Link to="/read" className="btn full">Continue meter reading</Link>}
            </section>
            {isAdmin && <section className="grid-3" aria-label="Money this month">
              <div className="card stat"><span className="label">Billed</span><span className="big-number">{money(d.billed)}</span></div>
              <div className="card stat"><span className="label">Collected</span><span className="big-number" style={{ color: 'var(--ok)' }}>{money(d.collected)}</span></div>
              <div className="card stat"><span className="label">Outstanding</span><span className="big-number" style={{ color: 'var(--late)' }}>{money(d.outstanding)}</span></div>
            </section>}
            {isAdmin && <section className="card" aria-label="Households">
              <table className="data"><tbody>
                <tr><td>Taps registered</td><td style={{ textAlign: 'right' }}><strong>{d.tapsRegistered}</strong></td></tr>
                <tr><td>Bills paid this month</td><td style={{ textAlign: 'right' }}><strong>{d.householdsPaid}</strong></td></tr>
                <tr><td>Households owing</td><td style={{ textAlign: 'right' }}><strong>{d.householdsOwing}</strong></td></tr>
                <tr><td>Currently disconnected</td><td style={{ textAlign: 'right' }}><strong>{d.disconnected}</strong></td></tr>
                <tr><td>Reconnected this month</td><td style={{ textAlign: 'right' }}><strong>{d.reconnectedThisMonth}</strong></td></tr>
                <tr><td>Reconnection fees collected</td><td style={{ textAlign: 'right' }}><strong>{money(d.reconnectionFeesCollected)}</strong></td></tr>
              </tbody></table>
            </section>}
          </div>
        )}
      </div>
    </Layout>
  )
}
