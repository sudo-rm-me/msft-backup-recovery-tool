import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import {
  Badge, Button, Checkbox, Input, MessageBar, MessageBarBody, Subtitle2, Switch, Table, TableBody, TableCell, TableHeader, TableHeaderCell, TableRow, Text, Tooltip,
} from '@fluentui/react-components'
import { ArrowUndo24Regular, Search20Regular } from '@fluentui/react-icons'
import { api, fmtDate } from '../api'
import { ErrorBar, Loading, NeedTenant, PageHeader, Panel, useHasRole, useTenant } from '../common'

interface ResourceGroup {
  snapshotItemId: number; id: string; name: string; subscriptionId: string; subscriptionName?: string; location?: string
  resourceCount: number; resourceTypes: string[]; status: 'present' | 'deleted' | 'unknown'
}
interface Inventory { snapshotId?: string; snapshotAt?: string; resourceGroups: ResourceGroup[]; liveError?: string }

interface ProtectedItem {
  id: string; name: string; workloadType: string; vault: string; policy?: string; protectionState?: string
  lastBackupStatus?: string; lastBackupTime?: string; needsAttention: boolean; reason?: string
}
interface UnprotectedVm { id: string; name: string; subscriptionId: string; resourceGroup: string; location?: string }
interface BackupStatus { checkedAt: string; items: ProtectedItem[]; unprotectedVms: UnprotectedVm[]; error?: string }

