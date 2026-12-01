# Disaster recovery

MBR's backups are only useful if MBR itself can be recovered. This runbook covers what to protect, how to keep an offline
copy of the one thing that can't be recreated, and how to rebuild a deployment.

## What matters and how it's protected

| Piece | If it's lost | Protection |
|---|---|---|
| **Key Vault master key** (`mbr-master`) | **Every backup becomes unreadable.** Each tenant's data key is wrapped by it. | Purge protection (deleted keys and vaults are recoverable for 90 days), `prevent_destroy` in Terraform, and an offline backup (below). |
| PostgreSQL (metadata) | MBR forgets its tenants, snapshots, schedules and settings. The backup data in S3 is intact and still decryptable: each tenant's data key is also stored, wrapped by the master key, in `tenants/<tenant id>/key.json` next to its backups, and the index can be rebuilt from storage (section 3). | Point-in-time restore for `postgres_backup_retention_days`, `prevent_destroy`. |
| S3 bucket (backup data) | The backups themselves. | S3 versioning and Object Lock (`s3_object_lock_days`); optionally replication to a second region. |
| App certificates | Can be recreated: bump `certificate_generation` and apply. | Key Vault. |
| Entra app registrations | Can be recreated by Terraform, but customers then need to consent again (new app IDs). | Terraform state; don't delete them by hand. |
| The container app, registry, environment | Recreated by `terraform apply`. | Stateless. |

## 1. Keep an offline backup of the master key

Do this after the first apply, and again whenever the key gets a new version (the app pins one version: see
`Mbr__Encryption__KeyVaultKeyId`). You need *Key Vault Administrator* on the vault.

```powershell
$kv = terraform output -raw key_vault_name
az keyvault key backup --vault-name $kv --name mbr-master --file mbr-master.keybackup
```

The file is encrypted by Azure and can only be restored into a Key Vault **in the same Azure geography and subscription**. Keep
it somewhere that doesn't depend on that subscription (for example an offline or separately administered store), together
with a note of the subscription and region. It isn't usable on its own, but treat it as sensitive.

