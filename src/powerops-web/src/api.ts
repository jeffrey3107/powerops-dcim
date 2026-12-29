export type Role = 'Viewer' | 'Operator' | 'CapacityPlanner' | 'Administrator'
export type AlertStatus = 'Open' | 'Acknowledged' | 'Recovered'
export type Severity = 'Warning' | 'Critical'
export type AssetType = 'Server' | 'NetworkSwitch' | 'Storage'
export type AssetStatus = 'Healthy' | 'Degraded' | 'Offline'
export type Scenario = 'Breach' | 'Recover' | 'Stale' | 'Replay'

export interface Pipeline {
  usesBroker: boolean; brokerUp: boolean; waiting: number; workers: number; deadLetterCount: number
  deadLetters: { messageId: string | null; reason: string; failedAtUtc: string | null }[]
}
export interface DemoUser { name: string; role: Role }
export interface Site { id: string; name: string; region: string; timezone: string }
export interface Meter { kw: number | null; observedAtUtc: string | null; isStale: boolean }
export interface Energy {
  fromUtc: string; toUtc: string; facilityKwh: number | null; itKwh: number | null
  pue: number | null; coverageRatio: number; isComplete: boolean
}
export interface Overview {
  site: Site; asOfUtc: string; facilityPower: Meter; itPower: Meter; energy: Energy
  capacity: { allocatedKw: number; usableKw: number; headroomKw: number; basis: string }
  alerts: { open: number; acknowledged: number }
  freshness: { sensors: number; stale: number }
}
export interface EnergySeries { summary: Energy; resolutionSeconds: number; points: { atUtc: string; facilityKw: number | null; itKw: number | null }[] }
export interface Rack {
  id: string; label: string; room: string; usableHeightU: number; occupiedU: number; reservedU: number; freeU: number
  largestFreeBlockU: number; allocatedKw: number; measuredKw: number | null; measuredIsStale: boolean; feedCapacityKw: number | null
}
export interface Asset {
  id: string; externalId: string; name: string; type: AssetType; manufacturer: string; model: string; status: AssetStatus
  lifecycleState: string; ratedPowerKw: number; rack: string | null; startU: number | null; heightU: number | null
}
export interface Sensor {
  id: string; displayName: string; metricType: string; unit: string; value: number | null; observedAtUtc: string | null
  isStale: boolean; threshold: number | null; simulationMode: 'Normal' | 'Breach' | 'Suppressed'; protocol: 'Modbus' | 'Snmp' | 'Bacnet'
}
export interface TelemetrySeries {
  sensorId: string; displayName: string; unit: string; resolutionSeconds: number; threshold: number | null
  resetThreshold: number | null; points: { atUtc: string; average: number; minimum: number; maximum: number }[]
}
export interface Alert {
  id: string; siteId: string; sensorId: string; summary: string; severity: Severity; status: AlertStatus
  firstSeenUtc: string; lastSeenUtc: string; lastValue: number; unit: string; ticket: Ticket | null
}
export interface Ticket { number: string | null; state: 'ToOpen' | 'Open' | 'ToClose' | 'Closed'; failedAttempts: number; lastError: string | null }
export type TicketSystemMode = 'Working' | 'Down' | 'LosesReplies'
/** Days are plain dates such as 2026-12-29, without a time zone. */
export interface Forecast {
  days: { day: string; designKw: number; isSynthetic: boolean }[]; usableKw: number; minimumDays: number; assumptions: string[]
  trend: { kwPerDay: number; lineTodayKw: number; fullOn: string | null; earliest: string | null; latest: string | null; rSquared: number } | null
}
export interface AlertEvent { transition: string; timestampUtc: string; actor: string; reason: string | null }
export interface Placement {
  id: string; assetName: string; type: AssetType; startU: number; heightU: number; state: 'Occupied' | 'Reserved'; ratedPowerKw: number
  reservedUntilUtc: string | null; reservedBy: string | null; reason: string | null
}
export interface RackDetail {
  id: string; label: string; room: string; placements: Placement[]
  capacity: {
    usableHeightU: number; occupiedU: number; reservedU: number; freeU: number; largestFreeBlockU: number; occupiedKw: number; reservedKw: number
    measured: Meter; powerHeadroomKw: number; powerLimitedBy: string; coolingHeadroomKw: number; weightKg: number; maximumWeightKg: number; notModelled: string[]
  }
}
export interface ReserveRequest { name: string; type: AssetType; startU: number; heightU: number; ratedPowerKw: number; weightKg: number; holdDays: number; reason: string }
export interface TopologyNode {
  id: string; name: string; kind: 'Utility' | 'Ups' | 'Pdu' | 'Branch' | 'RackFeed'; feed: 'Shared' | 'A' | 'B'; rackId: string | null; rack: string | null
  ratedCapacityKw: number; normalKw: number | null; feedALostKw: number | null; feedBLostKw: number | null; measured: Meter | null
}
export interface Topology {
  nodes: TopologyNode[]; links: { sourceId: string; targetId: string; enabled: boolean }[]
  racks: { rackId: string; rack: string; designKw: number; headroomKw: number; limitedBy: string }[]; notModelled: string[]
}
export interface AuditRecord { id: number; timestampUtc: string; actor: string; action: string; resource: string; details: string | null; correlationId: string }
export interface Page<T> { items: T[]; total: number; pageNumber: number; pageSize: number }
export interface CursorPage<T> { items: T[]; nextCursor: string | null }

