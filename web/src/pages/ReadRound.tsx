import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { RoundRow } from '../api/types'
import { KabiloChips, Layout, Loading, Notice, useLoad } from '../components'
import { flush, onQueueChange, queued, remove, type QueuedReading } from '../offline'

/** The month's reading round: taps still to read first, then the ones already done. */
export function ReadRound() {
  const [kabilo, setKabilo] = useState<string | null>(null)
  const [filter, setFilter] = useState('')
  const round = useLoad(() => api<RoundRow[]>(`/readings/round${kabilo ? `?kabilo=${kabilo}` : ''}`), [kabilo])
  const [waiting, setWaiting] = useState<QueuedReading[]>([])

  useEffect(() => {
    const update = () => void queued().then(setWaiting)
    update()
    return onQueueChange(update)
  }, [])

  const rows = (round.data ?? []).filter((r) =>
    !filter || `${r.tapId} ${r.householdName} ${r.compoundNo} ${r.compoundName}`.toLowerCase().includes(filter.toLowerCase()))
  const todo = rows.filter((r) => !r.read && !r.skipped)
  const done = rows.length - todo.length

  return (
    <Layout sub="Meter reading round" title="Read meters">
      <div className="stack">
        <KabiloChips value={kabilo} onChange={setKabilo} />
        {waiting.length > 0 && (
          <div className="card stack">
            <div className="row between"><strong>{waiting.length} waiting to send</strong>
              <button className="chip-btn" onClick={() => void flush()}>Send now</button></div>
            {waiting.map((w) => (
              <div key={w.id} className="small">
                {w.tapId} · {w.householdName} · reading {w.currentReading}
                {w.error && <><br /><span style={{ color: 'var(--bad)' }}>{w.error}</span>{' '}
                  <button className="chip-btn" onClick={() => void remove(w.id)}>Discard</button></>}
              </div>
            ))}
          </div>
        )}
        <Notice>{round.error}</Notice>
        {round.loading && !round.data && <Loading />}
        {round.data && <p className="muted">{done} of {rows.length} done{kabilo ? ` in ${kabilo}` : ''}.</p>}
        <label className="sr-only" htmlFor="round-filter">Filter</label>
        <input id="round-filter" type="search" placeholder="Filter by tap, compound or name" value={filter} onChange={(e) => setFilter(e.target.value)} />
        <div className="grid-auto stack">
          {rows.map((r) => (
            <Link key={r.tapId} to={`/read/${r.tapId}`} className="list-item" style={r.read || r.skipped ? { opacity: 0.6 } : undefined}>
              <div className="row between"><strong>{r.householdName}</strong><span className="tap-id">{r.tapId}</span></div>
              <span className="muted">{r.kabilo} · {r.compoundNo} {r.compoundName}</span>
              <span className="small" style={{ fontWeight: 700, color: r.read ? 'var(--ok)' : r.skipped ? 'var(--late)' : 'var(--water)' }}>
                {r.read ? 'Read' : r.skipped ? 'Marked not read' : 'To read'}</span>
            </Link>
          ))}
        </div>
      </div>
    </Layout>
  )
}
