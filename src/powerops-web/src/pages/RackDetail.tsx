import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useRef, useState } from 'react'
import { api, type AssetType, type Placement, type RackDetail, type ReserveRequest } from '../api'
import { useRefreshMs } from '../live'
import { Card, Result, Select, dateTime, number } from '../ui'

const range = (startU: number, heightU: number) => heightU > 1 ? `U${startU}–${startU + heightU - 1}` : `U${startU}`

const blank = { name: '', type: 'Server' as AssetType, startU: '', heightU: '1', ratedPowerKw: '0.5', weightKg: '20', holdDays: '14', reason: '' }
type Form = typeof blank

function Elevation({ rack, form, onPick }: { rack: RackDetail; form?: Form; onPick?: (u: number) => void }) {
  const height = rack.capacity.usableHeightU
  // U1 is at the bottom of a rack and grid rows count from the top.
  const row = (startU: number, heightU: number) => ({ gridRow: `${height - startU - heightU + 2} / span ${heightU}` })
  const taken = new Set(rack.placements.flatMap(p => Array.from({ length: p.heightU }, (_, i) => p.startU + i)))
  const [start, size] = [Number(form?.startU), Number(form?.heightU)]
  const units = Array.from({ length: height }, (_, i) => height - i)
  return <div className="rack" role="group" aria-label={`${rack.label} from U${height} at the top to U1`}>
    {units.map(u => <span key={u} className="u" style={row(u, 1)} aria-hidden="true">{u}</span>)}
    {units.filter(u => !taken.has(u)).map(u => {
      const chosen = start > 0 && u >= start && u < start + size
      // The start field does the same job from the keyboard, so 42 tab stops are not needed.
      return onPick ? <button key={u} type="button" tabIndex={-1} className={`free ${chosen ? 'chosen' : ''}`} style={row(u, 1)} aria-label={`Start at U${u}`} onClick={() => onPick(u)}>{chosen && u === start + size - 1 ? 'New' : ''}</button>
        : <span key={u} className="free" style={row(u, 1)} />
    })}
    {rack.placements.map(p => <div key={p.id} className={`unit ${p.state.toLowerCase()}`} style={row(p.startU, p.heightU)} title={`${p.assetName}, ${range(p.startU, p.heightU)}, ${p.state.toLowerCase()}`}>
      <span>{p.assetName}</span><span>{p.state === 'Reserved' ? 'Reserved' : `${number(p.ratedPowerKw, 2)} kW`}</span></div>)}
  </div>
}

function ReserveForm({ rack, form, setForm }: { rack: RackDetail; form: Form; setForm: (f: Form) => void }) {
  const client = useQueryClient()
  // The key belongs to the exact form contents: retrying after a lost response cannot book twice, and any edit makes a new request.
  const attempt = useRef({ contents: '', key: '' })
  const contents = JSON.stringify(form)
  const reserve = useMutation({
    mutationFn: () => api.reserve(rack.id, { ...form, startU: +form.startU, heightU: +form.heightU, ratedPowerKw: +form.ratedPowerKw, weightKg: +form.weightKg, holdDays: +form.holdDays } satisfies ReserveRequest, attempt.current.key),
    onSuccess: () => { attempt.current = { contents: '', key: '' }; setForm(blank) },
    onSettled: () => Promise.all(['rack', 'racks', 'topology', 'overview', 'assets', 'audit'].map(k => client.invalidateQueries({ queryKey: [k] }))),
  })
  const change = (patch: Partial<Form>) => setForm({ ...form, ...patch })
  const submit = () => {
    if (attempt.current.contents !== contents) attempt.current = { contents, key: crypto.randomUUID() }
    reserve.mutate()
  }
  const numeric = (field: keyof Form, label: string, min: number, max: number, step = 1) =>
    <label className="field"><span>{label}</span><input type="number" required min={min} max={max} step={step} value={form[field]} onChange={e => change({ [field]: e.target.value })} /></label>
  return <form className="reserve" onSubmit={e => { e.preventDefault(); submit() }}>
    <label className="field"><span>Equipment name</span><input required maxLength={100} value={form.name} onChange={e => change({ name: e.target.value })} /></label>
    <Select label="Type" value={form.type} onChange={v => change({ type: v as AssetType })} options={[['Server', 'Server'], ['NetworkSwitch', 'Network switch'], ['Storage', 'Storage']]} />
    {numeric('startU', 'Lowest U', 1, rack.capacity.usableHeightU)}
    {numeric('heightU', 'Height (U)', 1, rack.capacity.usableHeightU)}
    {numeric('ratedPowerKw', 'Design load (kW)', 0.001, 100, 0.001)}
    {numeric('weightKg', 'Weight (kg)', 0, 2000, 0.1)}
    {numeric('holdDays', 'Hold for (days)', 1, 90)}
    <label className="field wide"><span>Reason</span><input required maxLength={300} value={form.reason} onChange={e => change({ reason: e.target.value })} /></label>
    <div className="wide" aria-live="polite">
      {reserve.isError && attempt.current.contents === contents && <p className="notice">{reserve.error.message}</p>}
      {reserve.isSuccess && form === blank && <p className="notice ok">Space reserved.</p>}
    </div>
    <button className="primary" disabled={reserve.isPending}>{reserve.isPending ? 'Checking and reserving…' : 'Reserve space'}</button>
  </form>
}

