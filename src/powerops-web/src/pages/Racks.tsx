import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { PageProps } from '../App'
import { api } from '../api'
import { useRefreshMs } from '../live'
import { RackCard } from './RackDetail'
import { Card, Result, Scroll, number } from '../ui'

export function RacksPage({ site, role }: PageProps) {
  const [picked, setPicked] = useState('')
  const refetchInterval = useRefreshMs()
  const racks = useQuery({ queryKey: ['racks', site.id], queryFn: () => api.racks(site.id), refetchInterval })
  const shown = picked || racks.data?.items[0]?.id
  return <>
    <h1>Racks</h1>
    <Card title={`Space and power at ${site.name}`}>
      <Result query={racks}>{page => page.items.length === 0 ? <p className="quiet">This site has no racks.</p> : <Scroll label="Racks"><table>
        <thead><tr><th>Rack</th><th>Space used</th><th className="num">Free</th><th className="num">Largest free block</th><th className="num">Design load</th><th className="num">One feed can carry</th><th className="num">Measured now</th></tr></thead>
        <tbody>{page.items.map(r => <tr key={r.id} aria-selected={r.id === shown}>
          <th scope="row"><button className="link" onClick={() => setPicked(r.id)}>{r.label}</button><small>{r.room}</small></th>
          <td><div className="meter" role="img" aria-label={`${r.occupiedU} U occupied, ${r.reservedU} U reserved, ${r.freeU} U free`}>
            <i style={{ width: `${r.occupiedU / r.usableHeightU * 100}%` }} />{r.reservedU > 0 && <i className="reserved" style={{ width: `${r.reservedU / r.usableHeightU * 100}%` }} />}</div>
            <small>{r.occupiedU} U used{r.reservedU > 0 && `, ${r.reservedU} U reserved`} of {r.usableHeightU} U</small></td>
          <td className="num">{r.freeU} U</td>
          <td className="num">{r.largestFreeBlockU} U</td>
          <td className="num">{number(r.allocatedKw, 2)} kW</td>
          <td className="num">{r.feedCapacityKw == null ? 'Not modelled' : `${number(r.feedCapacityKw)} kW`}</td>
          <td className="num">{r.measuredKw == null ? 'No reading' : `${number(r.measuredKw, 2)} kW`}{r.measuredIsStale && <small>Stale</small>}</td>
        </tr>)}</tbody></table></Scroll>}</Result>
      <p className="note">Design load is the power planned for each device. Measured power is what the rack draws now, and is normally lower.</p>
    </Card>
    {shown && <RackCard key={shown} rackId={shown} canPlan={role === 'CapacityPlanner' || role === 'Administrator'} />}
  </>
}