Also check, every quarter:
- the vault still has purge protection: `az keyvault show -n $kv --query properties.enablePurgeProtection`;
- the key's role assignments haven't changed (only the app's identity has *Key Vault Crypto Service Encryption User*).

## 2. Recovering from common incidents

**The vault or the key was deleted.** Recover it within 90 days:

```powershell
az keyvault recover --name <vault name>                      # the whole vault
az keyvault key recover --vault-name <vault name> --name mbr-master
```

Then run `terraform apply`, which leaves the recovered vault and key in place (`recover_soft_deleted_key_vaults`).

**The key is gone for good** (past 90 days, or a different subscription). Create a vault in the same geography and subscription
as the backup, restore the key into it, and point the app at it:

```powershell
az keyvault key restore --vault-name <new vault> --file mbr-master.keybackup
```

Set `Mbr__Encryption__KeyVaultKeyId` to the restored key's **versioned** ID (the same version as before), and give the app's
identity *Key Vault Crypto Service Encryption User* on it.

**Bad data in PostgreSQL** (for example a mistaken bulk delete). Restore the server to a point in time into a new server:

```powershell
az postgres flexible-server restore -g <resource group> -n <new server> --source-server <server> --restore-time "2026-11-20T09:00:00Z"
```

Then point `Mbr__Database__ConnectionString` at the new server (and make the app's identity its Entra administrator), or swap
the servers. Snapshots taken after the restore point are still in S3 but not in the index; run new backups to continue.

**Lost or damaged objects in S3.** With versioning, restore the previous versions of the affected keys. With Object Lock, locked
objects can't be deleted or overwritten before their retention ends.

## 3. Rebuilding a deployment

If the subscription or the resource group is lost, but you still have the S3 bucket and the master key (in the vault or as a
backup):

1. Restore the master key into a vault in the same geography and subscription (section 2), or keep the recovered vault.
2. Run `terraform apply` into a new resource group. If the old vault is gone, import the new one so Terraform manages it, or
   set `Mbr__Encryption__KeyVaultKeyId` to the restored key.
3. Restore PostgreSQL from its point-in-time backup if it still exists. That's the supported path: keep the retention long
   enough to cover how long it would take you to notice a problem.

   If the database is gone for good, rebuild the index from storage: **Settings → Storage → Re-import** on the S3 target (global
   admins), or `mbr storage import <target id>`. It reads each tenant's `key.json`, the config snapshot manifests and the file and
   mail journals, and adds what's missing (running it again is safe). What comes back:
   - tenants, with their original IDs, as *pending consent*: nothing runs for them (backups, retention) until you run a
     **Permission check**;
   - every config snapshot, browsable and restorable;
   - file and mail versions backed up by MBR 1.2 or later (older ones have no journal), except versions retention had already
     deleted;
   - not schedules, operators and their roles, tenant settings, restore plans or the audit log: set those up again. Tenant
     settings start at the defaults, so check retention before re-enabling a tenant.

   The next data backup of each source does a full sync (the delta state isn't in storage), then continues incrementally.
4. If the Entra app registrations were recreated, customers grant admin consent again (Tenants → consent links).

## 4. Restoring into a new tenant

If a customer's tenant itself is lost (deleted, or taken over and abandoned), MBR can rebuild it in a new tenant from the old
tenant's backups. The old tenant stays in MBR as the source; nothing is written to it.

1. **Add the new tenant** to MBR and grant consent there (section 7 of [setup.md](setup.md)). Its `.onmicrosoft.com` domain is
   different from the old one. Verify any custom domains you're moving (e.g. `contoso.com`) in the new tenant first, if you can.
2. **Configuration:** *Restore* → choose a snapshot of the old tenant → **Into tenant**: the new one. Under **Map domains** list
   each old domain and its replacement, one per line, e.g. `contoso.com = contoso-new.onmicrosoft.com` (a custom domain you've
   verified in the new tenant under the same name needs no entry). The old `.onmicrosoft.com` domain is mapped to the new one automatically. The mapping is applied to user names, mail and
   proxy addresses, so users are matched (or created) under the new domains, and everything that references them (group
   memberships, Conditional Access, role and Intune assignments) is re-linked to the new IDs. Review the plan, then apply.
   With the CLI: `mbr restore plan -t old-tenant --into new-tenant --map-domain contoso.com=contoso-new.onmicrosoft.com`.
   - Recreated users get a random password and must reset it; licences are assigned if the new tenant has the same SKUs.
   - Restore users and groups first (types `entra.user`, `entra.group`), then everything else, so later plans match them.
3. **Files and mail:** in the new tenant run a data backup once, so MBR discovers its users and sites. Then, in the old tenant's
   data browser, select what to restore → **Tenant**: the new one. MBR picks the same user (by address, after the domain map) or
   site (the same path on the new tenant's SharePoint host, else the same name) there, or you choose one; items go back to their
   original paths. A user or site MBR hasn't seen there yet is found by discovering the new tenant during the restore. Users
   who don't exist there at all must be restored first (config restore of `entra.user`) and licensed, so their OneDrive and
   mailbox get provisioned. With the CLI:
   `mbr data restore -t old-tenant adele@contoso.com /Documents --into new-tenant --map-domain contoso.com=contoso-new.onmicrosoft.com`.
4. **Not covered:** Azure resources (restored only into the subscription they came from), Microsoft 365 Backup restore points
   (they stay in the tenant that took them), and users synced from on-premises (restore them there).

## 5. Test it

**Every month, automatically:** schedule a restore drill per tenant (Schedules → New, job type `drill.restore`, or
`mbr schedule add -t contoso --name drill --job-type drill.restore --cron monthly`). It writes nothing to the tenant: it reads the
latest config snapshot (manifest and every item) and a random sample of files and mail (`dataSample`, default 25) from storage,
and checks each object exists, decrypts with the tenant key and matches its SHA-256. A drill that finds problems ends as
*finished with errors*, which sends the usual alert, and the protection report shows each tenant's last drill.

**Twice a year, by hand,** in a separate subscription or resource group:
1. restore the master key backup into a new vault;
2. restore PostgreSQL to a point in time;
3. run the app against both, open a snapshot and restore one item into a test tenant.

Write down how long each step took; that's your real recovery time.
