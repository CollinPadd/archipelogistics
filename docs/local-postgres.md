# Local toolchain — PostgreSQL 16 and Godot 4, no installer, no admin

Set up 2026-12-22. Both are portable zips extracted under `C:\Users\colli\tools`, deliberately **outside
OneDrive**: a database data directory inside a sync folder gets file locks fought over by the sync client.

| | |
|---|---|
| PostgreSQL binaries | `C:\Users\colli\tools\pg16\bin` (16.9, EnterpriseDB portable zip, pgAdmin/StackBuilder not extracted) |
| Cluster | `C:\Users\colli\tools\pgdata\archipelago`, locale C, UTF8 |
| Listens on | `127.0.0.1:5433` only. Non-default port so it never collides with a default install |
| Superuser | `postgres` / `archipelago-dev` (local dev only; scram-sha-256) |
| Database | `archipelago` |
| DSN | `postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago` |
| Godot | `C:\Users\colli\tools\godot\Godot_v4.8-stable_win64_console.exe` (use the `_console` build so stdout reaches the terminal) |

## Start / stop

```
set PG=C:\Users\colli\tools\pg16\bin
set PGDATA=C:\Users\colli\tools\pgdata\archipelago
%PG%\pg_ctl -D %PGDATA% -l C:\Users\colli\tools\pgdata\archipelago.log -o "-p 5433 -c listen_addresses=127.0.0.1" -w start
%PG%\pg_ctl -D %PGDATA% status
%PG%\pg_ctl -D %PGDATA% stop
```

The server is **not** a Windows service and does not survive a reboot. Start it before anything with `--dsn`.

## The full Phase 1 chain, as actually run

```
set PGPASSWORD=archipelago-dev
%PG%\psql -h 127.0.0.1 -p 5433 -U postgres -c "CREATE DATABASE archipelago;"
%PG%\psql -h 127.0.0.1 -p 5433 -U postgres -d archipelago -v ON_ERROR_STOP=1 -f db\001_schema.sql
python tools\generate_site.py params\site-01.json
python tools\load_site.py params\site-01.json
%PG%\psql -h 127.0.0.1 -p 5433 -U postgres -d archipelago -v ON_ERROR_STOP=1 -f out\FID-01\load.sql
python tools\check_invariants.py --dsn postgresql://postgres:archipelago-dev@127.0.0.1:5433/archipelago
```

To start over: `pg_ctl stop`, delete the cluster directory, re-run `initdb` and the chain. Nothing in the
cluster is a source of truth; everything in it is regenerated from `db/` and `params/`.

## Clean-install check, and why it matters

The migrations are forward-only and were applied one at a time as they were written, which means the
order they happen to be in on this machine is not evidence that the order *works*. Verified from scratch
on 2026-12-23:

```
psql -U postgres -c "CREATE DATABASE archipelago_fresh;"
for f in db/0*.sql; do psql -U postgres -d archipelago_fresh -v ON_ERROR_STOP=1 -f "$f"; done
psql -U postgres -d archipelago_fresh -v ON_ERROR_STOP=1 -f out/FID-01/load.sql
ARCHIPELAGO_DSN=...archipelago_fresh python tools/check_invariants.py --dsn "$ARCHIPELAGO_DSN"
ARCHIPELAGO_DSN=...archipelago_fresh dotnet run --project sim/Archipelago.Sim
```

All eight migrations applied in filename order with no errors, the site loaded, every invariant held, and
both the smoke flow and the siting scorer ran clean against the fresh database. **Re-run this whenever a
migration is added.** A chain that only works in the order one machine happens to have applied it is not
a chain, and the failure surfaces on someone else's machine rather than yours.

The scratch database was dropped afterwards. Do not leave it lying beside the real one.

## Godot

```
set GODOT=C:\Users\colli\tools\godot\Godot_v4.8-stable_win64_console.exe
%GODOT% --headless --path viz --import          # first time only; creates viz\.godot (ignored)
%GODOT% --path viz                              # run the scene
%GODOT% -e --path viz                           # open the editor
```

`project.godot` still declares `4.3` in `config/features`; 4.8 opened it without rewriting the file. The
import generated `viz/SiteRenderer.gd.uid`, which Godot 4.4+ expects to be kept alongside the script.