function Reservation({ item, canPlan }: { item: Placement; canPlan: boolean }) {
  const client = useQueryClient()
  const [asking, setAsking] = useState(false)
  const cancel = useMutation({
    mutationFn: () => api.cancelReservation(item.id),
    onSettled: () => Promise.all(['rack', 'racks', 'topology', 'overview', 'assets', 'audit'].map(k => client.invalidateQueries({ queryKey: [k] }))),
  })
  return <li><div className="grow"><strong>{item.assetName}</strong>, {range(item.startU, item.heightU)}, {number(item.ratedPowerKw, 2)} kW
    <small>{item.reason && `${item.reason}. `}{item.reservedBy && `Booked by ${item.reservedBy}, `}held until {dateTime(item.reservedUntilUtc!)}</small>
    {cancel.isError && <p className="notice" role="alert">{cancel.error.message}</p>}</div>
    {canPlan && (asking
      ? <div className="actions"><button disabled={cancel.isPending} onClick={() => cancel.mutate()}>Release this space</button><button onClick={() => setAsking(false)}>Keep it</button></div>
      : <button aria-label={`Cancel reservation: ${item.assetName}`} onClick={() => setAsking(true)}>Cancel reservation</button>)}</li>
}

export function RackCard({ rackId, canPlan }: { rackId: string; canPlan: boolean }) {
  const refetchInterval = useRefreshMs()
  const [form, setForm] = useState<Form>(blank)
  const rack = useQuery({ queryKey: ['rack', rackId], queryFn: () => api.rack(rackId), refetchInterval })
  return <Result query={rack}>{r => {
    const c = r.capacity
    const reserved = r.placements.filter(p => p.state === 'Reserved')
    return <Card title={`${r.label}, ${r.room}`}>
      <div className="rack-layout">
        <div>
          <p className="legend-row"><span className="key occupied">Occupied</span><span className="key reserved">Reserved</span><span className="key free">Free</span></p>
          <Elevation rack={r} form={canPlan ? form : undefined} onPick={canPlan ? u => setForm({ ...form, startU: String(u) }) : undefined} />
        </div>
        <div>
          <dl className="facts">
            <div><dt>Free space</dt><dd>{c.freeU} U<small>Largest block {c.largestFreeBlockU} U</small></dd></div>
            <div><dt>Power it can add</dt><dd>{number(c.powerHeadroomKw, 2)} kW<small>Limited by {c.powerLimitedBy}</small></dd></div>
            <div><dt>Design load</dt><dd>{number(c.occupiedKw + c.reservedKw, 2)} kW<small>{number(c.reservedKw, 2)} kW of it reserved</small></dd></div>
            <div><dt>Measured now</dt><dd>{c.measured.kw == null ? 'No reading' : `${number(c.measured.kw, 2)} kW`}{c.measured.isStale && <small>Stale</small>}</dd></div>
            <div><dt>Cooling left</dt><dd>{number(c.coolingHeadroomKw, 2)} kW</dd></div>
            <div><dt>Weight</dt><dd>{number(c.weightKg, 0)} of {number(c.maximumWeightKg, 0)} kg</dd></div>
          </dl>
          <h3>Reservations</h3>
          {reserved.length === 0 ? <p className="quiet">No space is reserved in this rack.</p> : <ul className="rows">{reserved.map(p => <Reservation key={p.id} item={p} canPlan={canPlan} />)}</ul>}
          <h3 className="gap">Reserve space</h3>
          {canPlan ? <><p className="note">Pick a free slot in the rack, or type its lowest U.</p><ReserveForm rack={r} form={form} setForm={setForm} /></>
            : <p className="note">Only capacity planners and administrators can reserve space.</p>}
          <details><summary>What this does not check</summary><ul>{c.notModelled.map(x => <li key={x}>{x}</li>)}</ul></details>
        </div>
      </div>
    </Card>
  }}</Result>
}
