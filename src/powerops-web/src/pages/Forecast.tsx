import { useQuery } from '@tanstack/react-query'
import type { PageProps } from '../App'
import { api, type Forecast } from '../api'
import { ForecastChart } from '../LazyCharts'
import { useRefreshMs } from '../live'
import { Card, Result, day, number } from '../ui'

function headline({ days, trend, usableKw, minimumDays }: Forecast) {
  if (!trend) return `At least ${minimumDays} days of history are needed for a forecast. There are ${days.length}.`
  const now = days.at(-1)!
  if (now.designKw >= usableKw) return 'The design load has already reached usable capacity.'
  if (!trend.fullOn) return trend.kwPerDay <= 0 ? 'The design load is not growing, so no date is projected.' : 'At this pace, capacity lasts more than two years.'
  return `At this pace, usable capacity runs out around ${day(trend.fullOn)}.`
}

export function ForecastPage({ site }: PageProps) {
  const refetchInterval = useRefreshMs()
  const forecast = useQuery({ queryKey: ['forecast', site.id], queryFn: () => api.forecast(site.id), refetchInterval })
  return <>
    <h1>Capacity forecast</h1>
    <Result query={forecast}>{f => {
      const synthetic = f.days.filter(d => d.isSynthetic).length
      const t = f.trend
      return <>
        <Card title={headline(f)}>
          {synthetic > 0 && <p className="notice info">{synthetic} of these {f.days.length} days are made-up demo data. The app records one real value a day.</p>}
          <ForecastChart forecast={f} />
        </Card>
        <Card title="How this is worked out">
          <dl className="facts">
            <div><dt>Design load now</dt><dd>{number(f.days.at(-1)?.designKw)} of {number(f.usableKw)} kW</dd></div>
            {t && <div><dt>Average growth</dt><dd>{number(t.kwPerDay * 30)} kW a month</dd></div>}
            {t?.fullOn && <div><dt>If growth is a little faster or slower</dt><dd>{t.earliest && day(t.earliest)} to {t.latest ? day(t.latest) : 'no clear end'}</dd></div>}
            {t && <div><dt>Fit to the line</dt><dd>{number(t.rSquared, 3)}<small>1 means every day is on the line</small></dd></div>}
          </dl>
          <p>A straight line is fitted through the daily design loads by least squares, then extended until it meets usable capacity.</p>
          <ul>{f.assumptions.map(a => <li key={a}>{a}</li>)}</ul>
        </Card>
      </>
    }}</Result>
  </>
}
