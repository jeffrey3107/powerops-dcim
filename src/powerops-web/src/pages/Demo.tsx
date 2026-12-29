import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import type { PageProps } from '../App'
import { api, type Scenario } from '../api'
import { useRefreshMs } from '../live'
import { Badge, Card, Result, number } from '../ui'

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
    <Card title={`Sensors with alert rules at ${site.name}`}>
      <div aria-live="polite">{run.isSuccess && <p className="notice ok">{run.data.message}</p>}{run.isError && <p className="notice">{run.error.message}</p>}</div>
      <Result query={sensors}>{list => <div className="scroll"><table>
        <thead><tr><th>Sensor</th><th className="num">Last value</th><th className="num">Threshold</th><th>Simulating</th><th>Actions</th></tr></thead>
        <tbody>{list.filter(s => s.threshold != null).map(s => <tr key={s.id}><th scope="row">{s.displayName}</th>
          <td className="num">{s.value == null ? 'None' : `${number(s.value)} ${s.unit}`}</td><td className="num">{s.threshold} {s.unit}</td>
          <td>{s.simulationMode === 'Breach' ? <Badge tone="critical">Breach</Badge> : s.simulationMode === 'Suppressed' ? <Badge tone="warning">Silent</Badge> : <Badge tone="good">Normal</Badge>}</td>
          <td><div className="actions">{s.simulationMode === 'Normal'
            ? <>{act(s.id, 'Breach', 'Start breach', s.displayName)}{act(s.id, 'Stale', 'Stop reporting', s.displayName)}</>
            : act(s.id, 'Recover', 'Return to normal', s.displayName)}{act(s.id, 'Replay', 'Resend last reading', s.displayName)}</div></td></tr>)}</tbody>
      </table></div>}</Result>
    </Card>
  </>
}
