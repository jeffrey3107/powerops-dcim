import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Fragment, useState } from 'react'
import type { PageProps } from '../App'
import { api, type Alert, type Ticket } from '../api'
import { useRefreshMs } from '../live'
import { AlertBadge, Badge, Card, Result, Scroll, Select, SeverityBadge, dateTime, number } from '../ui'

function TicketBadge({ ticket: t }: { ticket: Ticket | null }) {
  if (!t) return <>None</>
  if (t.state === 'Open') return <Badge tone="warning">{t.number} open</Badge>
  if (t.state === 'Closed') return <Badge tone="good">{t.number} closed</Badge>
  const doing = t.state === 'ToOpen' || !t.number ? 'Opening' : `Closing ${t.number}`
  return <Badge tone="muted">{doing}{t.failedAttempts > 0 && ', retrying'}</Badge>
}

function Detail({ alert, canAcknowledge }: { alert: Alert; canAcknowledge: boolean }) {
  const client = useQueryClient()
  const [reason, setReason] = useState('')
  const events = useQuery({ queryKey: ['alert-events', alert.id, alert.status], queryFn: () => api.alertEvents(alert.id) })
  const acknowledge = useMutation({
    mutationFn: () => api.acknowledge(alert.id, reason),
    // Also refetch after a conflict, because it means someone else changed the alert.
    onSettled: () => Promise.all(['alerts', 'overview', 'alert-events'].map(key => client.invalidateQueries({ queryKey: [key] }))),
  })
  return <div className="detail">
    <Result query={events}>{list => <ol className="history">{list.map(e => <li key={e.timestampUtc + e.transition}>
      <strong>{e.transition}</strong> by {e.actor}, {dateTime(e.timestampUtc)}{e.reason && <p>{e.reason}</p>}</li>)}</ol>}</Result>
    {alert.ticket?.lastError && <p className="note">{alert.ticket.lastError} Tried {alert.ticket.failedAttempts} {alert.ticket.failedAttempts === 1 ? 'time' : 'times'}, and it will keep trying. No second ticket is created.</p>}
    {acknowledge.isError && <p className="notice" role="alert">{acknowledge.error.message}</p>}
    {alert.status === 'Open' && (canAcknowledge
      ? <form onSubmit={e => { e.preventDefault(); acknowledge.mutate() }}>
          <label className="field grow"><span>Note (optional)</span><input value={reason} maxLength={500} onChange={e => setReason(e.target.value)} placeholder="What are you doing about it?" /></label>
          <button className="primary" disabled={acknowledge.isPending}>{acknowledge.isPending ? 'Acknowledging…' : 'Acknowledge'}</button>
        </form>
      : <p className="note">Only operators and administrators can acknowledge alerts.</p>)}
    {alert.status === 'Acknowledged' && <p className="note">Someone is on it. The alert stays active until readings return to normal.</p>}
  </div>
}

export function AlertsPage({ site, role }: PageProps) {
  const refetchInterval = useRefreshMs()
  const [status, setStatus] = useState('')
  const [severity, setSeverity] = useState('')
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState('')
  const alerts = useQuery({ queryKey: ['alerts', site.id, status, severity, page], queryFn: () => api.alerts({ siteId: site.id, status, severity, page }), refetchInterval })
  const filter = (set: (v: string) => void) => (v: string) => { set(v); setPage(1) }
  return <>
    <h1>Alerts</h1>
    <div className="filters">
      <Select label="Status" value={status} onChange={filter(setStatus)} options={[['', 'All statuses'], ['Open', 'Open'], ['Acknowledged', 'Acknowledged'], ['Recovered', 'Recovered']]} />
      <Select label="Severity" value={severity} onChange={filter(setSeverity)} options={[['', 'All severities'], ['Critical', 'Critical'], ['Warning', 'Warning']]} />
    </div>
    <Card title={`Alerts at ${site.name}`}><Result query={alerts}>{data => data.items.length === 0 ? <p className="quiet">No alerts match these filters.</p> : <>
      <Scroll label="Alerts"><table>
        <thead><tr><th>Alert</th><th>Severity</th><th>Status</th><th>Ticket</th><th className="num">Last value</th><th>First seen</th><th>Last seen</th></tr></thead>
        <tbody>{data.items.map(a => <Fragment key={a.id}>
          <tr><th scope="row"><button className="link" aria-expanded={open === a.id} onClick={() => setOpen(open === a.id ? '' : a.id)}>{a.summary}</button></th>
            <td><SeverityBadge value={a.severity} /></td><td><AlertBadge value={a.status} /></td><td><TicketBadge ticket={a.ticket} /></td><td className="num">{number(a.lastValue)} {a.unit}</td>
            <td>{dateTime(a.firstSeenUtc)}</td><td>{dateTime(a.lastSeenUtc)}</td></tr>
          {open === a.id && <tr><td colSpan={7}><Detail alert={a} canAcknowledge={role === 'Operator' || role === 'Administrator'} /></td></tr>}
        </Fragment>)}</tbody></table></Scroll>
      {data.total > data.pageSize && <div className="pager"><button disabled={page === 1} onClick={() => setPage(page - 1)}>Previous</button>
        <span>Page {page} of {Math.ceil(data.total / data.pageSize)}</span><button disabled={page * data.pageSize >= data.total} onClick={() => setPage(page + 1)}>Next</button></div>}
    </>}</Result></Card>
  </>
}