export class ApiError extends Error {
  constructor(readonly status: number, message: string) { super(message) }
}

let currentUser = 'admin'
export const setApiUser = (name: string) => { currentUser = name }

async function request<T>(path: string, init?: { method: string; body?: unknown; headers?: Record<string, string> }): Promise<T> {
  const response = await fetch(`/api/v1${path}`, {
    method: init?.method ?? 'GET',
    headers: { 'X-Demo-User': currentUser, ...(init?.body !== undefined && { 'Content-Type': 'application/json' }), ...init?.headers },
    body: init?.body === undefined ? undefined : JSON.stringify(init.body),
  })
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { detail?: string; title?: string } | null
    const fallback = response.status === 403 ? 'Your role does not allow this.' : 'The API is not responding. Check that it is running.'
    throw new ApiError(response.status, problem?.detail ?? (response.status >= 500 || response.status === 403 ? fallback : problem?.title ?? fallback))
  }
  return (response.status === 204 ? undefined : await response.json()) as T
}

const query = (params: Record<string, string | number | undefined>) =>
  new URLSearchParams(Object.entries(params).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)])).toString()

const range = (hours: number) => {
  const to = new Date()
  return { from: new Date(to.getTime() - hours * 3_600_000).toISOString(), to: to.toISOString() }
}

export const api = {
  users: () => request<DemoUser[]>('/demo/users'),
  sites: () => request<Site[]>('/sites'),
  overview: (siteId: string, hours: number) => request<Overview>(`/sites/${siteId}/overview?${query(range(hours))}`),
  energy: (siteId: string, hours: number) => request<EnergySeries>(`/sites/${siteId}/energy?${query(range(hours))}`),
  racks: (siteId: string) => request<Page<Rack>>(`/sites/${siteId}/racks`),
  rack: (id: string) => request<RackDetail>(`/racks/${id}`),
  topology: (siteId: string) => request<Topology>(`/sites/${siteId}/power-topology`),
  forecast: (siteId: string) => request<Forecast>(`/sites/${siteId}/capacity-forecast`),
  reserve: (rackId: string, body: ReserveRequest, key: string) => request<{ id: string }>(`/racks/${rackId}/reservations`, { method: 'POST', body, headers: { 'Idempotency-Key': key } }),
  cancelReservation: (id: string) => request<void>(`/reservations/${id}`, { method: 'DELETE' }),
  audit: (p: { siteId: string; action?: string; page?: number }) => request<Page<AuditRecord>>(`/audit?${query({ ...p, pageSize: 20 })}`),
  sensors: (siteId: string) => request<Sensor[]>(`/sites/${siteId}/sensors`),
  telemetry: (sensorId: string, hours: number) => request<TelemetrySeries>(`/sensors/${sensorId}/telemetry?${query(range(hours))}`),
  assets: (p: { siteId: string; cursor?: string; search?: string; type?: string; status?: string }) => request<CursorPage<Asset>>(`/assets?${query({ ...p, limit: 15 })}`),
  alerts: (p: { siteId: string; status?: string; severity?: string; page?: number }) => request<Page<Alert>>(`/alerts?${query({ ...p, pageSize: 20 })}`),
  alertEvents: (id: string) => request<AlertEvent[]>(`/alerts/${id}/events`),
  acknowledge: (id: string, reason: string) => request<Alert>(`/alerts/${id}/acknowledgements`, { method: 'POST', body: { reason } }),
  scenario: (sensorId: string, scenario: Scenario) => request<{ message: string }>('/demo/scenarios', { method: 'POST', body: { sensorId, scenario } }),
  simulator: () => request<{ paused: boolean }>('/demo/simulator'),
  ticketSystem: () => request<{ mode: TicketSystemMode }>('/demo/ticket-system'),
  setTicketSystem: (mode: TicketSystemMode) => request<{ mode: TicketSystemMode }>('/demo/ticket-system', { method: 'PUT', body: { mode } }),
  pipeline: () => request<Pipeline>('/demo/pipeline'),
  sendInvalidReading: () => request<void>('/demo/pipeline/invalid-reading', { method: 'POST' }),
  replayDeadLetters: () => request<{ moved: number }>('/demo/pipeline/replay', { method: 'POST' }),
  setSimulator: (paused: boolean) => request<{ paused: boolean }>('/demo/simulator', { method: 'PUT', body: { paused } }),
}
