import { useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api, post } from '../api/client'
import type { PaymentResult, TapProfile } from '../api/types'
import { useAuth } from '../auth'
import { Field, Layout, Loading, Notice, useLoad } from '../components'
import { methodName, money, monthName, today } from '../format'
import { emailReceipt, shareReceiptOnWhatsApp } from '../share'

export function Payment() {
  const { tapId = '' } = useParams()
  const { session } = useAuth()
  const profile = useLoad(() => api<TapProfile>(`/taps/${tapId}`), [tapId])
  const [amount, setAmount] = useState('')
  const [method, setMethod] = useState('cash')
  const [reference, setReference] = useState('')
  const [paidOn, setPaidOn] = useState(today())
  const [result, setResult] = useState<PaymentResult | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const p = profile.data
  const openingDue = p ? p.openingBalance - p.openingBalancePaid : 0
  const owing = (p?.bills ?? []).filter((b) => b.balance > 0).sort((a, b) => a.period.localeCompare(b.period))
  const total = p?.summary.totalBalance ?? 0

  // Preview of what this amount will clear (the API does the same, oldest first)
  let left = Number(amount) || 0
  const preview: { label: string; owed: number; take: number }[] = []
  if (openingDue > 0) { const take = Math.min(left, openingDue); left -= take; preview.push({ label: 'Paper-book balance', owed: openingDue, take }) }
  for (const b of owing) { const take = Math.min(left, b.balance); left -= take; preview.push({ label: monthName(b.period), owed: b.balance, take }) }

  async function save() {
    setError(null)
    setBusy(true)
    try {
      setResult(await post<PaymentResult>('/payments', {
        tapId, amount: Number(amount), method, reference: reference || null, paidOn }))
    } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  return (
    <Layout sub={`Tap ${tapId}`} title="Record payment" back={`/taps/${tapId}`}>
      <div className="stack" style={{ maxWidth: 560 }}>
        <Notice>{profile.error}</Notice>
        {!p && !profile.error && <Loading />}
        {p && !result && (
          <>
            <section className="card stack">
              <div className="row between"><strong>{p.summary.householdName} owes</strong><span className="big-number" style={{ color: 'var(--bad)' }}>{money(total)}</span></div>
              <span className="muted">Payments clear the oldest debt first.</span>
              {preview.map((l) => (
                <div key={l.label} className="row between" style={{ borderTop: '1px solid #EFEBE2', paddingTop: 8 }}>
                  <span>{l.label} · {money(l.owed)}</span>
                  <strong style={{ color: l.take === l.owed ? 'var(--ok)' : l.take > 0 ? 'var(--late)' : 'var(--bad)' }}>
                    {l.take === l.owed ? 'Cleared' : l.take > 0 ? `${money(l.take)} paid` : 'Stays owed'}</strong>
                </div>
              ))}
            </section>
            <Field label="Amount received (D)">
              <input className="reading" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value.replace(/[^\d.]/g, ''))} />
            </Field>
            <div className="chips" role="group" aria-label="Payment method">
              {Object.entries(methodName).map(([key, label]) => (
                <button key={key} type="button" className="chip-btn" aria-pressed={method === key} onClick={() => setMethod(key)}>{label}</button>
              ))}
            </div>
            {method !== 'cash' && <Field label="Reference (transaction or cheque no.)"><input value={reference} onChange={(e) => setReference(e.target.value)} /></Field>}
            <Field label="Date paid"><input type="date" value={paidOn} max={today()} onChange={(e) => setPaidOn(e.target.value)} /></Field>
            <div className="row between"><span>Balance after payment</span><strong>{money(Math.max(total - (Number(amount) || 0), 0))}</strong></div>
            <Notice>{error}</Notice>
            <button className="btn full" disabled={busy || !(Number(amount) > 0) || Number(amount) > total} onClick={save}>Save and issue receipt</button>
          </>
        )}
        {result && p && (
          <>
            <Notice kind="ok">Payment saved. Receipt No. {String(result.receiptNo).padStart(5, '0')}.</Notice>
            <section className="card stack">
              <div className="row between"><span>Amount paid</span><span className="big-number" style={{ color: 'var(--ok)' }}>{money(result.amount)}</span></div>
              {result.appliedToOpening > 0 && <div className="row between small"><span>Paper-book balance</span><span>{money(result.appliedToOpening)}</span></div>}
              {result.allocations.map((a) => <div key={a.period} className="row between small"><span>{monthName(a.period)}</span><span>{money(a.amount)}</span></div>)}
              <div className="row between"><span>Balance remaining</span><strong>{money(result.balanceAfter)}</strong></div>
              <div className="row between small"><span>Collected by</span><strong>{session?.fullName}{session?.memberCode ? ` (${session.memberCode})` : ''}</strong></div>
            </section>
            {message && <Notice kind="ok">{message}</Notice>}
            <div className="grid-2">
              <button className="btn whatsapp" onClick={() => shareReceiptOnWhatsApp(result.paymentId, result.receiptNo, tapId)}>Send via WhatsApp</button>
              {p.email
                ? <button className="btn secondary" onClick={() => emailReceipt(result.paymentId)
                    .then((r) => setMessage(`Receipt emailed to ${r.sentTo}.`)).catch((e: Error) => setError(e.message))}>Send by email</button>
                : <span className="muted small" style={{ alignSelf: 'center' }}>No email address on file</span>}
            </div>
            <Notice>{error}</Notice>
            <Link to={`/taps/${tapId}`} className="btn secondary full">Done</Link>
          </>
        )}
      </div>
    </Layout>
  )
}
