import type { UseQueryResult } from '@tanstack/react-query'
import type { ReactNode } from 'react'
import type { AlertStatus, AssetStatus, Severity } from './api'

export const number = (value: number | null | undefined, digits = 1) =>
  value == null ? 'Unavailable' : value.toLocaleString('en-CA', { minimumFractionDigits: digits, maximumFractionDigits: digits })

/** A plain date from the API. Read as UTC so it never moves to the day before. */
export const day = (date: string | number) => new Date(date).toLocaleDateString('en-CA', { month: 'short', day: 'numeric', year: 'numeric', timeZone: 'UTC' })
export const clock = (iso: string) => new Date(iso).toLocaleTimeString('en-CA', { hour: '2-digit', minute: '2-digit', hour12: false })
export const dateTime = (iso: string) => new Date(iso).toLocaleString('en-CA', { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false })

export function ago(iso: string | null, now = Date.now()) {
  if (!iso) return 'Never reported'
  const seconds = Math.max(0, Math.round((now - Date.parse(iso)) / 1000))
  if (seconds < 60) return `${seconds} s ago`
  if (seconds < 3600) return `${Math.floor(seconds / 60)} min ago`
  return `${Math.floor(seconds / 3600)} h ago`
}

type Tone = 'good' | 'warning' | 'critical' | 'muted'
const icons: Record<Tone, string> = { good: '●', warning: '▲', critical: '◆', muted: '○' }

/** State is carried by the icon shape and the word. Colour only reinforces it. */
export const Badge = ({ tone, children }: { tone: Tone; children: ReactNode }) =>
  <span className={`badge ${tone}`}><span aria-hidden="true">{icons[tone]}</span>{children}</span>

export const SeverityBadge = ({ value }: { value: Severity }) => <Badge tone={value === 'Critical' ? 'critical' : 'warning'}>{value}</Badge>
export const AlertBadge = ({ value }: { value: AlertStatus }) => <Badge tone={value === 'Open' ? 'critical' : value === 'Acknowledged' ? 'warning' : 'good'}>{value}</Badge>
export const AssetBadge = ({ value }: { value: AssetStatus }) => <Badge tone={value === 'Healthy' ? 'good' : value === 'Degraded' ? 'warning' : 'muted'}>{value}</Badge>
export const FreshBadge = ({ stale }: { stale: boolean }) => stale ? <Badge tone="warning">Stale</Badge> : <Badge tone="good">Live</Badge>

/** One place for loading, failed and "showing old data" states, so every page handles them alike. */
export function Result<T>({ query, children }: { query: UseQueryResult<T>; children: (data: T) => ReactNode }) {
  if (query.data !== undefined) return <>
    {query.isError && <p className="notice" role="alert">Can't refresh right now, so this is the last data received. {query.error.message}</p>}
    {children(query.data)}
  </>
  if (query.isError) return <div className="notice" role="alert"><p>{query.error.message}</p><button onClick={() => void query.refetch()}>Try again</button></div>
  return <p className="quiet" role="status">Loading…</p>
}

export const Card = ({ title, aside, children }: { title: string; aside?: ReactNode; children: ReactNode }) =>
  <section className="card"><header><h2>{title}</h2>{aside}</header>{children}</section>

/** Wide content scrolls inside its card. It takes focus so that arrow keys can scroll it too. */
export const Scroll = ({ label, short, children }: { label: string; short?: boolean; children: ReactNode }) =>
  <div className={short ? 'scroll short' : 'scroll'} role="region" aria-label={label} tabIndex={0}>{children}</div>

export const Select = ({ label, value, onChange, options }: { label: string; value: string; onChange: (v: string) => void; options: [string, string][] }) =>
  <label className="field"><span>{label}</span><select value={value} onChange={e => onChange(e.target.value)}>
    {options.map(([v, text]) => <option key={v} value={v}>{text}</option>)}</select></label>

export const RANGES: [string, string][] = [['1', 'Last hour'], ['4', 'Last 4 hours'], ['24', 'Last 24 hours']]
