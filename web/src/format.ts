import type { Status } from './api/types'

export const money = (n: number | undefined | null) =>
  `D${(n ?? 0).toLocaleString('en-GB', { maximumFractionDigits: 2 })}`

export const monthName = (period: string) => {
  const [y, m] = period.split('-').map(Number)
  return new Date(y, m - 1, 1).toLocaleDateString('en-GB', { month: 'long', year: 'numeric' })
}

export const date = (iso?: string | null) =>
  iso ? new Date(iso).toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' }) : '—'

export const today = () => new Date().toISOString().slice(0, 10)
export const thisPeriod = () => new Date().toISOString().slice(0, 7)

export const statusName: Record<Status, string> = {
  connected: 'Connected',
  payment_due: 'Payment due',
  overdue: 'Overdue',
  due_for_disconnection: 'Due for disconnection',
  disconnected: 'Disconnected',
  reconnection_fee_paid: 'Reconnection fee paid'
}

export const methodName: Record<string, string> = {
  cash: 'Cash', mobile_money: 'Mobile money', bank: 'Bank', cheque: 'Cheque'
}
