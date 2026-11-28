import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { ApiError, api, post } from '../api/client'
import type { Bill, NextReading, PeriodRow } from '../api/types'
import { Field, Layout, Loading, Notice, Sheet, useLoad } from '../components'
import { money, monthName } from '../format'
import { enqueue } from '../offline'
import { emailBill, shareBillOnWhatsApp } from '../share'

type Step = 'enter' | 'confirm' | 'done' | 'queued'

export function ReadMeter() {
  const { tapId = '' } = useParams()
  const navigate = useNavigate()
  const info = useLoad(() => api<NextReading>(`/readings/next/${tapId}`), [tapId])
  const periods = useLoad(() => api<PeriodRow[]>('/periods'), [])
  const period = periods.data?.find((p) => !p.closedAt)?.period

  const [value, setValue] = useState('')
  const [step, setStep] = useState<Step>('enter')
  const [bill, setBill] = useState<Bill | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [skipping, setSkipping] = useState(false)

  const n = info.data
  const current = value === '' ? null : Number(value)
  const tooLow = n && current !== null && current < n.previousReading
  const units = n && current !== null && !tooLow ? current - n.previousReading : null
  const amount = units !== null && n ? units * n.rate : null
  const highUse = units !== null && units > 60      // simple guard; the committee can tune it

  async function confirm() {
    if (!n || current === null || !period) return
    setError(null)
    try {
      setBill(await post<Bill>('/readings', { tapId, period, currentReading: current }))
      setStep('done')
    } catch (e) {
      if (e instanceof ApiError && e.status === 0) {
        await enqueue({ tapId, period, currentReading: current, householdName: n.householdName })
        setStep('queued')
      } else setError((e as Error).message)
    }
  }

  async function skip(reason: string) {
    if (!period) return
    try {
      await post('/readings/skip', { tapId, period, reason })
      navigate('/read')
    } catch (e) { setError((e as Error).message) }
  }

  return (
    <Layout sub={`Meter reading · ${period ? monthName(period) : ''}`} title={n?.householdName ?? tapId} back="/read"
      right={<span className="tap-id" style={{ color: '#fff', background: '#13486B', padding: '6px 10px', borderRadius: 10 }}>{tapId}</span>}>
      <div className="stack" style={{ maxWidth: 520 }}>
        <Notice>{info.error}</Notice>
        {!n && !info.error && <Loading />}
        {n && step === 'enter' && (
          <>
            <span className="muted">{n.kabilo} › {n.compoundNo} {n.compoundName}</span>
            {n.alreadyRead && <Notice kind="warn">This tap already has a reading this month.</Notice>}
            {(n.connectionStatus === 'disconnected' || n.connectionStatus === 'reconnection_fee_paid') &&
              <Notice kind="warn">This tap is disconnected, so it is not billed.</Notice>}
            <section className="card stack">
              <div className="row between"><span className="muted">Previous reading</span><span className="big-number">{n.previousReading}</span></div>
              <Field label="Current reading on the meter">
                <input className="reading" inputMode="numeric" autoFocus placeholder="Type the number" value={value}
                  onChange={(e) => setValue(e.target.value.replace(/\D/g, ''))} />
              </Field>
              {tooLow && <Notice kind="warn"><strong>Warning:</strong> the current meter reading is lower than the previous reading. Please check the physical meter and confirm the reading.</Notice>}
              {highUse && <Notice kind="warn">This is much more water than usual. Check for a leak or a misread digit.</Notice>}
            </section>
            <section className="grid-3">
              <div className="card stat"><span className="label">Units used</span><span className="big-number">{units ?? '—'}</span></div>
              <div className="card stat"><span className="label">Rate</span><span className="big-number">{money(n.rate)}</span></div>
              <div className="card stat" style={{ background: 'var(--water-soft)', borderColor: 'transparent' }}>
                <span className="label">Bill</span><span className="big-number">{amount !== null ? money(amount) : '—'}</span></div>
            </section>
            <div className="grid-2">
              <button className="btn secondary" onClick={() => setSkipping(true)}>Not read…</button>
              <button className="btn" disabled={units === null || n.alreadyRead || !period} onClick={() => setStep('confirm')}>Continue</button>
            </div>
          </>
        )}

        {n && step === 'confirm' && current !== null && (
          <>
            <h2>Confirm this reading</h2>
            <section className="card">
              <table className="data"><tbody>
                <tr><td>Previous reading</td><td style={{ textAlign: 'right' }}><strong>{n.previousReading}</strong></td></tr>
                <tr><td>Current reading</td><td style={{ textAlign: 'right' }}><strong>{current}</strong></td></tr>
                <tr><td>Units consumed</td><td style={{ textAlign: 'right' }}><strong>{units}</strong></td></tr>
                <tr><td>Rate</td><td style={{ textAlign: 'right' }}><strong>{money(n.rate)} per unit</strong></td></tr>
                <tr><td>Amount</td><td style={{ textAlign: 'right' }}><span className="big-number">{money(amount)}</span></td></tr>
              </tbody></table>
            </section>
            <p className="muted">Once confirmed, {current} becomes next month's previous reading.</p>
            <Notice>{error}</Notice>
            <div className="grid-2">
              <button className="btn secondary" onClick={() => setStep('enter')}>Change</button>
              <button className="btn" onClick={confirm}>Confirm reading</button>
            </div>
          </>
        )}

        {step === 'done' && bill && (
          <>
            <Notice kind="ok">Reading saved and bill created.</Notice>
            <section className="card stack">
              <h2>Bill · {monthName(bill.period)}</h2>
              <div className="row between"><span>Readings</span><strong>{bill.previousReading} → {bill.currentReading}</strong></div>
              <div className="row between"><span>Units × rate</span><strong>{bill.units} × {money(bill.rate)}</strong></div>
              <div className="row between"><span>Amount due</span><span className="big-number">{money(bill.amount)}</span></div>
            </section>
            {message && <Notice kind="ok">{message}</Notice>}
            <Notice>{error}</Notice>
            <div className="grid-2">
              <button className="btn whatsapp" onClick={() => shareBillOnWhatsApp(bill.billId, tapId, bill.period)}>Send via WhatsApp</button>
              <button className="btn secondary" onClick={() => emailBill(bill.billId)
                .then((r) => setMessage(`Bill emailed to ${r.sentTo}.`)).catch((e: Error) => setError(e.message))}>Send by email</button>
            </div>
            <div className="grid-2">
              <Link to={`/taps/${tapId}/pay`} className="btn secondary">Record payment</Link>
              <Link to="/read" className="btn">Next tap</Link>
            </div>
          </>
        )}

        {step === 'queued' && (
          <>
            <Notice kind="warn">No signal. The reading is saved on this phone and will be sent automatically when the signal returns. The bill is created then.</Notice>
            <Link to="/read" className="btn">Next tap</Link>
          </>
        )}
      </div>
      {skipping && <SkipSheet onClose={() => setSkipping(false)} onConfirm={skip} />}
    </Layout>
  )
}

function SkipSheet({ onClose, onConfirm }: { onClose: () => void; onConfirm: (reason: string) => void }) {
  const reasons = ['Compound locked', 'Meter broken', 'Meter not found', 'Owner refused']
  const [reason, setReason] = useState(reasons[0])
  return (
    <Sheet title="Mark as not read" onClose={onClose}>
      <p className="muted">No bill is made this month. Next month's reading covers both months.</p>
      <Field label="Reason">
        <select value={reason} onChange={(e) => setReason(e.target.value)}>{reasons.map((r) => <option key={r}>{r}</option>)}</select>
      </Field>
      <div className="grid-2">
        <button className="btn secondary" onClick={onClose}>Cancel</button>
        <button className="btn" onClick={() => onConfirm(reason)}>Mark not read</button>
      </div>
    </Sheet>
  )
}
