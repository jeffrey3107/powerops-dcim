import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { App } from '../App'

// Stands in for the server's hub, so tests can send messages and drop the connection.
const hub = vi.hoisted(() => ({ changed: (_: { type: string }) => {}, reconnecting: () => {}, reconnected: () => {}, watched: [] as string[], feedUp: true }))
vi.mock('@microsoft/signalr', () => {
  const connection = {
    state: 'Disconnected', on: (_: string, f: typeof hub.changed) => { hub.changed = f }, start: async () => {}, stop: async () => {},
    invoke: async (_: string, site: string) => { hub.watched.push(site); return hub.feedUp },
    onreconnecting: (f: () => void) => { hub.reconnecting = f }, onreconnected: (f: () => void) => { hub.reconnected = f },
  }
  class HubConnectionBuilder { withUrl() { return this } withAutomaticReconnect() { return this } configureLogging() { return this } build() { return connection } }
  return { HubConnectionBuilder, HubConnectionState: { Disconnected: 'Disconnected' }, LogLevel: { None: 6 } }
})

import { setApiUser, type Alert, type Forecast, type Overview, type RackDetail } from '../api'

const sites = [{ id: 'ott', name: 'Ottawa Lab', region: 'East', timezone: 'UTC' }, { id: 'wst', name: 'West Lab', region: 'West', timezone: 'UTC' }]
const now = new Date().toISOString()
const overview = (id: string, it: number, pue: number | null = 1.5, coverage = 1): Overview => ({
  site: sites.find(s => s.id === id)!, asOfUtc: now, facilityPower: { kw: it * 1.5, observedAtUtc: now, isStale: false }, itPower: { kw: it, observedAtUtc: now, isStale: false },
  energy: { fromUtc: now, toUtc: now, facilityKwh: 150, itKwh: pue ? 100 : null, pue, coverageRatio: coverage, isComplete: coverage >= 0.95 },
  capacity: { allocatedKw: 30, usableKw: 40, headroomKw: 10, basis: '' }, alerts: { open: 1, acknowledged: 0 }, freshness: { sensors: 12, stale: 0 },
})
const alert: Alert = { id: 'a1', siteId: 'ott', sensorId: 's1', summary: 'R02 inlet at or above 32 °C', severity: 'Critical', status: 'Open', firstSeenUtc: now, lastSeenUtc: now, lastValue: 34.5, unit: '°C', ticket: { number: 'SIM-1001', state: 'Open', failedAttempts: 0, lastError: null } }

type Handler = (url: string, init: RequestInit) => unknown
let handler: Handler
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status })
const base: Handler = url => {
  if (url.includes('/demo/users')) return [{ name: 'admin', role: 'Administrator' }, { name: 'viewer.west', role: 'Viewer' }]
  if (url.endsWith('/sites')) return sites
  if (url.includes('/ott/overview')) return overview('ott', 23.4)
  if (url.includes('/wst/overview')) return overview('wst', 18.1)
  if (url.includes('/energy')) return { summary: overview('ott', 1).energy, resolutionSeconds: 60, points: [{ atUtc: now, facilityKw: 30, itKw: 20 }] }
  if (url.includes('/events')) return [{ transition: 'Opened', timestampUtc: now, actor: 'system', reason: null }]
  if (url.includes('/alerts')) return { items: [alert], total: 1, pageNumber: 1, pageSize: 20 }
  throw new Error(`unexpected ${url}`)
}

function show(path: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}><App /></MemoryRouter></QueryClientProvider>)
}

beforeEach(() => {
  handler = base
  hub.feedUp = true
  setApiUser('admin')
  vi.stubGlobal('fetch', vi.fn(async (url: string, init: RequestInit) => {
    const result = handler(url, init)
    return result instanceof Response ? result : json(result)
  }))
})
afterEach(() => { vi.unstubAllGlobals() })

const tile = async (label: string) => (await screen.findByRole('heading', { name: label })).parentElement!

test('overview shows loading, then live values with units', async () => {
  show('/overview')
  expect(screen.getByRole('status')).toHaveTextContent('Loading')
  expect(await tile('IT power now')).toHaveTextContent('23.4 kW')
  expect(await tile('PUE')).toHaveTextContent('1.50')
})

