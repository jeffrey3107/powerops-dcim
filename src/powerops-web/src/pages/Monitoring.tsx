import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { PageProps } from '../App'
import { api } from '../api'
import { useRefreshMs } from '../live'
import { SensorChart } from '../LazyCharts'
import { Card, FreshBadge, RANGES, Result, Scroll, Select, ago, number } from '../ui'

const protocols = { Modbus: 'Modbus', Snmp: 'SNMP', Bacnet: 'BACnet' }

export function MonitoringPage({ site }: PageProps) {
  const refetchInterval = useRefreshMs()
  const [hours, setHours] = useState('1')
  const [picked, setPicked] = useState('')
  const sensors = useQuery({ queryKey: ['sensors', site.id], queryFn: () => api.sensors(site.id), refetchInterval })
  const selected = sensors.data?.find(s => s.id === picked) ?? sensors.data?.find(s => s.metricType === 'InletTemperature')
  const series = useQuery({
    queryKey: ['telemetry', selected?.id, hours], queryFn: () => api.telemetry(selected!.id, Number(hours)),
    enabled: !!selected, refetchInterval, placeholderData: keepPreviousData,
  })
  return <>
    <h1>Monitoring</h1>
    <Result query={sensors}>{list => <>
      <div className="filters">
        <Select label="Period" value={hours} onChange={setHours} options={RANGES} />
        <Select label="Sensor" value={selected?.id ?? ''} onChange={setPicked} options={list.map(s => [s.id, s.displayName])} />
      </div>
      {selected && <Card title={selected.displayName} aside={<FreshBadge stale={selected.isStale} />}>
        <p className="note">{selected.isStale ? 'Last valid reading' : 'Latest reading'}: {selected.value == null ? 'none' : `${number(selected.value)} ${selected.unit}`}, {ago(selected.observedAtUtc).toLowerCase()}</p>
        <Result query={series}>{s => <SensorChart series={s} />}</Result>
      </Card>}
      <Card title="All sensors"><Scroll label="All sensors"><table>
        <thead><tr><th>Sensor</th><th className="num">Last value</th><th className="num">Alert threshold</th><th>Last reading</th><th>Protocol</th><th>State</th></tr></thead>
        <tbody>{list.map(s => <tr key={s.id} className={s.id === selected?.id ? 'selected' : undefined}><th scope="row"><button className="link" aria-pressed={s.id === selected?.id} onClick={() => setPicked(s.id)}>{s.displayName}</button></th>
          <td className="num">{s.value == null ? 'None' : `${number(s.value)} ${s.unit}`}</td><td className="num">{s.threshold == null ? 'No rule' : `${s.threshold} ${s.unit}`}</td>
          <td>{ago(s.observedAtUtc)}</td><td>{protocols[s.protocol]}</td><td><FreshBadge stale={s.isStale} /></td></tr>)}</tbody>
      </table></Scroll>
      <p className="note">Protocols are simulated. No real devices are contacted.</p></Card>
    </>}</Result>
  </>
}
