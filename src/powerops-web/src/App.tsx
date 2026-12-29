import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { NavLink, Navigate, Route, Routes } from 'react-router-dom'
import { api, setApiUser, type DemoUser, type Role, type Site } from './api'
import { LiveBadge, LiveUpdates } from './live'
import { AlertsPage } from './pages/Alerts'
import { AssetsPage } from './pages/Assets'
import { AuditPage } from './pages/Audit'
import { DemoPage } from './pages/Demo'
import { MonitoringPage } from './pages/Monitoring'
import { OverviewPage } from './pages/Overview'
import { PowerPage } from './pages/Power'
import { RacksPage } from './pages/Racks'
import { Result, Select } from './ui'

export interface PageProps { site: Site; role: Role }

export function App() {
  const client = useQueryClient()
  const users = useQuery({ queryKey: ['users'], queryFn: api.users, staleTime: Infinity })
  const [userName, setUserName] = useState('admin')
  const [siteId, setSiteId] = useState('')
  const sites = useQuery({ queryKey: ['sites', userName], queryFn: api.sites })
  const user = users.data?.find(u => u.name === userName)

  const switchUser = (name: string) => {
    setApiUser(name)
    // Drop everything the previous identity could see before showing the next one.
    client.removeQueries({ predicate: q => q.queryKey[0] !== 'users' })
    setUserName(name)
  }

  return <div className="shell">
    <nav aria-label="Main">
      <strong className="brand">PowerOps <span>DCIM</span></strong>
      <NavLink to="/overview">Overview</NavLink>
      <NavLink to="/power">Power path</NavLink>
      <NavLink to="/racks">Racks</NavLink>
      <NavLink to="/assets">Assets</NavLink>
      <NavLink to="/monitoring">Monitoring</NavLink>
      <NavLink to="/alerts">Alerts</NavLink>
      {user?.role === 'Administrator' && <><NavLink to="/audit">Audit</NavLink><NavLink to="/demo">Demo controls</NavLink></>}
      <p>Simulated data only. No real equipment is connected.</p>
    </nav>
    <Result query={sites}>{list => {
      const site = list.find(s => s.id === siteId) ?? list[0]
      return <LiveUpdates siteId={site?.id ?? ''} userName={userName}><div className="workspace">
        <header className="topbar">
          {site && <Select label="Site" value={site.id} onChange={setSiteId} options={list.map(s => [s.id, s.name])} />}
          <LiveBadge />
          <Select label="Demo user" value={userName} onChange={switchUser} options={(users.data ?? [{ name: userName } as DemoUser]).map(u => [u.name, u.role ? `${u.name} (${roleName[u.role]})` : u.name])} />
        </header>
        <main>{!site || !user ? <p className="quiet">{site ? 'Loading…' : 'No sites are assigned to this user.'}</p> :
          // Remounting on site or user change clears page state such as filters and open rows.
          <Routes key={`${user.name}/${site.id}`}>
            <Route path="/overview" element={<OverviewPage site={site} role={user.role} />} />
            <Route path="/power" element={<PowerPage site={site} role={user.role} />} />
            <Route path="/racks" element={<RacksPage site={site} role={user.role} />} />
            <Route path="/assets" element={<AssetsPage site={site} role={user.role} />} />
            <Route path="/monitoring" element={<MonitoringPage site={site} role={user.role} />} />
            <Route path="/alerts" element={<AlertsPage site={site} role={user.role} />} />
            {user.role === 'Administrator' && <Route path="/audit" element={<AuditPage site={site} role={user.role} />} />}
            {user.role === 'Administrator' && <Route path="/demo" element={<DemoPage site={site} role={user.role} />} />}
            <Route path="*" element={<Navigate to="/overview" replace />} />
          </Routes>}
        </main>
      </div></LiveUpdates>
    }}</Result>
  </div>
}

const roleName: Record<Role, string> = { Viewer: 'viewer', Operator: 'operator', CapacityPlanner: 'capacity planner', Administrator: 'administrator' }
