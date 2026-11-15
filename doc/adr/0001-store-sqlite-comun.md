# ADR 0001 - Un singur store SQLite comun pentru toate nodurile DW

Stare: Acceptat (2026-11-08, completat 2026-11-15)

## Context

Proxy-ul face load balancing intre trei noduri DW. Ca load balancing-ul sa fie transparent, orice nod
trebuie sa poata raspunde la orice cerere: un mesaj scris prin `dw-1` trebuie citit imediat prin `dw-2`,
iar o livrare inchiriata de `dw-3` trebuie confirmata prin `dw-1`. Enuntul recomanda Cassandra, tocmai ca
sa nu existe sincronizare intre instante.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Un fisier SQLite comun** pe un volum docker, WAL + busy timeout | zero infrastructura noua; acelasi `db-service` din partile 1 si 2; consistenta tare (o singura copie) | merge doar pe **acelasi host** (blocarea SQLite nu functioneaza pe sisteme de fisiere de retea); scrierile se serializeaza; un singur punct de cadere |
| B. Cate o baza per nod, sincronizate | nodurile sunt independente | trebuie scrisa replicarea si rezolvate conflictele; citirile pot fi vechi; exact problema pe care enuntul vrea sa o evitam |
| C. Cassandra (recomandarea din enunt) | scaleaza la scriere, replicare inclusa, merge pe mai multe host-uri | un cluster in plus de rulat; modelul de date trebuie regandit (fara tranzactii si fara `UPDATE ... WHERE status = Pending` atomic; lease-ul ar cere lightweight transactions) |
| D. Un server SQL (PostgreSQL) comun | merge pe mai multe host-uri; tranzactii si update-uri conditionate ca in SQLite | inca un container; nu e ce recomanda enuntul |

## Decizie

Optiunea A. Toata logica de livrare (lease, ack, dead letter) se sprijina pe `UPDATE`-uri atomice cu
garda pe status, pe care SQLite le ofera direct, iar laboratorul ruleaza pe o singura masina.

## Consecinte

- Sistemul e distribuit la nivel de procese, nu de masini: cele trei noduri DW si proxy-ul pot rula
  doar pe host-ul care are volumul `warehouse-data`.
- `p99` la scriere e dominat de serializarea scrierilor in fisier (vezi masuratorile din `doc/results`).
- Accesul la date trece prin `IMessageService2`, deci trecerea la D (sau la C, cu regandirea
  update-urilor conditionate) schimba implementarea, nu nodurile DW sau proxy-ul.
