import { CartesianGrid, Legend, Line, LineChart, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { EnergySeries, TelemetrySeries } from './api'
import { clock, dateTime, number } from './ui'

const axis = { stroke: 'var(--grid)', tick: { fill: 'var(--ink-2)', fontSize: 12 }, tickLine: false } as const
const tooltip = {
  contentStyle: { background: 'var(--surface)', border: '1px solid var(--grid)', borderRadius: 6, color: 'var(--ink)' },
  itemStyle: { color: 'var(--ink)' }, labelStyle: { color: 'var(--ink-2)' }, cursor: { stroke: 'var(--ink-2)', strokeWidth: 1 },
}
const line = { type: 'linear', strokeWidth: 2, dot: false, isAnimationActive: false, connectNulls: false, activeDot: { r: 4, stroke: 'var(--surface)', strokeWidth: 2 } } as const

export function PowerChart({ series }: { series: EnergySeries }) {
  return <>
    <div className="chart" role="img" aria-label="Facility and IT power in kilowatts over the selected period. The same values are in the table below.">
      <ResponsiveContainer>
        <LineChart data={series.points} margin={{ top: 8, right: 16, bottom: 0, left: 0 }}>
          <CartesianGrid vertical={false} stroke="var(--grid)" />
          <XAxis dataKey="atUtc" tickFormatter={clock} minTickGap={48} {...axis} />
          <YAxis unit=" kW" width={64} domain={[0, 'auto']} {...axis} axisLine={false} />
          <Tooltip {...tooltip} labelFormatter={v => dateTime(String(v))} formatter={v => `${number(Number(v))} kW`} />
          <Legend iconType="plainline" formatter={text => <span className="legend">{text}</span>} />
          <Line {...line} dataKey="facilityKw" name="Facility power" stroke="var(--series-1)" />
          <Line {...line} dataKey="itKw" name="IT power" stroke="var(--series-2)" />
        </LineChart>
      </ResponsiveContainer>
    </div>
    <details><summary>Show as a table</summary><div className="scroll short"><table>
      <thead><tr><th>Time</th><th className="num">Facility kW</th><th className="num">IT kW</th></tr></thead>
      <tbody>{series.points.map(p => <tr key={p.atUtc}><td>{dateTime(p.atUtc)}</td>
        <td className="num">{p.facilityKw == null ? 'No data' : number(p.facilityKw)}</td><td className="num">{p.itKw == null ? 'No data' : number(p.itKw)}</td></tr>)}</tbody>
    </table></div></details>
  </>
}

export function SensorChart({ series }: { series: TelemetrySeries }) {
  if (series.points.length === 0) return <p className="quiet">No readings in this period.</p>
  // Put gaps back in, so missing data is not drawn as a straight line.
  const step = series.resolutionSeconds * 1000
  const data: { atUtc: string; average: number | null }[] = []
  for (const p of series.points) {
    const last = data.at(-1)
    if (last && Date.parse(p.atUtc) - Date.parse(last.atUtc) > step * 2)
      data.push({ atUtc: new Date(Date.parse(last.atUtc) + step).toISOString(), average: null })
    data.push(p)
  }
  return <>
    <div className="chart" role="img" aria-label={`${series.displayName} in ${series.unit} over the selected period. The same values are in the table below.`}>
      <ResponsiveContainer>
        <LineChart data={data} margin={{ top: 16, right: 16, bottom: 0, left: 0 }}>
          <CartesianGrid vertical={false} stroke="var(--grid)" />
          <XAxis dataKey="atUtc" tickFormatter={clock} minTickGap={48} {...axis} />
          <YAxis unit={` ${series.unit}`} width={64} {...axis} axisLine={false} allowDecimals={false}
            domain={[(min: number) => Math.floor((min - 1) / 5) * 5, (max: number) => Math.ceil((Math.max(max, series.threshold ?? max) + 1) / 5) * 5]} />
          <Tooltip {...tooltip} labelFormatter={v => dateTime(String(v))} formatter={v => `${number(Number(v))} ${series.unit}`} />
          {series.threshold != null && <ReferenceLine y={series.threshold} stroke="var(--ink-2)" strokeWidth={1.5} strokeDasharray="6 4"
            label={{ value: `Alert threshold ${series.threshold} ${series.unit}`, position: 'insideTopLeft', fill: 'var(--ink-2)', fontSize: 12, dy: -18 }} />}
          <Line {...line} dataKey="average" name={series.displayName} stroke="var(--series-1)" />
        </LineChart>
      </ResponsiveContainer>
    </div>
    <details><summary>Show as a table</summary><div className="scroll short"><table>
      <thead><tr><th>Time</th><th className="num">Average</th><th className="num">Minimum</th><th className="num">Maximum</th></tr></thead>
      <tbody>{series.points.map(p => <tr key={p.atUtc}><td>{dateTime(p.atUtc)}</td><td className="num">{number(p.average)}</td>
        <td className="num">{number(p.minimum)}</td><td className="num">{number(p.maximum)}</td></tr>)}</tbody>
    </table></div></details>
  </>
}
