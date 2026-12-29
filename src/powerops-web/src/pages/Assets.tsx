import { useInfiniteQuery } from '@tanstack/react-query'
import { useDeferredValue, useState } from 'react'
import type { PageProps } from '../App'
import { api } from '../api'
import { AssetBadge, Card, Scroll, Select, number } from '../ui'

const typeName = { Server: 'Server', NetworkSwitch: 'Network switch', Storage: 'Storage' }

export function AssetsPage({ site }: PageProps) {
  const [search, setSearch] = useState('')
  const [type, setType] = useState('')
  const [status, setStatus] = useState('')
  const term = useDeferredValue(search.trim())
  const assets = useInfiniteQuery({
    queryKey: ['assets', site.id, term, type, status],
    queryFn: ({ pageParam }) => api.assets({ siteId: site.id, cursor: pageParam, search: term, type, status }),
    initialPageParam: '', getNextPageParam: last => last.nextCursor ?? undefined,
  })
  const rows = assets.data?.pages.flatMap(p => p.items) ?? []

  return <>
    <h1>Assets</h1>
    <div className="filters">
      <label className="field"><span>Search</span><input type="search" value={search} maxLength={100} placeholder="Name, asset ID or model" onChange={e => setSearch(e.target.value)} /></label>
      <Select label="Type" value={type} onChange={setType} options={[['', 'All types'], ...Object.entries(typeName) as [string, string][]]} />
      <Select label="Status" value={status} onChange={setStatus} options={[['', 'All statuses'], ['Healthy', 'Healthy'], ['Degraded', 'Degraded'], ['Offline', 'Offline']]} />
    </div>
    <Card title={`Inventory at ${site.name}`}>
      {assets.isError && <div className="notice" role="alert"><p>{assets.error.message}</p><button onClick={() => void assets.refetch()}>Try again</button></div>}
      {assets.isPending && <p className="quiet" role="status">Loading…</p>}
      {assets.isSuccess && rows.length === 0 && <p className="quiet">No assets match these filters.</p>}
      {rows.length > 0 && <Scroll label="Assets"><table>
        <thead><tr><th>Asset</th><th>Type</th><th>Model</th><th>Location</th><th className="num">Design load</th><th>Status</th></tr></thead>
        <tbody>{rows.map(a => <tr key={a.id}><th scope="row">{a.name}<small>{a.externalId}</small></th><td>{typeName[a.type]}</td><td>{a.manufacturer} {a.model}</td>
          <td>{a.rack ? `${a.rack}, U${a.startU}${a.heightU! > 1 ? `–${a.startU! + a.heightU! - 1}` : ''}` : 'Not placed'}</td>
          <td className="num">{number(a.ratedPowerKw, 2)} kW</td><td><AssetBadge value={a.status} />{a.lifecycleState !== 'Active' && <small>{a.lifecycleState}</small>}</td></tr>)}</tbody>
      </table></Scroll>}
      {assets.hasNextPage && <button disabled={assets.isFetchingNextPage} onClick={() => void assets.fetchNextPage()}>{assets.isFetchingNextPage ? 'Loading…' : 'Show more'}</button>}
    </Card>
  </>
}
