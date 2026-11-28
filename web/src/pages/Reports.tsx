import { useState } from 'react'
import { Link, Navigate } from 'react-router-dom'
import { api, download } from '../api/client'
import type { Dashboard, PeriodRow, TapRow } from '../api/types'
import { useAuth } from '../auth'
import { Field, KabiloChips, Layout, Loading, Notice, useLoad } from '../components'
import { MyCollectionsPage } from './MyCollections'
import { methodName, money, monthName } from '../format'

interface PaymentLine {
  kabilo: string; receiptNo: number; paidOn: string; tapId: string; householdName: string
  paymentType: string; method: string; amount: number; receivedBy: string
}

/** Administrators see the full reports; every other member sees only their own collections. */
export function Reports() {
  const { session } = useAuth()
  return session?.role === 'admin' ? <AdminReports /> : <MyCollectionsPage />
}

/** Community reports for a member the administrator allowed: view only, only their own Kabilos. */
export function SharedReports() {
  const { session } = useAuth()
  if (session?.role === 'admin') return <Navigate to="/reports" replace />
  if (!session?.canViewReports) return <Navigate to="/reports" replace />
  return <AdminReports viewOnly />
}

function AdminReports({ viewOnly = false }: { viewOnly?: boolean }) {
  const periods = useLoad(() => api<PeriodRow[]>('/periods'), [])
  const [chosen, setChosen] = useState<string | null>(null)
  const period = chosen ?? periods.data?.[0]?.period ?? null
  const [kabilo, setKabilo] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const byKabilo = useLoad(() => period ? api<Dashboard[]>(`/reports/kabilos?period=${period}`) : Promise.resolve([]), [period])
  const payments = useLoad(() => period ? api<PaymentLine[]>(`/reports/payments?period=${period}`) : Promise.resolve([]), [period])
  const outstanding = useLoad(() => api<TapRow[]>(`/reports/outstanding${kabilo ? `?kabilo=${kabilo}` : ''}`), [kabilo])

  async function downloadPdf() {
    if (!period) return
    setBusy(true); setError(null)
    try { await download(`/reports/payments.pdf?period=${period}`, `Sotokoi-payments-${period}.pdf`) }
    catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  const shownPayments = (payments.data ?? []).filter((p) => !kabilo || p.kabilo === kabilo)
  const rows: [string, (d: Dashboard) => string][] = [
    ['Taps registered', (d) => String(d.tapsRegistered)],
    ['Meters read', (d) => String(d.metersRead)],
    ['Units consumed', (d) => d.totalUnits.toLocaleString()],
    ['Billed', (d) => money(d.billed)],
    ['Collected', (d) => money(d.collected)],
    ['Outstanding (all time)', (d) => money(d.outstanding)],
    ['Bills paid', (d) => String(d.householdsPaid)],
    ['Households owing', (d) => String(d.householdsOwing)],
    ['Due for disconnection', (d) => String(d.dueForDisconnection)],
    ['Disconnected', (d) => String(d.disconnected)],
    ['Reconnected this month', (d) => String(d.reconnectedThisMonth)],
    ['Reconnection fees', (d) => money(d.reconnectionFeesCollected)]
  ]

  return (
    <Layout sub={viewOnly ? 'Community reports (view only)' : 'Monthly figures'} title={period ? monthName(period) : 'Reports'}>
      <div className="stack">
        <div className="row wrap" style={{ alignItems: 'flex-end' }}>
          <div style={{ minWidth: 200 }}>
            <Field label="Month">
              <select value={period ?? ''} onChange={(e) => setChosen(e.target.value)}>
                {periods.data?.map((p) => <option key={p.period} value={p.period}>{monthName(p.period)}{p.closedAt ? '' : ' (open)'}</option>)}
              </select>
            </Field>
          </div>
          {!viewOnly && <button className="btn" disabled={!period || busy} onClick={downloadPdf}>Download payments PDF (whole community)</button>}
        </div>
        <Notice>{error}</Notice>

        <section className="card stack">
          <h2>{viewOnly ? 'Your Kabilos' : 'All Sotokoi and by Kabilo'}</h2>
          {byKabilo.loading && <Loading />}
          <Notice>{byKabilo.error}</Notice>
          {byKabilo.data && byKabilo.data.length > 0 && (
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th></th>{byKabilo.data.map((d) => <th key={d.kabilo ?? 'all'} style={{ textAlign: 'right' }}>{d.kabilo ?? (viewOnly ? 'Total' : 'All Sotokoi')}</th>)}</tr></thead>
                <tbody>
                  {rows.map(([label, value]) => (
                    <tr key={label}><td>{label}</td>{byKabilo.data!.map((d) =>
                      <td key={d.kabilo ?? 'all'} style={{ textAlign: 'right', fontWeight: d.kabilo ? 400 : 700 }}>{value(d)}</td>)}</tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <KabiloChips value={kabilo} onChange={setKabilo} />

        <section className="card stack">
          <div className="row between"><h2>Payments received</h2>
            <strong>{money(shownPayments.reduce((s, p) => s + p.amount, 0))}</strong></div>
          {shownPayments.length === 0 && <p className="muted">No payments this month{kabilo ? ` in ${kabilo}` : ''}.</p>}
          {shownPayments.length > 0 && (
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th>Receipt</th><th>Tap</th><th>Household</th><th>Type</th><th>Method</th><th style={{ textAlign: 'right' }}>Amount</th></tr></thead>
                <tbody>{shownPayments.map((p) => (
                  <tr key={p.receiptNo}>
                    <td>{String(p.receiptNo).padStart(5, '0')}</td>
                    <td><Link to={`/taps/${p.tapId}`}>{p.tapId}</Link></td>
                    <td>{p.householdName}</td>
                    <td>{p.paymentType === 'reconnection_fee' ? 'Reconnection fee' : 'Water bill'}{p.amount < 0 ? ' (reversal)' : ''}</td>
                    <td>{methodName[p.method] ?? p.method}</td>
                    <td style={{ textAlign: 'right' }}>{money(p.amount)}</td>
                  </tr>))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="card stack">
          <h2>Outstanding balances</h2>
          {outstanding.data?.length === 0 && <p className="muted">Nobody owes anything.</p>}
          {outstanding.data && outstanding.data.length > 0 && (
            <div className="table-scroll">
              <table className="data">
                <thead><tr><th>Tap</th><th>Household</th><th>Kabilo</th><th>Unpaid months</th><th style={{ textAlign: 'right' }}>Owed</th></tr></thead>
                <tbody>{outstanding.data.map((t) => (
                  <tr key={t.tapNumber}>
                    <td><Link to={`/taps/${t.tapNumber}`}>{t.tapNumber}</Link></td>
                    <td>{t.householdName}</td><td>{t.kabilo}</td><td>{t.consecutiveUnpaidMonths}</td>
                    <td style={{ textAlign: 'right' }}><strong>{money(t.totalBalance)}</strong></td>
                  </tr>))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      </div>
    </Layout>
  )
}
