import { CartesianGrid, Legend, Line, LineChart, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { EnergySeries, Forecast, TelemetrySeries } from './api'
import { Scroll, clock, dateTime, day, number } from './ui'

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
    <details><summary>Show as a table</summary><Scroll label="Power readings" short><table>
      <thead><tr><th>Time</th><th className="num">Facility kW</th><th className="num">IT kW</th></tr></thead>
      <tbody>{series.points.map(p => <tr key={p.atUtc}><td>{dateTime(p.atUtc)}</td>
        <td className="num">{p.facilityKw == null ? 'No data' : number(p.facilityKw)}</td><td className="num">{p.itKw == null ? 'No data' : number(p.itKw)}</td></tr>)}</tbody>
    </table></Scroll></details>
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
    <details><summary>Show as a table</summary><Scroll label="Sensor readings" short><table>
      <thead><tr><th>Time</th><th className="num">Average</th><th className="num">Minimum</th><th className="num">Maximum</th></tr></thead>
      <tbody>{series.points.map(p => <tr key={p.atUtc}><td>{dateTime(p.atUtc)}</td><td className="num">{number(p.average)}</td>
        <td className="num">{number(p.minimum)}</td><td className="num">{number(p.maximum)}</td></tr>)}</tbody>
    </table></Scroll></details>
  </>
}

const DAY_MS = 86_400_000

/** Even steps from zero to just above the highest value. */
function evenSteps(highest: number) {
  const step = 10 ** Math.floor(Math.log10(Math.max(highest, 1)))
  return Array.from({ length: Math.ceil(highest * 1.1 / step) + 1 }, (_, i) => i * step)
}

function firstOfMonths(from: number, to: number) {
  const start = new Date(from)
  const months: number[] = []
  for (let m = 1, at = 0; (at = Date.UTC(start.getUTCFullYear(), start.getUTCMonth() + m, 1)) <= to; m++) months.push(at)
  return months
}

export function ForecastChart({ forecast: { days, trend, usableKw } }: { forecast: Forecast }) {
  const data: { at: number; actual?: number; line?: number }[] = days.map(d => ({ at: Date.parse(d.day), actual: d.designKw }))
  const last = data.at(-1)
  if (trend && last) {
    // Up to the limit plus a little, or three months ahead when no date is known.
    const ahead = trend.fullOn ? Math.max(14, Math.round((Date.parse(trend.fullOn) - last.at) / DAY_MS) + 14) : 90
    last.line = trend.lineTodayKw
    for (let d = 7; d < ahead + 7; d += 7) data.push({ at: last.at + d * DAY_MS, line: trend.lineTodayKw + trend.kwPerDay * d })
  }
  const steps = evenSteps(Math.max(usableKw, ...data.map(d => Math.max(d.actual ?? 0, d.line ?? 0))))
  return <>
    <div className="chart" role="img" aria-label="Design load per day and the projected line, against usable capacity. The recorded values are in the table below.">
      <ResponsiveContainer>
        <LineChart data={data} margin={{ top: 16, right: 16, bottom: 0, left: 0 }}>
          <CartesianGrid vertical={false} stroke="var(--grid)" />
          <XAxis dataKey="at" type="number" scale="time" domain={['dataMin', 'dataMax']} ticks={firstOfMonths(data[0]?.at ?? 0, data.at(-1)?.at ?? 0)} tickFormatter={v => day(Number(v))} minTickGap={56} {...axis} />
          <YAxis unit=" kW" width={64} domain={[0, steps.at(-1)!]} ticks={steps} interval={0} {...axis} axisLine={false} />
          <Tooltip {...tooltip} labelFormatter={v => day(Number(v))} formatter={v => `${number(Number(v))} kW`} />
          <Legend iconType="plainline" formatter={text => <span className="legend">{text}</span>} />
          <ReferenceLine y={usableKw} stroke="var(--ink-2)" strokeWidth={1.5} strokeDasharray="6 4"
            label={{ value: `Usable capacity ${number(usableKw, 0)} kW`, position: 'insideTopLeft', fill: 'var(--ink-2)', fontSize: 12, dy: -18 }} />
          <Line {...line} dataKey="actual" name="Design load" stroke="var(--series-1)" />
          {trend && <Line {...line} dataKey="line" name="Projected" stroke="var(--series-1)" strokeDasharray="2 5" />}
        </LineChart>
      </ResponsiveContainer>
    </div>
    <details><summary>Show as a table</summary><Scroll label="Design load per day" short><table>
      <thead><tr><th>Day</th><th className="num">Design load</th><th>Source</th></tr></thead>
      <tbody>{days.toReversed().map(d => <tr key={d.day}><td>{day(d.day)}</td><td className="num">{number(d.designKw, 2)} kW</td><td>{d.isSynthetic ? 'Demo data' : 'Recorded'}</td></tr>)}</tbody>
    </table></Scroll></details>
  </>
}
