import { useState } from 'react'
import { Link } from 'react-router-dom'
import { api, post } from '../api/client'
import type { DueRow, PaymentResult, TapRow } from '../api/types'
import { useAuth } from '../auth'
import { Field, KabiloChips, Layout, Loading, Notice, Sheet, StatusChip, useLoad } from '../components'
import { date, methodName, money, today } from '../format'
import { shareReceiptOnWhatsApp } from '../share'

type Tab = 'due' | 'disconnected' | 'fee'
type Action =
  | { kind: 'disconnect'; row: DueRow }
  | { kind: 'fee'; row: TapRow }
  | { kind: 'reconnect'; row: TapRow }

export function Disconnections() {
  const { session } = useAuth()
  const allowed = session?.canDisconnect ?? false
  const [tab, setTab] = useState<Tab>('due')
  const [kabilo, setKabilo] = useState<string | null>(null)
  const [action, setAction] = useState<Action | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const [feeReceipt, setFeeReceipt] = useState<{ result: PaymentResult; tapId: string } | null>(null)
  const k = kabilo ? `kabilo=${kabilo}` : ''

  const due = useLoad(() => api<DueRow[]>(`/disconnections/due?${k}`), [kabilo])
  const disconnected = useLoad(() => api<TapRow[]>(`/taps?status=disconnected&${k}`), [kabilo])
  const feePaid = useLoad(() => api<TapRow[]>(`/taps?status=reconnection_fee_paid&${k}`), [kabilo])
  const settings = useLoad(() => api<Record<string, string>>('/settings'), [])
  const fee = Number(settings.data?.reconnection_fee ?? 200)
  const months = settings.data?.unpaid_months_to_disconnect ?? '3'

  const reloadAll = () => { due.reload(); disconnected.reload(); feePaid.reload() }
  const done = (text: string) => { setMessage(text); setAction(null); reloadAll() }

  const tabs: { id: Tab; label: string; count?: number }[] = [
    { id: 'due', label: 'Due', count: due.data?.length },
    { id: 'disconnected', label: 'Disconnected', count: disconnected.data?.length },
    { id: 'fee', label: 'Fee paid', count: feePaid.data?.length }
  ]

  return (
    <Layout sub={`${months} consecutive unpaid months`} title="Disconnections">
      <div className="stack">
        <KabiloChips value={kabilo} onChange={setKabilo} />
        <div className="chips" role="tablist">
          {tabs.map((t) => (
            <button key={t.id} role="tab" aria-selected={tab === t.id} aria-pressed={tab === t.id} className="chip-btn"
              onClick={() => setTab(t.id)}>{t.label}{t.count !== undefined ? ` (${t.count})` : ''}</button>
          ))}
        </div>
        {message && <Notice kind="ok">{message}</Notice>}
        {feeReceipt && (
          <div className="card row between wrap">
            <span>Fee receipt No. {String(feeReceipt.result.receiptNo).padStart(5, '0')}</span>
            <button className="btn whatsapp" onClick={() => shareReceiptOnWhatsApp(feeReceipt.result.paymentId, feeReceipt.result.receiptNo, feeReceipt.tapId)}>Send via WhatsApp</button>
          </div>
        )}
        {!allowed && <Notice kind="warn">You can see these lists, but only members allowed by the administrator can record disconnections and reconnections.</Notice>}

        {tab === 'due' && (
          <>
            <p className="muted">Disconnection is never automatic. A member disconnects physically, then records it here.</p>
            <Notice>{due.error}</Notice>
            {due.loading && !due.data && <Loading />}
            {due.data?.length === 0 && <p className="muted">Nobody is due for disconnection.</p>}
            <div className="grid-auto stack">
              {due.data?.map((r) => (
                <div key={r.tapNumber} className="card stack">
                  <div className="row between"><Link to={`/taps/${r.tapNumber}`}><strong>{r.householdName}</strong></Link><span className="tap-id">{r.tapNumber}</span></div>
                  <span className="muted">{r.kabilo} · {r.compoundNo} {r.compoundName}</span>
                  <span className="small">Unpaid: {r.unpaidMonths}</span>
                  <div className="row between"><strong style={{ color: 'var(--bad)' }}>{money(r.outstanding)} owed</strong>
                    {allowed && <button className="btn danger" onClick={() => setAction({ kind: 'disconnect', row: r })}>Disconnect</button>}</div>
                </div>
              ))}
            </div>
          </>
        )}

        {tab === 'disconnected' && (
          <TapList list={disconnected} empty="No taps are disconnected."
            button={allowed ? (t) => <button className="btn" onClick={() => setAction({ kind: 'fee', row: t })}>Record {money(fee)} fee</button> : undefined} />
        )}
        {tab === 'fee' && (
          <TapList list={feePaid} empty="No fees waiting for reconnection."
            button={allowed ? (t) => <button className="btn" onClick={() => setAction({ kind: 'reconnect', row: t })}>Reconnect</button> : undefined} />
        )}
      </div>

      {action?.kind === 'disconnect' && (
        <DisconnectSheet row={action.row} onClose={() => setAction(null)}
          onDone={() => done(`${action.row.tapNumber} recorded as disconnected.`)} />
      )}
      {action?.kind === 'fee' && (
        <FeeSheet row={action.row} fee={fee} onClose={() => setAction(null)}
          onDone={(result) => { setFeeReceipt({ result, tapId: action.row.tapNumber }); done('Reconnection fee recorded. The tap can now be reconnected.') }} />
      )}
      {action?.kind === 'reconnect' && (
        <ReconnectSheet row={action.row} onClose={() => setAction(null)}
          onDone={() => done(`${action.row.tapNumber} reconnected. The unpaid-month count restarts; earlier debt is still owed.`)} />
      )}
    </Layout>
  )
}

