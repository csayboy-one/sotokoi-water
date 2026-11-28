import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api } from '../api/client'
import type { TapRow } from '../api/types'
import { KabiloChips, Layout, Loading, Notice, StatusChip, useLoad } from '../components'
import { money } from '../format'

const filters: { value: string | null; label: string }[] = [
  { value: null, label: 'All' },
  { value: 'owing', label: 'Owing' },
  { value: 'overdue', label: 'Overdue' },
  { value: 'disconnected', label: 'Disconnected' },
  { value: 'reconnection_fee_paid', label: 'Fee paid' }
]

export function Taps() {
  const [params, setParams] = useSearchParams()
  const [text, setText] = useState(params.get('q') ?? '')
  const [search, setSearch] = useState(text)
  const [kabilo, setKabilo] = useState<string | null>(null)
  const [status, setStatus] = useState<string | null>(params.get('status'))

  // wait until the member stops typing for a moment before searching
  useEffect(() => {
    const t = setTimeout(() => { setSearch(text); setParams(text ? { q: text } : {}, { replace: true }) }, 350)
    return () => clearTimeout(t)
  }, [text, setParams])

  const qs = new URLSearchParams()
  if (search) qs.set('search', search)
  if (kabilo) qs.set('kabilo', kabilo)
  if (status) qs.set('status', status)
  const list = useLoad(() => api<TapRow[]>(`/taps?${qs}`), [search, kabilo, status])

  return (
    <Layout sub="Search by tap ID, compound, name or phone" title="Taps">
      <div className="stack">
        <label className="sr-only" htmlFor="tap-search">Search taps</label>
        <input id="tap-search" type="search" placeholder="e.g. BD-014 or Samateh" value={text}
          onChange={(e) => setText(e.target.value)} />
        <KabiloChips value={kabilo} onChange={setKabilo} />
        <div className="chips" role="group" aria-label="Filter">
          {filters.map((f) => (
            <button key={f.label} type="button" className="chip-btn" aria-pressed={status === f.value}
              onClick={() => setStatus(f.value)}>{f.label}</button>
          ))}
        </div>
        <Notice>{list.error}</Notice>
        {list.loading && !list.data && <Loading />}
        {list.data?.length === 0 && <p className="muted">No taps match. Try fewer letters or another Kabilo.</p>}
        <div className="grid-auto stack">
          {list.data?.map((t) => (
            <Link key={t.tapNumber} to={`/taps/${t.tapNumber}`} className="list-item">
              <div className="row between"><strong>{t.householdName}</strong><span className="tap-id">{t.tapNumber}</span></div>
              <span className="muted">{t.kabilo} · {t.compoundNo} {t.compoundName}</span>
              <div className="row between"><StatusChip status={t.connectionStatus} />
                <strong className="small">{t.totalBalance > 0 ? `${money(t.totalBalance)} owed` : 'Nothing owed'}</strong></div>
            </Link>
          ))}
        </div>
      </div>
    </Layout>
  )
}
