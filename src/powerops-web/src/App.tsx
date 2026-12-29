import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Suspense, lazy, useEffect, useRef, useState, type ComponentType } from 'react'
import { NavLink, Navigate, Route, Routes, useLocation } from 'react-router-dom'
import { api, setApiUser, type DemoUser, type Role, type Site } from './api'
import { LiveBadge, LiveUpdates } from './live'
import { Result, Select } from './ui'

export interface PageProps { site: Site; role: Role }

// Each page is downloaded when it is first opened.
const page = <K extends string>(name: K, load: () => Promise<Record<K, ComponentType<PageProps>>>) => lazy(() => load().then(m => ({ default: m[name] })))
const pages: { path: string; title: string; Page: ComponentType<PageProps>; adminOnly?: true }[] = [
  { path: '/overview', title: 'Overview', Page: page('OverviewPage', () => import('./pages/Overview')) },
  { path: '/power', title: 'Power path', Page: page('PowerPage', () => import('./pages/Power')) },
  { path: '/racks', title: 'Racks', Page: page('RacksPage', () => import('./pages/Racks')) },
  { path: '/forecast', title: 'Forecast', Page: page('ForecastPage', () => import('./pages/Forecast')) },
  { path: '/assets', title: 'Assets', Page: page('AssetsPage', () => import('./pages/Assets')) },
  { path: '/monitoring', title: 'Monitoring', Page: page('MonitoringPage', () => import('./pages/Monitoring')) },
  { path: '/alerts', title: 'Alerts', Page: page('AlertsPage', () => import('./pages/Alerts')) },
  { path: '/audit', title: 'Audit', Page: page('AuditPage', () => import('./pages/Audit')), adminOnly: true },
  { path: '/demo', title: 'Demo controls', Page: page('DemoPage', () => import('./pages/Demo')), adminOnly: true },
]

/** Names the tab, and moves the keyboard and screen reader to the new page, as a full page load would. */
function usePageChange() {
  const { pathname } = useLocation()
  const main = useRef<HTMLElement>(null)
  const previous = useRef(pathname)
  useEffect(() => {
    const title = pages.find(p => p.path === pathname)?.title
    document.title = title ? `${title} | PowerOps DCIM` : 'PowerOps DCIM'
    // The redirect from / to /overview is not a page change by the user.
    if (previous.current !== pathname && previous.current !== '/') main.current?.focus()
    previous.current = pathname
  }, [pathname])
  return main
}

export function App() {
  const client = useQueryClient()
  const users = useQuery({ queryKey: ['users'], queryFn: api.users, staleTime: Infinity })
  const [userName, setUserName] = useState('admin')
  const [siteId, setSiteId] = useState('')
  const sites = useQuery({ queryKey: ['sites', userName], queryFn: api.sites })
  const user = users.data?.find(u => u.name === userName)
  const allowed = pages.filter(p => !p.adminOnly || user?.role === 'Administrator')
  const main = usePageChange()

  const switchUser = (name: string) => {
    setApiUser(name)
    // Drop everything the previous identity could see before showing the next one.
    client.removeQueries({ predicate: q => q.queryKey[0] !== 'users' })
    setUserName(name)
  }

  return <div className="shell">
    <a className="skip" href="#main">Skip to content</a>
    <nav aria-label="Main">
      <strong className="brand">PowerOps <span>DCIM</span></strong>
      {allowed.map(p => <NavLink key={p.path} to={p.path}>{p.title}</NavLink>)}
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
        <main id="main" ref={main} tabIndex={-1}>{!site || !user ? <p className="quiet">{site ? 'Loading…' : 'No sites are assigned to this user.'}</p> :
          // Remounting on site or user change clears page state such as filters and open rows.
          <Routes key={`${user.name}/${site.id}`}>
            {allowed.map(({ path, Page }) => <Route key={path} path={path} element={<Suspense fallback={<p className="quiet" role="status">Loading…</p>}><Page site={site} role={user.role} /></Suspense>} />)}
            <Route path="*" element={<Navigate to="/overview" replace />} />
          </Routes>}
        </main>
      </div></LiveUpdates>
    }}</Result>
  </div>
}

const roleName: Record<Role, string> = { Viewer: 'viewer', Operator: 'operator', CapacityPlanner: 'capacity planner', Administrator: 'administrator' }