/** What Azure Backup protects: the data inside resources (disks, databases, file shares), which MBR's templates don't hold. */
function AzureBackupPanel({ tenantId }: { tenantId: string }) {
  const q = useQuery({
    queryKey: ['azureBackup', tenantId],
    queryFn: () => api<BackupStatus>(`/api/tenants/${tenantId}/azure/backup`),
  })
  const d = q.data
  const attention = d?.items.filter(i => i.needsAttention).length ?? 0
  return (
    <Panel>
      <Subtitle2>Azure Backup</Subtitle2>
      <Text size={200} block style={{ marginBottom: 8 }}>
        Data inside resources (VM disks, databases, file shares) is protected by Azure Backup, not by these templates. Checked live with Azure Resource Graph.
      </Text>
      {q.error && <ErrorBar error={q.error} />}
      {q.isLoading ? <Loading /> : d?.error ? (
        <MessageBar intent="warning"><MessageBarBody>Couldn't read Azure Backup: {d.error}</MessageBarBody></MessageBar>
      ) : d && (
        <>
          <Text size={200}>
            {d.items.length} protected item(s){attention ? `, ${attention} need attention` : ''} · {d.unprotectedVms.length} VM(s) without a backup
          </Text>
          {d.items.length > 0 && (
            <Table size="small" style={{ marginTop: 8 }} aria-label="Protected items">
              <TableHeader><TableRow>
                <TableHeaderCell>Item</TableHeaderCell><TableHeaderCell>Type</TableHeaderCell><TableHeaderCell>Vault</TableHeaderCell>
                <TableHeaderCell>Last backup</TableHeaderCell><TableHeaderCell>Status</TableHeaderCell>
              </TableRow></TableHeader>
              <TableBody>
                {d.items.map(i => (
                  <TableRow key={i.id}>
                    <TableCell><Tooltip relationship="description" content={i.id}><span>{i.name}</span></Tooltip></TableCell>
                    <TableCell>{i.workloadType}</TableCell>
                    <TableCell>{i.vault}{i.policy && <Text size={200}> · {i.policy}</Text>}</TableCell>
                    <TableCell>{fmtDate(i.lastBackupTime)}</TableCell>
                    <TableCell>
                      {i.needsAttention ? <Badge appearance="filled" color="danger">{i.reason}</Badge>
                        : i.protectionState && i.protectionState !== 'Protected' ? <Badge appearance="tint" color="informative">{i.protectionState}</Badge>
                          : <Badge appearance="tint" color="success">OK</Badge>}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
          {d.unprotectedVms.length > 0 && (
            <Table size="small" style={{ marginTop: 12 }} aria-label="VMs without a backup">
              <TableHeader><TableRow>
                <TableHeaderCell>VM without a backup</TableHeaderCell><TableHeaderCell>Resource group</TableHeaderCell><TableHeaderCell>Location</TableHeaderCell>
              </TableRow></TableHeader>
              <TableBody>
                {d.unprotectedVms.map(v => (
                  <TableRow key={v.id}>
                    <TableCell><Tooltip relationship="description" content={v.id}><span>{v.name}</span></Tooltip></TableCell>
                    <TableCell>{v.resourceGroup}</TableCell><TableCell>{v.location}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          )}
        </>
      )}
    </Panel>
  )
}

const statusBadge = {
  present: <Badge appearance="tint" color="success">Exists</Badge>,
  deleted: <Badge appearance="filled" color="danger">Deleted</Badge>,
  unknown: <Badge appearance="tint" color="informative">Unknown</Badge>,
}

/** Resource groups in the latest backup and whether they still exist; redeploying goes through a normal restore plan. */
export function AzurePage() {
  const { tenantId } = useTenant()
  const nav = useNavigate()
  const canRestore = useHasRole(tenantId, 'RestoreOperator')
  const [search, setSearch] = useState('')
  const [deletedOnly, setDeletedOnly] = useState(false)
  const [selected, setSelected] = useState<Set<number>>(new Set())
  const q = useQuery({
    queryKey: ['azureResourceGroups', tenantId], enabled: !!tenantId,
    queryFn: () => api<Inventory>(`/api/tenants/${tenantId}/azure/resourceGroups`),
  })
  const rows = useMemo(() => (q.data?.resourceGroups ?? []).filter(r => {
    const s = search.toLowerCase()
    return (!deletedOnly || r.status === 'deleted') &&
      (!s || r.name.toLowerCase().includes(s) || r.subscriptionName?.toLowerCase().includes(s) || r.resourceTypes.some(t => t.toLowerCase().includes(s)))
  }), [q.data, search, deletedOnly])

  if (!tenantId) return <NeedTenant />
  const data = q.data
  const redeploy = (ids: number[]) => nav(`/restore?snapshot=${data!.snapshotId}&${ids.map(i => `item=${i}`).join('&')}`)
  const toggle = (id: number, on: boolean) => {
    const next = new Set(selected)
    if (on) next.add(id); else next.delete(id)
    setSelected(next)
  }
  const deletedCount = data?.resourceGroups.filter(r => r.status === 'deleted').length ?? 0

  return (
    <>
      <PageHeader
        title="Azure resource groups"
        subtitle="Every resource group is backed up with an ARM template of its resources, plus its role assignments and policy assignments."
        actions={canRestore && data?.snapshotId && (
          <Button appearance="primary" icon={<ArrowUndo24Regular />} disabled={!selected.size} onClick={() => redeploy([...selected])}>
            Redeploy {selected.size || ''} selected…
          </Button>
        )}
      />
      {q.error && <ErrorBar error={q.error} />}
      {data?.liveError && (
        <MessageBar intent="warning"><MessageBarBody>Couldn't check which groups still exist: {data.liveError}</MessageBarBody></MessageBar>
      )}
      <MessageBar intent="info">
        <MessageBarBody>
          Redeploying creates a restore plan you can review first: the group is recreated, its template is deployed in incremental mode (nothing
          else is touched), and its role and policy assignments are added back. Secrets and data inside resources (blobs, databases, disks) aren't in
          templates.
        </MessageBarBody>
      </MessageBar>
      <Panel>
        {q.isLoading ? <Loading /> : !data?.snapshotId ? (
          <Text>No backup includes Azure yet. Run a config backup with the Azure workload (the backup app needs Reader on the subscriptions).</Text>
        ) : (
          <>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 12, flexWrap: 'wrap' }}>
              <Text size={200}>
                From the backup of {fmtDate(data.snapshotAt)} · {data.resourceGroups.length} group(s){deletedCount ? `, ${deletedCount} deleted since` : ''}
              </Text>
              <div style={{ display: 'flex', gap: 12, alignItems: 'center' }}>
                <Switch label="Deleted only" checked={deletedOnly} onChange={(_, d) => setDeletedOnly(d.checked)} />
                <Input contentBefore={<Search20Regular />} placeholder="Search" value={search} onChange={(_, d) => setSearch(d.value)} />
              </div>
            </div>
            <Table size="small" style={{ marginTop: 8 }}>
              <TableHeader><TableRow>
                {canRestore && <TableHeaderCell style={{ width: 40 }} />}
                <TableHeaderCell>Resource group</TableHeaderCell><TableHeaderCell>Subscription</TableHeaderCell><TableHeaderCell>Location</TableHeaderCell>
                <TableHeaderCell>Resources</TableHeaderCell><TableHeaderCell>Now</TableHeaderCell><TableHeaderCell />
              </TableRow></TableHeader>
              <TableBody>
                {rows.map(r => (
                  <TableRow key={r.id}>
                    {canRestore && <TableCell><Checkbox checked={selected.has(r.snapshotItemId)} onChange={(_, d) => toggle(r.snapshotItemId, !!d.checked)} /></TableCell>}
                    <TableCell>
                      <Tooltip relationship="description" content={r.id}><span>{r.name}</span></Tooltip>
                    </TableCell>
                    <TableCell>{r.subscriptionName ?? r.subscriptionId}</TableCell>
                    <TableCell>{r.location}</TableCell>
                    <TableCell>
                      <Tooltip relationship="description" content={r.resourceTypes.join(', ') || 'Empty'}>
                        <span>{r.resourceCount}</span>
                      </Tooltip>
                    </TableCell>
                    <TableCell>{statusBadge[r.status]}</TableCell>
                    <TableCell>
                      {canRestore && (
                        <Button size="small" style={{ whiteSpace: 'nowrap' }} appearance={r.status === 'deleted' ? 'primary' : 'subtle'} onClick={() => redeploy([r.snapshotItemId])}>
                          {r.status === 'deleted' ? 'Redeploy…' : 'Reset to backup…'}
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
                {rows.length === 0 && <TableRow><TableCell colSpan={7}>Nothing matches.</TableCell></TableRow>}
              </TableBody>
            </Table>
          </>
        )}
      </Panel>
      <AzureBackupPanel tenantId={tenantId} />
    </>
  )
}
