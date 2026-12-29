import { Suspense, lazy, type ComponentProps } from 'react'
import type * as Charts from './charts'

// The chart library is most of the download, so figures and tables appear first and charts follow.
const load = () => import('./charts')
const Power = lazy(() => load().then(m => ({ default: m.PowerChart })))
const SensorLine = lazy(() => load().then(m => ({ default: m.SensorChart })))
const ForecastLine = lazy(() => load().then(m => ({ default: m.ForecastChart })))
// The same height as a chart, so nothing moves when it arrives.
const waiting = <div className="chart quiet">Loading chart…</div>

export const PowerChart = (props: ComponentProps<typeof Charts.PowerChart>) => <Suspense fallback={waiting}><Power {...props} /></Suspense>
export const SensorChart = (props: ComponentProps<typeof Charts.SensorChart>) => <Suspense fallback={waiting}><SensorLine {...props} /></Suspense>
export const ForecastChart = (props: ComponentProps<typeof Charts.ForecastChart>) => <Suspense fallback={waiting}><ForecastLine {...props} /></Suspense>
