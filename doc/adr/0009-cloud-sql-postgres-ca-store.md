# ADR 0009 - Cloud SQL for PostgreSQL in locul fisierului SQLite comun

Stare: Acceptat (2026-12-04). Inlocuieste, pentru mediul cloud, ADR 0001 (local ramane valabil).

## Context

In partea 3 cele trei noduri DW folosesc **acelasi fisier SQLite** pe un volum comun (ADR 0001). Asta
merge doar pe **un singur host**: un volum Docker nu se poate monta pe doua masini, iar SQLite peste
un sistem de fisiere de retea nu garanteaza blocarile. Enuntul partii 4 cere migrarea in cloud si
inlocuirea SGBD-ului cu un serviciu echivalent al providerului (Google Cloud).

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. SQLite pe volum, toate nodurile pe un VM | zero schimbari de cod | nu e un serviciu cloud; nodurile raman legate de un host; un disc = un punct unic de cadere |
| B. SQLite pe Filestore (NFS) | nodurile pe mai multe VM-uri | blocarile SQLite peste NFS nu sunt sigure; Filestore minim 1 TB |
| **C. Cloud SQL for PostgreSQL** | server gestionat (patch-uri, criptare, monitorizare); nodurile pe orice host; acelasi EF Core, doar alt provider | un hop de retea pe fiecare interogare; nu e in Always Free (platit din creditele de trial, ~10 USD/luna pe db-f1-micro) |
| D. Firestore | Always Free | alt model de date: ar trebui rescris tot `db-service` (actualizari conditionale, interogari paginate) |

## Decizie

Optiunea C. Providerul se alege din configurare: `DW_DB_PROVIDER=sqlite|postgres`, iar pentru
PostgreSQL `DW_DB_CONNECTION`. Implicit ramane `sqlite`, deci stack-ul local al partii 3 nu se schimba.

Ce a trebuit adaptat (si de ce e suficient):

- `WarehouseStore.CreateFactory(settings)` alege `UseSqlite` sau `UseNpgsql`; serviciile de deasupra
  contextului sunt aceleasi. Fiecare scriere este un singur `UPDATE`/`INSERT` conditional
  (`ExecuteUpdate` cu conditia in `WHERE`), pe care PostgreSQL il aplica atomic per rand, in
  READ COMMITTED: lease-ul (ADR 0002, 0007) ramane exclusiv. Testul
  `ConcurrentPullsNeverLeaseTheSameDeliveryTwice` verifica asta pe PostgreSQL real.
- Pornirea concurenta: nodurile creeaza schema in acelasi timp; cel care pierde vede "tabela exista"
  (sau baza inca porneste). `InitializeAsync` reincearca orice `DbException`, nu doar `SqliteException`.
- Coloana `LeaseId` adaugata ulterior: pe PostgreSQL `ADD COLUMN IF NOT EXISTS ... uuid`.
- Datele calendaristice: modelul foloseste `DateTime` fara offset, cum le tinea SQLite. Npgsql ar cere
  `Kind=Utc` pentru `timestamptz`; comutatorul `Npgsql.EnableLegacyTimestampBehavior` pastreaza
  semantica de pana acum (`timestamp without time zone`). Se seteaza inainte de orice conexiune.
- `PRAGMA journal_mode=WAL` se aplica doar pe SQLite.

## Consecinte

- Instanta Cloud SQL **nu are adresa publica**: e accesibila doar prin IP privat (private service
  access, peering cu VPC-ul proiectului), iar conexiunea e criptata (`ssl_mode = ENCRYPTED_ONLY`,
  `SSL Mode=Require`).
- PostgreSQL 16 porneste implicit in editia Enterprise Plus, fara tier partajat: Terraform cere
  explicit `edition = "ENTERPRISE"` cu `db-f1-micro`, cel mai mic (si mai ieftin) tier.
- Parola e generata de Terraform si ajunge pe VM doar la deploy, din Secret Manager.
- CI ruleaza testele de integrare `test/UnitTests/Cloud/PostgresStoreTests.cs` pe un container
  `postgres:16`, acelasi motor ca in cloud. Local, fara `LABPAD_TEST_POSTGRES`, sunt "skipped".
- `docker-compose.cloud-local.yml` ruleaza aceeasi configurare local, cu un container PostgreSQL.
