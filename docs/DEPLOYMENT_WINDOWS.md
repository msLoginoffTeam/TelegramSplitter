# Production deployment: Windows + Tailscale Funnel

Backend is deployed by the organization-level GitHub Actions self-hosted runner with label `splitter-prod`. The frontend is deployed separately from its own repository.

## Production topology

```text
Tailscale Funnel -> frontend (127.0.0.1:8080)
                       -> splitter-internal Docker network -> splitter-api:8080
PostgreSQL -> private default Docker network only
```

The API exposes `127.0.0.1:5050` only for local diagnostics on the Windows host. It is not reachable from the internet, and the frontend uses `http://splitter-api:8080` within Docker.

## First deployment

1. In GitHub repository Settings -> Secrets and variables -> Actions, add the repository secrets `POSTGRES_PASSWORD` and `TELEGRAM_BOT_TOKEN`. They are injected only into the production deploy job.
2. To run a deployment manually from a local PowerShell, set these two environment variables for that terminal session.
3. Run:

   ```powershell
   ./scripts/deploy-production.ps1
   ```

4. Validate API and migrations:

   ```powershell
   Invoke-WebRequest http://127.0.0.1:5050/health
   docker compose -f compose.production.yml ps
   ```

The API runs `Database.Migrate()` at startup. The first launch creates the PostgreSQL schema; later deployments apply committed EF migrations automatically.

## CD workflow

`tests.yml` runs on GitHub-hosted Ubuntu for every pull request and push to `main`. Only a successful push to `main` starts the `deploy` job on the Windows runner. The runner builds the checked-out commit locally with Docker Compose; no container registry or SSH credential is necessary.

`POSTGRES_PASSWORD` and `TELEGRAM_BOT_TOKEN` are GitHub **repository secrets**, not files in the runner workspace. GitHub masks them in workflow logs. They are still necessarily present in the running database/API containers, so access to the Windows host and Docker daemon must remain restricted.

Create one **organization-level** runner under `msLoginoffTeam` (Organization Settings -> Actions -> Runners) and give it label `splitter-prod`. Configure its Windows service under the same Windows account that runs Docker Desktop, so Docker daemon access is available. The service setup requires an elevated PowerShell.

## Backups

Production uses a logical PostgreSQL dump in `custom` format (`pg_dump -Fc`). It is created from the running `db` container without stopping the application and verified with `pg_restore --list` before being copied to the Windows host.

The backup task does not use the GitHub Actions `_work` directory: that directory is an ephemeral checkout. During each backend deployment `scripts/deploy-production.ps1` copies the versioned scripts to the permanent path `C:\SplitterOps`. The backup script discovers the production database by Docker Compose labels, so it does not need the database password or a compose file path.

### One-time setup

1. Create a host folder for dumps, for example `C:\Users\MaximLoginov\SplitterBackups`.
2. Deploy this backend revision once, so `C:\SplitterOps\backup-production-postgres.ps1` exists.
3. From a normal PowerShell session under the same Windows user that runs Docker Desktop, register the 08:00 daily task with one command:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\SplitterOps\install-production-backup-task.ps1
   ```
4. In Task Scheduler, open `SplitterPostgresBackup` and click **Run** once. A file named `splitterdb_YYYY-MM-DD_HH-mm-ss.dump` must appear in the backup folder.

The task is configured to start as soon as possible after a missed 08:00 run and retries up to three times every ten minutes. It runs while the Windows session is locked; after a full reboot it will run after the first sign-in, when Docker Desktop is available.

### Retention

The script automatically retains:

- all dumps for the latest 3 calendar days;
- one newest dump per week for the latest 4 weeks;
- one newest dump per month for the latest 6 months.

All other `splitterdb_*.dump` files in that folder are removed. It never deletes unrelated files.

At least once after real data appears, practice restoring a copy into a disposable PostgreSQL container. A dump is useful only if restoration works. The backup protects against bad migrations, accidental deletion and Docker volume loss on this PC; it does not protect against loss of the PC or its disk. Copy the backup folder to another machine/cloud storage later for that level of protection.
