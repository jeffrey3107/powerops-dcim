import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { PageProps } from '../App'
import { api, type Scenario, type TicketSystemMode } from '../api'
import { useRefreshMs } from '../live'
import { Badge, Card, Result, Scroll, Select, dateTime, number } from '../ui'

function PipelineCard() {
  const client = useQueryClient()
  const refetch = () => client.invalidateQueries({ queryKey: ['pipeline'] })
  // The queue moves faster than page data and has no live message of its own.
  const pipeline = useQuery({ queryKey: ['pipeline'], queryFn: api.pipeline, refetchInterval: 3_000 })
  const sendInvalid = useMutation({ mutationFn: api.sendInvalidReading, onSettled: refetch })
  const replay = useMutation({ mutationFn: api.replayDeadLetters, onSettled: refetch })
  const error = sendInvalid.error ?? replay.error
  return <Card title="Telemetry queue"><Result query={pipeline}>{p => !p.usesBroker
    ? <p className="note">Running without RabbitMQ. Readings are processed inside the API.</p>
    : <>
      <div className="line">{!p.brokerUp ? <Badge tone="critical">RabbitMQ is down</Badge> : p.workers === 0 ? <Badge tone="warning">No worker running</Badge> : <Badge tone="good">Running</Badge>}</div>
      {!p.brokerUp ? <p className="note">The collector keeps readings for up to 10 minutes and sends them when the broker returns.</p> : <>
        <dl className="facts">
          <div><dt>Waiting</dt><dd>{number(p.waiting, 0)}</dd></div>
          <div><dt>Workers</dt><dd>{p.workers}<small>{p.workers > 1 ? 'One active, the rest on standby' : 'One reads at a time'}</small></dd></div>
          <div><dt>Set aside</dt><dd>{number(p.deadLetterCount, 0)}<small>Readings that could not be used</small></dd></div>
        </dl>
        {p.deadLetters.length > 0 && <ul className="rows">{p.deadLetters.map((d, i) => <li key={i}><div><strong>{d.reason}</strong><small>{d.failedAtUtc && dateTime(d.failedAtUtc)}</small></div></li>)}</ul>}
        <div className="actions"><button disabled={sendInvalid.isPending} onClick={() => sendInvalid.mutate()}>Send an invalid reading</button>
          <button disabled={replay.isPending || p.deadLetterCount === 0} onClick={() => replay.mutate()}>Try set-aside readings again</button></div>
      </>}
      <div aria-live="polite">{error && <p className="notice">{error.message}</p>}{replay.isSuccess && !error && <p className="notice ok">Sent {replay.data.moved} again. Any that still fail will return here.</p>}</div>
    </>}</Result></Card>
}

const modes: [TicketSystemMode, string][] = [['Working', 'Working'], ['Down', 'Down'], ['LosesReplies', 'Creates tickets but loses the reply']]

function TicketSystemCard() {
  const client = useQueryClient()
  const system = useQuery({ queryKey: ['ticket-system'], queryFn: api.ticketSystem })
  const set = useMutation({ mutationFn: api.setTicketSystem, onSuccess: data => client.setQueryData(['ticket-system'], data) })
  return <Card title="Ticketing system"><Result query={system}>{s => <>
    <Select label="Simulated condition" value={s.mode} onChange={v => set.mutate(v as TicketSystemMode)} options={modes} />
    <p className="note">Each alert opens one ticket and closes it on recovery. Failed calls are retried with the same reference, so a lost reply never makes a second ticket.</p>
    {set.isError && <p className="notice" role="alert">{set.error.message}</p>}</>}</Result></Card>
}

export function DemoPage({ site }: PageProps) {
  const refetchInterval = useRefreshMs()
  const client = useQueryClient()
  const sensors = useQuery({ queryKey: ['sensors', site.id], queryFn: () => api.sensors(site.id), refetchInterval })
  const simulator = useQuery({ queryKey: ['simulator'], queryFn: api.simulator })
  const toggle = useMutation({ mutationFn: api.setSimulator, onSuccess: data => client.setQueryData(['simulator'], data) })
  const run = useMutation({
    mutationFn: (v: { id: string; scenario: Scenario }) => api.scenario(v.id, v.scenario),
    onSuccess: () => client.invalidateQueries({ queryKey: ['sensors'] }),
  })
  const act = (id: string, scenario: Scenario, label: string, name: string) =>
    <button disabled={run.isPending} aria-label={`${label}: ${name}`} onClick={() => run.mutate({ id, scenario })}>{label}</button>
  return <>
    <h1>Demo controls</h1>
    <p className="note">These change the simulator only. A breach opens an alert after 3 readings, about 15 seconds. A silent sensor turns stale after 2 minutes.</p>
    <Card title="Simulator"><Result query={simulator}>{s => <div className="line">
      {s.paused ? <Badge tone="muted">Paused</Badge> : <Badge tone="good">Running</Badge>}
      <button disabled={toggle.isPending} onClick={() => toggle.mutate(!s.paused)}>{s.paused ? 'Start simulator' : 'Pause simulator'}</button></div>}</Result>
      {toggle.isError && <p className="notice" role="alert">{toggle.error.message}</p>}</Card>
    <PipelineCard />
    <TicketSystemCard />
    <Card title={`Sensors with alert rules at ${site.name}`}>
      <div aria-live="polite">{run.isSuccess && <p className="notice ok">{run.data.message}</p>}{run.isError && <p className="notice">{run.error.message}</p>}</div>
      <Result query={sensors}>{list => <Scroll label="Sensors with alert rules"><table>
        <thead><tr><th>Sensor</th><th className="num">Last value</th><th className="num">Threshold</th><th>Simulating</th><th>Actions</th></tr></thead>
        <tbody>{list.filter(s => s.threshold != null).map(s => <tr key={s.id}><th scope="row">{s.displayName}</th>
          <td className="num">{s.value == null ? 'None' : `${number(s.value)} ${s.unit}`}</td><td className="num">{s.threshold} {s.unit}</td>
          <td>{s.simulationMode === 'Breach' ? <Badge tone="critical">Breach</Badge> : s.simulationMode === 'Suppressed' ? <Badge tone="warning">Silent</Badge> : <Badge tone="good">Normal</Badge>}</td>
          <td><div className="actions">{s.simulationMode === 'Normal'
            ? <>{act(s.id, 'Breach', 'Start breach', s.displayName)}{act(s.id, 'Stale', 'Stop reporting', s.displayName)}</>
            : act(s.id, 'Recover', 'Return to normal', s.displayName)}{act(s.id, 'Replay', 'Resend last reading', s.displayName)}</div></td></tr>)}</tbody>
      </table></Scroll>}</Result>
    </Card>
  </>
}
