import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { PageProps } from '../App'
import { api } from '../api'
import { useRefreshMs } from '../live'
import { Card, Result, Scroll, Select, dateTime } from '../ui'

const actions: Record<string, string> = {
  'alert.acknowledge': 'Acknowledged an alert', 'reservation.created': 'Reserved rack space', 'reservation.cancelled': 'Cancelled a reservation',
  'reservation.expired': 'Reservation expired', 'demo.breach': 'Started a breach', 'demo.recover': 'Returned a sensor to normal',
  'demo.stale': 'Stopped a sensor reporting', 'demo.replay': 'Resent a reading',
}

export function AuditPage({ site }: PageProps) {
  const refetchInterval = useRefreshMs()
  const [action, setAction] = useState('')
  const [page, setPage] = useState(1)
  const audit = useQuery({ queryKey: ['audit', site.id, action, page], queryFn: () => api.audit({ siteId: site.id, action, page }), refetchInterval })
  return <>
    <h1>Audit</h1>
    <div className="filters"><Select label="Activity" value={action} onChange={v => { setAction(v); setPage(1) }}
      options={[['', 'All activity'], ['reservation', 'Reservations'], ['alert', 'Alerts'], ['demo', 'Demo controls']]} /></div>
    <Card title={`Changes at ${site.name}`}><Result query={audit}>{data => data.items.length === 0 ? <p className="quiet">Nothing has been recorded yet.</p> : <>
      <Scroll label="Audit records"><table>
        <thead><tr><th>When</th><th>Who</th><th>What</th><th>Details</th><th>Resource and request</th></tr></thead>
        <tbody>{data.items.map(a => <tr key={a.id}><td className="nowrap">{dateTime(a.timestampUtc)}</td><td>{a.actor}</td><td>{actions[a.action] ?? a.action}</td>
          <td>{a.details ?? <span className="quiet">None</span>}</td><td><small>{a.resource}</small><small>Request {a.correlationId}</small></td></tr>)}</tbody>
      </table></Scroll>
      {data.total > data.pageSize && <div className="pager"><button disabled={page === 1} onClick={() => setPage(page - 1)}>Previous</button>
        <span>Page {page} of {Math.ceil(data.total / data.pageSize)}</span><button disabled={page * data.pageSize >= data.total} onClick={() => setPage(page + 1)}>Next</button></div>}
    </>}</Result></Card>
  </>
}