test('PUE is unavailable without IT energy, and flagged when coverage is partial', async () => {
  handler = (url, init) => url.includes('/overview') ? overview('ott', 23.4, null, 0) : base(url, init)
  const first = show('/overview')
  expect(await tile('PUE')).toHaveTextContent('Unavailable')
  first.unmount()
  handler = (url, init) => url.includes('/overview') ? overview('ott', 23.4, 1.5, 0.6) : base(url, init)
  show('/overview')
  expect(await tile('PUE')).toHaveTextContent('Incomplete: 60% of the period measured')
})

test('switching site replaces the figures', async () => {
  show('/overview')
  await tile('IT power now')
  await userEvent.selectOptions(screen.getByLabelText('Site'), 'West Lab')
  await waitFor(async () => expect(await tile('IT power now')).toHaveTextContent('18.1 kW'))
})

test('an API failure is explained and can be retried', async () => {
  handler = (url, init) => url.includes('/overview') ? json({}, 503) : base(url, init)
  show('/overview')
  expect(await screen.findByRole('alert')).toHaveTextContent('The API is not responding')
  handler = base
  await userEvent.click(screen.getByRole('button', { name: 'Try again' }))
  expect(await tile('IT power now')).toHaveTextContent('23.4 kW')
})

test('acknowledging sends the note and shows the new status', async () => {
  let sent: unknown
  let status: Alert['status'] = 'Open'
  handler = (url, init) => {
    if (url.includes('/acknowledgements')) { sent = JSON.parse(String(init.body)); status = 'Acknowledged'; return { ...alert, status } }
    if (url.includes('/alerts?')) return { items: [{ ...alert, status }], total: 1, pageNumber: 1, pageSize: 20 }
    return base(url, init)
  }
  show('/alerts')
  await userEvent.click(await screen.findByRole('button', { name: alert.summary }))
  await userEvent.type(await screen.findByLabelText('Note (optional)'), 'On my way')
  await userEvent.click(screen.getByRole('button', { name: 'Acknowledge' }))
  expect(await screen.findByText(/stays active until readings return to normal/)).toBeInTheDocument()
  expect(sent).toEqual({ reason: 'On my way' })
  expect(within(screen.getByRole('table')).getByText('Acknowledged')).toBeInTheDocument()
})

