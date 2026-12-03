# ADR 0009 - Amazon RDS for PostgreSQL in locul fisierului SQLite comun

Stare: Acceptat (2026-12-03). Inlocuieste, pentru mediul cloud, ADR 0001 (local ramane valabil).

## Context

In partea 3 cele trei noduri DW folosesc **acelasi fisier SQLite** pe un volum comun (ADR 0001). Asta
merge doar pe **un singur host**: un volum Docker nu se poate monta pe doua masini, iar SQLite peste
un sistem de fisiere de retea nu garanteaza blocarile. Enuntul partii 4 cere migrarea in cloud si
inlocuirea SGBD-ului cu un serviciu echivalent al providerului.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. SQLite pe volum, toate nodurile pe o instanta | zero schimbari de cod | nu e un serviciu cloud; nodurile raman legate de un host; un disc EBS = un punct unic de cadere |
| B. SQLite pe Amazon EFS | nodurile pe mai multe instante | blocarile SQLite peste NFS nu sunt sigure, exact cazul pe care documentatia SQLite il interzice |
| **C. Amazon RDS for PostgreSQL** | server de baze de date gestionat (backup, patch-uri, criptare); nodurile pe orice host; acelasi EF Core, doar alt provider | un hop de retea pe fiecare interogare; cost (acoperit de free tier: db.t4g.micro, 20 GB) |
| D. Amazon DynamoDB | serverless, free tier permanent | alt model de date: ar trebui rescris tot `db-service` (tranzactii conditionale, interogari paginate) |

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

- Nodurile nu mai depind de un volum: pot rula pe orice instanta din VPC. In cloud ruleaza pe
  instanta `warehouse`, iar baza e accesibila **doar** din security group-ul ei (nu e publica).
- Parola e generata de Terraform si ajunge pe instanta doar la deploy, din SSM Parameter Store
  (SecureString); conexiunea e criptata (`SSL Mode=Require`).
- CI ruleaza testele de integrare `test/UnitTests/Cloud/PostgresStoreTests.cs` pe un container
  `postgres:16`, acelasi motor ca RDS. Local, fara `LABPAD_TEST_POSTGRES`, sunt raportate ca "skipped".
- `docker-compose.cloud-local.yml` ruleaza aceeasi configurare local, cu un container PostgreSQL.