function TapList({ list, empty, button }: {
  list: { data: TapRow[] | null; error: string | null; loading: boolean }
  empty: string
  button?: (t: TapRow) => JSX.Element
}) {
  return (
    <>
      <Notice>{list.error}</Notice>
      {list.loading && !list.data && <Loading />}
      {list.data?.length === 0 && <p className="muted">{empty}</p>}
      <div className="grid-auto stack">
        {list.data?.map((t) => (
          <div key={t.tapNumber} className="card stack">
            <div className="row between"><Link to={`/taps/${t.tapNumber}`}><strong>{t.householdName}</strong></Link><span className="tap-id">{t.tapNumber}</span></div>
            <span className="muted">{t.kabilo} · {t.compoundNo} {t.compoundName}</span>
            <div className="row between wrap"><StatusChip status={t.connectionStatus} /><span className="small">Since {date(t.lastDisconnectionDate)}</span></div>
            <div className="row between"><span className="small">Still owed: <strong>{money(t.totalBalance)}</strong></span>{button?.(t)}</div>
          </div>
        ))}
      </div>
    </>
  )
}

function DisconnectSheet({ row, onClose, onDone }: { row: DueRow; onClose: () => void; onDone: () => void }) {
  const [on, setOn] = useState(today())
  const [error, setError] = useState<string | null>(null)
  const save = () => post('/disconnections', { tapId: row.tapNumber, disconnectedOn: on, reason: null }).then(onDone).catch((e: Error) => setError(e.message))
  return (
    <Sheet title={`Disconnect ${row.tapNumber}?`} onClose={onClose}>
      <p>{row.householdName} owes {money(row.outstanding)} for {row.consecutiveUnpaidMonths} months. Record this only after the tap has been physically disconnected.</p>
      <Field label="Date disconnected"><input type="date" value={on} max={today()} onChange={(e) => setOn(e.target.value)} /></Field>
      <Notice>{error}</Notice>
      <div className="grid-2"><button className="btn secondary" onClick={onClose}>Cancel</button><button className="btn danger" onClick={save}>Record disconnection</button></div>
    </Sheet>
  )
}

function FeeSheet({ row, fee, onClose, onDone }: { row: TapRow; fee: number; onClose: () => void; onDone: (r: PaymentResult) => void }) {
  const [method, setMethod] = useState('cash')
  const [reference, setReference] = useState('')
  const [error, setError] = useState<string | null>(null)
  const save = () => post<PaymentResult>('/payments/reconnection-fee', { tapId: row.tapNumber, method, reference: reference || null, paidOn: today() })
    .then(onDone).catch((e: Error) => setError(e.message))
  return (
    <Sheet title="Reconnection fee" onClose={onClose}>
      <p>{row.householdName} pays <strong>{money(fee)}</strong>. Their old debt of {money(row.totalBalance)} stays owed.</p>
      <div className="chips" role="group" aria-label="Payment method">
        {Object.entries(methodName).map(([key, label]) => (
          <button key={key} type="button" className="chip-btn" aria-pressed={method === key} onClick={() => setMethod(key)}>{label}</button>
        ))}
      </div>
      {method !== 'cash' && <Field label="Reference"><input value={reference} onChange={(e) => setReference(e.target.value)} /></Field>}
      <Notice>{error}</Notice>
      <div className="grid-2"><button className="btn secondary" onClick={onClose}>Cancel</button><button className="btn" onClick={save}>Save fee</button></div>
    </Sheet>
  )
}

function ReconnectSheet({ row, onClose, onDone }: { row: TapRow; onClose: () => void; onDone: () => void }) {
  const [reading, setReading] = useState('')
  const [on, setOn] = useState(today())
  const [error, setError] = useState<string | null>(null)
  const save = () => post('/disconnections/reconnect', { tapId: row.tapNumber, reconnectedOn: on, readingAtReconnection: Number(reading) })
    .then(onDone).catch((e: Error) => setError(e.message))
  return (
    <Sheet title={`Reconnect ${row.tapNumber}`} onClose={onClose}>
      <p className="muted">The meter reading now becomes the previous reading for the next bill.</p>
      <Field label="Meter reading at reconnection"><input className="reading" inputMode="numeric" value={reading} onChange={(e) => setReading(e.target.value.replace(/\D/g, ''))} /></Field>
      <Field label="Date reconnected"><input type="date" value={on} max={today()} onChange={(e) => setOn(e.target.value)} /></Field>
      <Notice>{error}</Notice>
      <div className="grid-2"><button className="btn secondary" onClick={onClose}>Cancel</button><button className="btn" disabled={!reading} onClick={save}>Record reconnection</button></div>
    </Sheet>
  )
}