test('a conflicting acknowledgement shows the reason', async () => {
  handler = (url, init) => url.includes('/acknowledgements') ? json({ detail: 'The alert changed while you were acknowledging it.' }, 409) : base(url, init)
  show('/alerts')
  await userEvent.click(await screen.findByRole('button', { name: alert.summary }))
  await userEvent.click(await screen.findByRole('button', { name: 'Acknowledge' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('The alert changed')
})

test('a viewer gets no acknowledge button or demo controls', async () => {
  show('/alerts')
  await screen.findByRole('button', { name: alert.summary })
  await userEvent.selectOptions(screen.getByLabelText('Demo user'), 'viewer.west')
  await userEvent.click(await screen.findByRole('button', { name: alert.summary }))
  expect(await screen.findByText(/Only operators and administrators/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Acknowledge' })).not.toBeInTheDocument()
  expect(screen.queryByRole('link', { name: 'Demo controls' })).not.toBeInTheDocument()
})

const rack: RackDetail = {
  id: 'r1', label: 'OTT-R01', room: 'Hall 1',
  placements: [{ id: 'p1', assetName: 'ott-srv-101', type: 'Server', startU: 1, heightU: 2, state: 'Occupied', ratedPowerKw: 0.9, reservedUntilUtc: null, reservedBy: null, reason: null }],
  capacity: { usableHeightU: 42, occupiedU: 2, reservedU: 0, freeU: 40, largestFreeBlockU: 40, occupiedKw: 0.9, reservedKw: 0, measured: { kw: 0.7, observedAtUtc: now, isStale: false },
    powerHeadroomKw: 9.1, powerLimitedBy: 'OTT R01 feed B when feed A is lost', coolingHeadroomKw: 11.1, weightKg: 28, maximumWeightKg: 900, notModelled: ['Cooling loads'] },
}
const racks: Handler = (url, init) => {
  if (url.includes('/ott/racks')) return { items: [{ id: 'r1', label: 'OTT-R01', room: 'Hall 1', ...rack.capacity, allocatedKw: 0.9, measuredKw: 0.7, measuredIsStale: false, feedCapacityKw: 10 }], total: 1, pageNumber: 1, pageSize: 25 }
  if (url.endsWith('/racks/r1')) return rack
  return base(url, init)
}

async function fillReservation() {
  await userEvent.click(await screen.findByRole('button', { name: 'Start at U10' }))
  expect(screen.getByLabelText('Lowest U')).toHaveValue(10)
  await userEvent.type(screen.getByLabelText('Equipment name'), 'new-srv')
  await userEvent.type(screen.getByLabelText('Reason'), 'Growth')
}

test('a refused reservation says why, and a retry after a lost response reuses its key', async () => {
  const keys: string[] = []
  const replies = [() => { throw new TypeError('network') }, () => json({ detail: 'U10 overlaps ott-srv-109 at U10.' }, 409), () => json({ id: 'p2' }, 201)]
  handler = (url, init) => {
    if (!url.endsWith('/reservations')) return racks(url, init)
    keys.push(new Headers(init.headers).get('Idempotency-Key')!)
    return replies[keys.length - 1]!()
  }
  show('/racks')
  await fillReservation()
  const submit = () => userEvent.click(screen.getByRole('button', { name: 'Reserve space' }))
  await submit()
  await screen.findByText('network')
  await submit()
  expect(await screen.findByText(/overlaps ott-srv-109/)).toBeInTheDocument()
  // Editing makes it a different request.
  await userEvent.click(screen.getByRole('button', { name: 'Start at U12' }))
  await submit()
  expect(await screen.findByText('Space reserved.')).toBeInTheDocument()
  expect(keys[1]).toBe(keys[0])
  expect(keys[2]).not.toBe(keys[0])
})

test('a live message refetches what it affects, and a dropped connection is shown and recovered', async () => {
  let kw = 23.4
  handler = (url, init) => url.includes('/ott/overview') ? overview('ott', kw) : base(url, init)
  show('/overview')
  expect(await screen.findByText('Live updates')).toBeInTheDocument()
  kw = 25.1
  act(() => hub.changed({ type: 'telemetry.updated' }))
  await waitFor(async () => expect(await tile('IT power now')).toHaveTextContent('25.1 kW'))

  act(() => hub.reconnecting())
  expect(screen.getByText(/Reconnecting/)).toBeInTheDocument()
  kw = 26.2
  hub.watched = []
  act(() => hub.reconnected())
  await waitFor(async () => expect(await tile('IT power now')).toHaveTextContent('26.2 kW'))
  // Groups do not survive a reconnect, so the site must be watched again.
  expect(hub.watched).toEqual(['ott'])
})

test('the power path shows a lost feed as having no supply and an overload in words', async () => {
  const node = (id: string, name: string, kind: string, feed: string, cap: number, loads: (number | null)[]) =>
    ({ id, name, kind, feed, rackId: null, rack: null, ratedCapacityKw: cap, normalKw: loads[0], feedALostKw: loads[1], feedBLostKw: loads[2], measured: null })
  handler = (url, init) => url.includes('/power-topology') ? {
    nodes: [node('u', 'Utility', 'Utility', 'Shared', 80, [12, 12, 12]), node('a', 'UPS A', 'Ups', 'A', 10, [6, null, 12]), node('b', 'UPS B', 'Ups', 'B', 10, [6, 12, null])],
    links: [{ sourceId: 'u', targetId: 'a', enabled: true }, { sourceId: 'u', targetId: 'b', enabled: true }], racks: [], notModelled: [],
  } : base(url, init)
  show('/power')
  expect(await screen.findByRole('button', { name: /UPS A/ })).toHaveTextContent('6.0 of 10 kW')
  await userEvent.selectOptions(screen.getByLabelText('Simulated condition'), 'Feed A lost')
  expect(screen.getByRole('button', { name: /UPS A/ })).toHaveTextContent('No supply')
  expect(screen.getByRole('button', { name: /UPS B/ })).toHaveTextContent('over capacity')
})

test('a viewer can see a rack but not reserve in it or open the audit', async () => {
  handler = (url, init) => url.includes('/demo/users') ? [{ name: 'admin', role: 'Viewer' }] : racks(url, init)
  show('/racks')
  expect(await screen.findByText(/Only capacity planners and administrators/)).toBeInTheDocument()
  expect(screen.getByText('ott-srv-101')).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Reserve space' })).not.toBeInTheDocument()
  expect(screen.queryByRole('link', { name: 'Audit' })).not.toBeInTheDocument()
})

test('when the server loses its feed, the page says so and polls until it returns', async () => {
  hub.feedUp = false
  show('/overview')
  expect(await screen.findByText(/checking every 5 s/)).toBeInTheDocument()
  act(() => hub.changed({ type: 'feed.up' }))
  expect(await screen.findByText('Live updates')).toBeInTheDocument()
  act(() => hub.changed({ type: 'feed.down' }))
  expect(await screen.findByText(/checking every 5 s/)).toBeInTheDocument()
})

test('the queue panel lists set-aside readings and sends them again', async () => {
  let dead = 1
  handler = (url, init) => {
    if (url.includes('/pipeline/replay')) { dead = 0; return { moved: 1 } }
    if (url.includes('/demo/pipeline')) return { usesBroker: true, brokerUp: true, waiting: 7, workers: 2, deadLetterCount: dead, deadLetters: dead ? [{ messageId: 'm1', reason: 'unknown sensor', failedAtUtc: now }] : [] }
    if (url.includes('/demo/simulator')) return { paused: false }
    return base(url, init)
  }
  show('/demo')
  expect(await screen.findByText('unknown sensor')).toBeInTheDocument()
  expect(screen.getByText('One active, the rest on standby')).toBeInTheDocument()
  await userEvent.click(screen.getByRole('button', { name: 'Try set-aside readings again' }))
  expect(await screen.findByText(/Sent 1 again/)).toBeInTheDocument()
  await waitFor(() => expect(screen.queryByText('unknown sensor')).not.toBeInTheDocument())
})

test('an alert shows its ticket, and why a ticket is late', async () => {
  show('/alerts')
  expect(await screen.findByText('SIM-1001 open')).toBeInTheDocument()
  cleanup()
  handler = (url, init) => url.includes('/alerts?')
    ? { items: [{ ...alert, ticket: { number: null, state: 'ToOpen', failedAttempts: 2, lastError: 'The ticketing system is not available.' } }], total: 1, pageNumber: 1, pageSize: 20 } : base(url, init)
  show('/alerts')
  expect(await screen.findByText('Opening, retrying')).toBeInTheDocument()
  await userEvent.click(screen.getByRole('button', { name: alert.summary }))
  expect(await screen.findByText(/Tried 2 times/)).toBeInTheDocument()
})

const forecast = (trend: Forecast['trend'], designKw = 29): Forecast => ({ days: [{ day: '2026-12-28', designKw, isSynthetic: true }, { day: '2026-12-29', designKw, isSynthetic: false }], usableKw: 40, minimumDays: 14, assumptions: [], trend })
const trend = { kwPerDay: 0.1, lineTodayKw: 29, fullOn: '2027-04-18', earliest: '2027-04-10', latest: '2027-04-27', rSquared: 0.98 }
test.each([
  ['a date', forecast(trend), /runs out around Apr.* 18, 2027/],
  ['too little history', forecast(null), /At least 14 days of history are needed for a forecast. There are 2/],
  ['no growth', forecast({ ...trend, kwPerDay: 0, fullOn: null }), /not growing/],
  ['already full', forecast({ ...trend, fullOn: '2026-12-29' }, 41), /already reached/],
])('the forecast explains %s and says which days are made up', async (_, data, text) => {
  handler = (url, init) => url.includes('/capacity-forecast') ? data : base(url, init)
  show('/forecast')
  expect(await screen.findByRole('heading', { name: text })).toBeInTheDocument()
  expect(screen.getByText(/1 of these 2 days are made-up demo data/)).toBeInTheDocument()
})

test('changing page names the tab and moves focus to the content', async () => {
  show('/overview')
  await tile('IT power now')
  await userEvent.click(screen.getByRole('link', { name: 'Alerts' }))
  await screen.findByRole('heading', { name: 'Alerts' })
  expect(document.title).toBe('Alerts | PowerOps DCIM')
  expect(screen.getByRole('main')).toHaveFocus()
})
