import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import { useQueryClient } from '@tanstack/react-query'
import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { Badge } from './ui'

const RETRY_MS = 5_000

/** Which cached queries each kind of change makes out of date. */
const affected: Record<string, string[]> = {
  telemetry: ['overview', 'energy', 'racks', 'rack', 'sensors', 'telemetry', 'topology'],
  alert: ['alerts', 'alert-events', 'overview', 'audit'],
  reservation: ['racks', 'rack', 'assets', 'overview', 'topology', 'audit'],
}

const Connected = createContext(false)

/** With live updates, polling is only a safety net. Without them, it takes over again. */
export const useRefreshMs = () => useContext(Connected) ? 60_000 : 5_000
export const LiveBadge = () => useContext(Connected) ? <Badge tone="good">Live updates</Badge> : <Badge tone="warning">Reconnecting, checking every 5 s</Badge>

export function LiveUpdates({ siteId, userName, children }: { siteId: string; userName: string; children: ReactNode }) {
  const client = useQueryClient()
  const [connected, setConnected] = useState(false)

  useEffect(() => {
    let stopped = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const hub = new HubConnectionBuilder().withUrl('/hubs/live', { accessTokenFactory: () => userName })
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: () => RETRY_MS }).configureLogging(LogLevel.None).build()

    // Messages only say what changed. The data itself always comes from the API.
    hub.on('changed', (change: { type: string }) => {
      for (const key of affected[change.type.split('.')[0] ?? ''] ?? []) void client.invalidateQueries({ queryKey: [key] })
    })
    const watch = async () => {
      try {
        if (hub.state === HubConnectionState.Disconnected) await hub.start()
        await hub.invoke('WatchSite', siteId)
        if (stopped) return
        setConnected(true)
        // Anything may have changed while nobody was listening.
        void client.invalidateQueries({ predicate: q => q.queryKey[0] !== 'users' })
      } catch { if (!stopped) timer = setTimeout(() => void watch(), RETRY_MS) }
    }
    hub.onreconnecting(() => setConnected(false))
    hub.onreconnected(() => void watch())
    void watch()
    return () => { stopped = true; clearTimeout(timer); setConnected(false); void hub.stop() }
  }, [client, siteId, userName])

  return <Connected value={connected}>{children}</Connected>
}
