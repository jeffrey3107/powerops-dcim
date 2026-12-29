import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { PageProps } from '../App'
import { api, type Meter } from '../api'
import { useRefreshMs } from '../live'
import { PowerChart } from '../LazyCharts'
import { AlertBadge, Card, RANGES, Result, Select, SeverityBadge, ago, number } from '../ui'

const Tile = ({ label, value, unit, note }: { label: string; value: string; unit?: string; note: ReactNode }) =>
  <div className="tile"><h2>{label}</h2><p className="value">{value}{unit && value !== 'Unavailable' && <span> {unit}</span>}</p><p className="note">{note}</p></div>

const meterNote = (m: Meter) => m.isStale ? `Stale. Last reading ${ago(m.observedAtUtc)}` : `Measured ${ago(m.observedAtUtc)}`

export function OverviewPage({ site }: PageProps) {
  const refetchInterval = useRefreshMs()
  const [hours, setHours] = useState('4')
  const options = { refetchInterval, placeholderData: keepPreviousData }
  const overview = useQuery({ queryKey: ['overview', site.id, hours], queryFn: () => api.overview(site.id, Number(hours)), ...options })
  const energy = useQuery({ queryKey: ['energy', site.id, hours], queryFn: () => api.energy(site.id, Number(hours)), ...options })
  const alerts = useQuery({ queryKey: ['alerts', site.id, '', '', 1], queryFn: () => api.alerts({ siteId: site.id }), refetchInterval })

  return <>
    <h1>{site.name}</h1>
    <div className="filters"><Select label="Reporting period" value={hours} onChange={setHours} options={RANGES} /></div>
    <Result query={overview}>{o => <div className="tiles">
      <Tile label="IT power now" value={number(o.itPower.kw)} unit="kW" note={meterNote(o.itPower)} />
      <Tile label="Facility power now" value={number(o.facilityPower.kw)} unit="kW" note={meterNote(o.facilityPower)} />
      <Tile label="PUE" value={number(o.energy.pue, 2)} note={o.energy.pue == null ? 'No IT energy was measured in this period'
        : `${o.energy.isComplete ? '' : 'Incomplete: '}${number(o.energy.coverageRatio * 100, 0)}% of the period measured`} />
      <Tile label="IT energy" value={number(o.energy.itKwh)} unit="kWh" note={`Facility ${o.energy.facilityKwh == null ? 'unavailable' : `${number(o.energy.facilityKwh)} kWh`}`} />
      <Tile label="Power headroom" value={number(o.capacity.headroomKw)} unit="kW" note={`${number(o.capacity.allocatedKw)} of ${number(o.capacity.usableKw)} kW design load allocated, with one UPS lost`} />
      <Tile label="Active alerts" value={String(o.alerts.open + o.alerts.acknowledged)} note={`${o.alerts.open} open, ${o.alerts.acknowledged} acknowledged`} />
      <Tile label="Stale sensors" value={String(o.freshness.stale)} note={`of ${o.freshness.sensors} sensors`} />
    </div>}</Result>
    <Card title="Facility and IT power"><Result query={energy}>{e => <PowerChart series={e} />}</Result></Card>
    <Card title="Alerts needing attention" aside={<Link to="/alerts">All alerts</Link>}>
      <Result query={alerts}>{page => {
        const active = page.items.filter(a => a.status !== 'Recovered')
        return active.length === 0 ? <p className="quiet">No active alerts.</p> : <ul className="rows">{active.map(a =>
          <li key={a.id}><SeverityBadge value={a.severity} /><span className="grow">{a.summary}</span><span>{number(a.lastValue)} {a.unit}</span><AlertBadge value={a.status} /></li>)}</ul>
      }}</Result>
    </Card>
  </>
}
