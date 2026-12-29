import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { PageProps } from '../App'
import { api, type Topology, type TopologyNode } from '../api'
import { useRefreshMs } from '../live'
import { Badge, Card, FreshBadge, Result, Scroll, Select, ago, number } from '../ui'

type Scenario = 'normalKw' | 'feedALostKw' | 'feedBLostKw'
const scenarios: [Scenario, string][] = [['normalKw', 'Both feeds working'], ['feedALostKw', 'Feed A lost'], ['feedBLostKw', 'Feed B lost']]
const kinds = { Utility: 'Utility supply', Ups: 'UPS', Pdu: 'PDU', Branch: 'Branch', RackFeed: 'Rack feed' }

function State({ node, kw }: { node: TopologyNode; kw: number | null }) {
  if (kw == null) return <Badge tone="muted">No supply</Badge>
  return kw > node.ratedCapacityKw ? <Badge tone="critical">Over capacity</Badge> : <Badge tone="good">Within capacity</Badge>
}

/** Draws whatever tree the API describes, so a different power layout needs no change here. */
function Branch({ node, topology, scenario, selected, onSelect }: { node: TopologyNode; topology: Topology; scenario: Scenario; selected?: string; onSelect: (id: string) => void }) {
  const children = topology.links.filter(l => l.enabled && l.sourceId === node.id).map(l => topology.nodes.find(n => n.id === l.targetId)!)
    .sort((a, b) => a.name.localeCompare(b.name))
  const kw = node[scenario]
  return <li>
    <button className={`node ${kw == null ? 'off' : ''}`} aria-pressed={selected === node.id} onClick={() => onSelect(node.id)}>
      <strong>{node.name}</strong>
      <span>{kw == null ? 'No supply' : `${number(kw)} of ${number(node.ratedCapacityKw, 0)} kW`}{kw != null && kw > node.ratedCapacityKw && ', over capacity'}</span>
      <span className="meter" aria-hidden="true"><i className={kw != null && kw > node.ratedCapacityKw ? 'over' : ''} style={{ width: `${Math.min(100, (kw ?? 0) / node.ratedCapacityKw * 100)}%` }} /></span>
    </button>
    {children.length > 0 && <ul className={children[0]?.kind === 'RackFeed' ? 'leaves' : undefined}>{children.map(c =>
      <Branch key={c.id} node={c} topology={topology} scenario={scenario} selected={selected} onSelect={onSelect} />)}</ul>}
  </li>
}

export function PowerPage({ site }: PageProps) {
  const refetchInterval = useRefreshMs()
  const [scenario, setScenario] = useState<Scenario>('normalKw')
  const [picked, setPicked] = useState('')
  const topology = useQuery({ queryKey: ['topology', site.id], queryFn: () => api.topology(site.id), refetchInterval })
  return <>
    <h1>Power path</h1>
    <div className="filters"><Select label="Simulated condition" value={scenario} onChange={v => setScenario(v as Scenario)} options={scenarios} /></div>
    <Result query={topology}>{t => {
      const targets = new Set(t.links.filter(l => l.enabled).map(l => l.targetId))
      const roots = t.nodes.filter(n => !targets.has(n.id))
      const node = t.nodes.find(n => n.id === picked) ?? roots[0]
      if (!node) return <p className="quiet">No power path is modelled for this site.</p>
      return <>
        <Card title="Design load on each step">
          <Scroll label="Power path"><ul className="tree">{roots.map(r => <Branch key={r.id} node={r} topology={t} scenario={scenario} selected={node.id} onSelect={setPicked} />)}</ul></Scroll>
        </Card>
        <Card title={node.name} aside={<State node={node} kw={node[scenario]} />}>
          <dl className="facts">
            <div><dt>Type</dt><dd>{kinds[node.kind]}{node.feed !== 'Shared' && `, feed ${node.feed}`}</dd></div>
            <div><dt>Rated capacity</dt><dd>{number(node.ratedCapacityKw)} kW</dd></div>
            {scenarios.map(([key, label]) => <div key={key}><dt>{label}</dt><dd>{node[key] == null ? 'No supply' : `${number(node[key], 2)} kW`}</dd></div>)}
            <div><dt>Measured now</dt><dd>{node.measured?.kw == null ? 'No meter here' : <>{number(node.measured.kw, 2)} kW <FreshBadge stale={node.measured.isStale} /><small>{ago(node.measured.observedAtUtc)}</small></>}</dd></div>
          </dl>
        </Card>
        <Card title="Room for more in each rack"><Scroll label="Room for more in each rack"><table>
          <thead><tr><th>Rack</th><th className="num">Design load</th><th className="num">Can add</th><th>What limits it</th></tr></thead>
          <tbody>{t.racks.map(r => <tr key={r.rackId}><th scope="row">{r.rack}</th><td className="num">{number(r.designKw, 2)} kW</td><td className="num">{number(r.headroomKw, 2)} kW</td><td>{r.limitedBy}</td></tr>)}</tbody>
        </table></Scroll>
        <p className="note">The amount a rack can add keeps every step within its rating, even with one feed lost. Racks share the UPSs, so using room in one can reduce it in others.</p>
        <details><summary>What this does not check</summary><ul>{t.notModelled.map(x => <li key={x}>{x}</li>)}</ul></details></Card>
      </>
    }}</Result>
  </>
}
