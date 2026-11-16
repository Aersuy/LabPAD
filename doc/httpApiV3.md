## Partea 3 - HTTP, data-warehouse si reverse proxy

Functionalitatea e aceeasi ca in partile 1 si 2 (sender -> stocare -> receiver, subiecte, abonamente durabile,
deduplicare, ack/nack, retry, dead letter), doar implementarea e schimbata: comunicarea se face cu HTTP,
nodul de stocare devine un **data-warehouse (DW)**, iar clientii nu mai vorbesc direct cu el ci prin
**reverse proxy**.

```
sender-http  --PUT /messages/{id}-------->┐
                                          ├--> proxy (:7000) --round robin--> dw-1 (:7001)
receiver-http --GET .../deliveries------->┤                                   dw-2 (:7001)
              --POST .../ack|nack|extend->┘                                   dw-3 (:7001)
                                                                        store SQLite comun
```

Cele trei noduri DW folosesc **acelasi store** (un volum comun, SQLite in mod WAL cu busy timeout).
Asa nu exista sincronizare intre instante: orice nod poate raspunde la orice cerere, ceea ce e
conditia ca load balancing-ul sa fie transparent pentru client.

## Maparea metodelor HTTP

| Metoda | Resursa | Folosita de | Rol |
| --- | --- | --- | --- |
| `PUT` | `/messages/{messageId}` | nodul de stocare | trimite datele spre DW; idempotent pe id |
| `GET` | `/messages/{messageId}`, `/message?id=` | client | citeste un mesaj |
| `GET` | `/messages?subject=&offset=&limit=` | client | citeste colectia, paginat |
| `PUT` | `/subscriptions/{receiverName}` | receiver | abonament durabil |
| `GET` | `/subscriptions/{receiverName}/deliveries?limit=&pullId=` | receiver | **pull-request**: cere livrarile scadente; acelasi `pullId` primeste aceleasi livrari (ADR 0007) |
| `POST` | `/subscriptions/{name}/deliveries/{id}/ack` | receiver | confirma livrarea |
| `POST` | `/subscriptions/{name}/deliveries/{id}/nack` | receiver | respinge (`retryable` true/false) |
| `POST` | `/subscriptions/{name}/deliveries/{id}/extend` | receiver | prelungeste lease-ul |
| `GET` | `/messages/{messageId}/deliveries` | nodul sursa | **pull-request**: ce s-a intamplat cu mesajul trimis |
| `GET` | `/health` | operator (curl) | starea nodului; proxy-ul **nu** o interogheaza si docker-compose nu are healthcheck, vezi ADR 0006 |
| `GET`/`POST` | `/admin/fault` | demo | face nodul lent / indisponibil |
| `GET`/`PUT` | `/proxy/admin/cache` (pe proxy) | masuratori | porneste / opreste cache-ul proxy-ului la runtime |

Partea 2 impingea livrarile pe un stream deschis. Peste HTTP receiverul **trage** livrarile prin
interogari repetate, exact metoda pull-request din enunt, si asta face nodurile DW interschimbabile:
nicio stare de conexiune nu mai e legata de un nod anume.

## Formatul datelor (XML / JSON)

Clientul alege reprezentarea, fie din header-ul `Accept`, fie cu `?format=json|xml` care are prioritate.
Un `Accept` necunoscut primeste `406 Not Acceptable`. Aceleasi clase de resurse sunt serializate in ambele
formate (`ResourceSerializer`), deci un client poate lucra integral in XML.

```
GET /messages?subject=news&limit=4           -> JSON (implicit)
GET /messages?subject=news&limit=4           + Accept: application/xml   -> XML
GET /messages?subject=news&limit=4&format=xml -> XML
```

## Coduri de stare

`201 Created` mesaj nou stocat, `200 OK` duplicat sau citire reusita, `404 Not Found` mesaj inexistent,
`400 Bad Request` validare (corp invalid, subiecte lipsa, `offset`/`limit` in afara intervalului, id care nu e GUID),
`406 Not Acceptable` format cerut nesuportat, `503 Service Unavailable` storage indisponibil sau nicio instanta DW nu a raspuns.

Senderul distinge: `4xx` = respingere definitiva (nu reincearca), `5xx`/`408`/`429` = reincearca
cu acelasi `MessageId` (`WarehouseRequestException.IsRetryable`).

## Validare

`MessageResourceMapper.ToEnvelope` valideaza fiecare resursa primita si o transforma in
`shared.Models.MessageEnvelope` (acelasi model folosit de db-service si de `DataHandler1`).
Resursa invalida -> `InvalidDataException`, pe care `BoundaryExceptionFilter` traduce in `400`.
Id-ul din URI e identitatea resursei: un corp care il contrazice e eroare, nu se prefera silentios una din variante.

## Politici de livrare

Sender: maxim 5 incercari pe mesaj, acelasi `MessageId` la fiecare (PUT e idempotent, DW raspunde `Duplicate`).

DW: lease de `DW_ACK_TIMEOUT_MS` (30s implicit) pe livrarea data unui receiver; dupa expirare livrarea devine
din nou scadenta. Maxim `DW_MAX_ATTEMPTS` (5) incercari, apoi dead letter. Nack cu `retryable` -> relivrare dupa
`DW_RETRY_DELAY_MS` (5s), fara -> dead letter. `extend` amana lease-ul **fara** sa consume o incercare,
ca un consumator lent sa nu ajunga in DLQ.

Pull-ul e idempotent prin `pullId` (ADR 0007): livrarile inchiriate de un pull poarta id-ul lui, iar un pull
repetat cu acelasi id le primeste din nou, cu acelasi numar de incercare si **fara** sa consume o incercare.
Receiverul pastreaza `pullId`-ul pana primeste un raspuns, deci un raspuns pierdut (timeout la proxy) nu mai
lasa livrarile inchiriate nimanui pana la expirarea lease-ului si nu le mai impinge spre dead letter.

Garantia e tot *at least once*: `EffectStore` (reutilizat din partea 1) face ca un mesaj sa fie aplicat o singura data.

## Concurenta

Fiecare cerere e tratata concurent de Kestrel, cate un thread din thread pool per cerere (thread-per-request).
Accesul simultan la colectia de date e serializat de store: `RecordAttemptAsync`, `MarkAckedAsync`,
`MarkDeadLetterAsync` si `MarkRetryLaterAsync` sunt `UPDATE`-uri atomice cu garda pe status, deci doua cereri
paralele nu pot inchiria aceeasi livrare. In proxy, starea partajata e in colectii thread-safe
(`ConcurrentDictionary` pentru cache, `Interlocked` pentru cursorul round robin si contoare, `SemaphoreSlim`
pentru bulkhead, `lock` pentru breaker si fereastra de latente).

## Proxy: cache, incarcare si rezilienta

Totul ce nu e `/metrics`, `/proxy/health` sau `/proxy/upstreams` e trimis mai departe nemodificat.

**Cache (TTL + invalidare).** Se cacheaza doar citirile sigure din familia `/messages`, `/message`
(allowlist, `CachePolicy`). `GET /subscriptions/{name}/deliveries` e GET dar **inchiriaza** livrari, deci
nu e cacheabil niciodata. Cheia include calea, query-ul normalizat (ordinea parametrilor nu conteaza) si
reprezentarea ceruta, ca un raspuns XML sa nu fie servit unui client care a cerut JSON. O intrare mai veche
decat TTL-ul e aruncata in loc sa fie servita. **Orice scriere invalideaza** familia `/message`, indiferent de
rezultat: un `5xx` sau un timeout nu dovedeste ca nodul nu a aplicat-o. Un **contor de generatie** inchide cursa
dintre un `GET` pornit inainte de un `PUT` si invalidarea facuta de `PUT`: raspunsul unei citiri e stocat doar
daca intre timp nu a avut loc nicio invalidare. Dupa o scriere cu rezultat necunoscut, cache-ul nu stocheaza
nimic inca un TTL, pentru ca nodul o poate aplica tarziu (ADR 0004). Raspunsul poarta `X-Proxy-Cache: HIT|MISS`
si `X-Proxy-Upstream: <nod>`. Cache-ul poate fi oprit si pornit la runtime cu `PUT /proxy/admin/cache`
(`{"enabled": false}`), ca aceeasi stiva sa fie masurata cu si fara cache.

Intrarile stau in **Redis** (`PROXY_REDIS`, serviciul `redis` din compose), nu in memoria procesului, deci
cache-ul si invalidarea sunt comune tuturor instantelor de proxy (ADR 0008). Generatia face parte din cheie,
deci o invalidare e un `INCR` plus `UNLINK` pe generatia precedenta, iar fiecare operatie e un script Lua,
ca verificarea generatiei si scrierea sa fie atomice. Evictia o face Redis (`maxmemory`, `allkeys-lru`).
Daca Redis nu raspunde, cache-ul se da la o parte: fiecare citire e servita de un nod, apelurile nereusite
se numara in `CacheBackendErrors` si proxy-ul merge inainte; o **invalidare** nereusita se logheaza ca
`Error`, fiind singurul caz in care alta instanta ar putea tine inca valoarea veche.

**Load balancing.** Round robin: fiecare cerere porneste de la nodul urmator, iar restul rotatiei e ordinea de
failover, deci un nod picat costa doar prima incercare.

**Timeout.** Deadline per incercare (`PROXY_UPSTREAM_TIMEOUT_MS`), impus cu token, nu cu `HttpClient.Timeout`,
ca cele doua sa nu poata fi in dezacord.

**Retry cu backoff si jitter.** Maxim `PROXY_MAX_ATTEMPTS` incercari, delay exponential plafonat la
`PROXY_BACKOFF_MAX_MS`, cu *equal jitter* (`PROXY_JITTER_FRACTION`, 0.5 implicit): delay-ul cade in
`[exp*(1-f), exp]`. Jitter-ul imprastie reincercarile clientilor concurenti in loc sa loveasca nodul care
se reface toti in acelasi moment. Toate scrierile API-ului sunt idempotente (PUT pe id de mesaj,
ack/nack/extend pe (mesaj, receiver) cu garda pe status), deci o reincercare nu poate dubla un efect.
Exceptia e pull-ul de livrari **fara** `pullId`: el inchiriaza, deci dupa o incercare care poate fi ajuns la
nod (timeout, `5xx`, eroare de transport) nu e reincercat (`RetryPolicy`, metrica `RetriesSuppressed`); un refuz
al breaker-ului sau al bulkhead-ului nu a ajuns la nod si trece mai departe. Cu `pullId`, pull-ul e reincercat
ca orice citire.

**Circuit breaker.** Unul per nod: `PROXY_BREAKER_FAILURES` esecuri consecutive il deschid pentru
`PROXY_BREAKER_OPEN_MS`, apoi *half-open* lasa exact o cerere de proba - reusita inchide breaker-ul, eroarea
il redeschide. Un `4xx` e nodul care functioneaza corect si respinge cererea, deci **nu** conteaza ca eroare;
doar `5xx`, timeout si erorile de transport conteaza. Cu breaker-ul deschis, un nod mort costa un refuz imediat
in loc de un timeout.

**Limitarea concurentei (bulkhead).** `PROXY_BULKHEAD_CAPACITY` cereri in zbor per nod. Cand e saturat,
cererea e refuzata pe loc si trimisa altui nod in loc sa se aseze la coada: un nod lent tine doar sloturile
lui, nu intreaga capacitate a proxy-ului. Bulkhead-ul e luat inaintea breaker-ului, ca o cerere refuzata sa
elibereze mereu ce a ocupat.

**Smart proxy (ADR 0005).** Conexiunile sunt pastrate pe ambele parti. Spre clienti: Kestrel tine
conexiunile HTTP/1.1 persistente (keep-alive, `PROXY_CLIENT_KEEPALIVE_MS`, 130 s), iar clientii folosesc un
`HttpClient` pooled care le refoloseste; `/metrics` arata `ClientConnectionsAccepted`, `ClientConnectionsOpen`
si `RequestsPerClientConnection`, iar un raport mult peste 1 arata ca o conexiune duce multe cereri. Spre
noduri: un singur `HttpClient` cu `SocketsHttpHandler` pooled, deci conexiunile TCP spre DW sunt pastrate si
reutilizate, nu redeschise la fiecare cerere. Redis **nu** stocheaza conexiuni - o conexiune TCP nu se poate
muta intr-un store extern, iar nodurile DW nu au stare legata de un client - ci raspunsurile din cache, acolo
unde aduce ceva real: cache si invalidare comune mai multor instante de proxy (ADR 0008).

**Detectia nodurilor cazute (ADR 0006)** e pasiva: breaker-ul fiecarui nod se deschide din esecurile reale.
Proxy-ul **nu** interogheaza `GET /health` si nici docker-compose nu are healthcheck; `/health` e o sonda
manuala.

Daca nicio incercare nu reuseste, proxy-ul raspunde `503 UpstreamUnavailable` in numele nodurilor - degradare
controlata, clientul primeste un refuz rapid in loc sa atarne. Daca nodurile au raspuns `5xx`, se intoarce
raspunsul lor, nu unul inventat.

## Masurare: p50 / p95 / p99

`GET /metrics` (JSON sau XML) da, pentru o fereastra de ultimele `PROXY_LATENCY_WINDOW` cereri:
latenta end-to-end si cea a cache hit-urilor, plus `CacheHits`, `CacheMisses`, `CacheInvalidations`,
`CacheStoresSkipped`, `CacheBackendErrors`, `UpstreamAttempts`, `UpstreamFailures`, `Retries`, `RetriesSuppressed`,
`BreakerShortCircuits`, `BulkheadRejections`, `FailedRequests`, conexiunile clientilor si, per nod, starea
breaker-ului, cereri in zbor si distributia lui de latente.

Percentilele sunt *nearest-rank*, fara interpolare, deci valoarea raportata a fost efectiv observata.
Atentie la citire: cu 100 de cereri, o singura cerere lenta se vede in `max`, nu in `p99`.

### Dovezi reproductibile (recomandat)

Un singur script porneste o stiva curata, ruleaza toate scenariile si strange rezultatele si logurile in
`doc/results/<data-ora>/` (vezi `doc/results/README.md`):

```
powershell -ExecutionPolicy Bypass -File tools/evidence/run-evidence.ps1   # Windows
bash tools/evidence/run-evidence.sh                                        # Linux / macOS / Git Bash
```

Scenariile (`LoadTest --scenarios`): `dw-1` sanatos, lent (3 s, peste timeout-ul de 2 s) si indisponibil
(100% `503`), **fiecare cu si fara cache**. Pentru fiecare: se seteaza faultul direct pe `dw-1` (portul 7001,
nu prin proxy), se comuta cache-ul cu `PUT /proxy/admin/cache`, se asteapta 6 s (expira breaker-ele din
scenariul anterior), se masoara cu un client nou si se scade `/metrics` de dinainte din cel de dupa.
Rezultat: `summary.md` / `summary.csv` (tabelul comparativ), cate un JSON per scenariu, iesirea consolei,
`proxy.log`, `dw-*.log`, `docker compose logs`, commit-ul masurat. Folderul se pune in commit.

### Rulare manuala

`tools/LoadTest` genereaza incarcare prin proxy si tipareste p50/p95/p99 din partea clientului,
apoi citeste si `/metrics`. Se ruleaza local, cu stiva pornita in docker:

```
dotnet run --project tools/LoadTest -c Release
```

Scenariul critic: `dw-1` e publicat pe `7001`, deci se degradeaza direct nodul, nu prin load balancer
(prin proxy cererea `/admin/fault` ar nimeri un nod ales de round robin):

```
# 1. referinta: stiva sanatoasa
dotnet run --project tools/LoadTest -c Release

# 2. dw-1 devine lent (peste timeout-ul de 2s al proxy-ului)
curl -X POST http://localhost:7001/admin/fault -H "Content-Type: application/json" -d "{\"latencyMs\":3000}"
dotnet run --project tools/LoadTest -c Release

# 3. dw-1 devine indisponibil
curl -X POST http://localhost:7001/admin/fault -H "Content-Type: application/json" -d "{\"failurePercent\":100}"
dotnet run --project tools/LoadTest -c Release

# 4. inapoi la normal
curl -X POST http://localhost:7001/admin/fault -H "Content-Type: application/json" -d "{}"
```

La pasul 2 se vede timeout-ul + failover-ul in `p95`/`p99` si in `UpstreamFailures`; la pasul 3, dupa primele
esecuri, breaker-ul lui `dw-1` se deschide si `p99` revine aproape de referinta, cu `BreakerShortCircuits`
in crestere - exact degradarea controlata ceruta. `/admin` nu e niciodata afectat de faultul injectat,
altfel un nod pus sa eseueze 100% nu ar mai putea fi readus.

### Masuratori observate (rulare 2026-11-15, `doc/results/20261115-205607`)

Trei noduri plus Redis pe o singura masina, 32 de clienti, 80% citiri, fereastra de 20s dupa 2s de warmup,
timeout de 2s pe incercare, breaker la 5 esecuri, TTL cache 5s. Fisierele brute (summary, JSON per scenariu,
loguri) sunt in folderul din titlu.

| Scenariu | Cache | req/s | p50 citire | p95 citire | hit ratio | cereri esuate |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| `dw-1` sanatos | da | 403.2 | 11.8ms | 17.8ms | 26.4 % | 0 |
| `dw-1` sanatos | nu | 400.3 | 18.3ms | 85.5ms | 0 % | 0 |
| `dw-1` lent (3s) | da | 254.0 | 108.9ms | 317.8ms | 9.7 % | 0 |
| `dw-1` lent (3s) | nu | 191.1 | 175.3ms | 336.8ms | 0 % | 0 |
| `dw-1` indisponibil | da | 165.9 | 166.7ms | 418.1ms | 16.0 % | 0 |
| `dw-1` indisponibil | nu | 118.2 | 363.8ms | 523.7ms | 0 % | 0 |

**Niciun client nu primeste eroare in niciun scenariu**: se pierde doar debit. Cu un nod degradat, cache-ul
aduce +33% (lent) si +40% (indisponibil), pentru ca o citire servita din cache nu mai are nevoie de nodul
cazut. Pe stiva sanatoasa, cu 20% scrieri, debitul e acelasi cu si fara cache (403 vs 400 req/s): fiecare
scriere invalideaza, deci majoritatea citirilor sunt oricum miss-uri. Castigul se vede in latenta citirilor
(p95 17.8ms vs 85.5ms).

### Stres: unde cedeaza si cum

Acelasi mix (80% citiri), fereastra de 10s, numar de clienti crescator:

| Clienti | req/s | p50 citire | `503` | Observatie |
| ---: | ---: | ---: | ---: | --- |
| 32 | 391.5 | 11.5ms | 0 | referinta |
| 64 | 342.9 | 117.2ms | 0 | latenta creste, debitul se plafoneaza |
| 96 | 325.9 | 261.4ms | 0 | exact 3 noduri x 32 sloturi de bulkhead |
| 160 | 290.0 | 503.0ms | 17 % | peste capacitate: bulkhead-ul incepe sa refuze |
| 400 | 687.7 (din care 62% refuzate) | 509.9ms | 62 % | 31508 refuzuri de bulkhead |

Plafonul de concurenta e `PROXY_BULKHEAD_CAPACITY` x numarul de noduri (32 x 3 = 96 cereri in zbor).
Peste el, proxy-ul **refuza** in loc sa acumuleze coada: clientul primeste `503` rapid, iar nodurile
ramanand la o latenta rezonabila (p50 28-83ms la 400 de clienti) in loc sa se prabuseasca toate.
Plafonul de debit (~400 req/s) e dat de store: scrierile se serializeaza pe acelasi fisier SQLite.

Doar citiri, 96 de clienti, 10s - aici cache-ul nu mai e invalidat de scrieri:

| Cache | req/s | p50 | p95 | hit ratio |
| --- | ---: | ---: | ---: | ---: |
| da | 5452.0 | 14.7ms | 32.5ms | 70.2 % |
| nu | 323.6 | 299.4ms | 478.3ms | 0 % |

**x17 debit si x20 latenta**: pe trafic de citire, cache-ul partajat din Redis e diferenta dintre a servi
din proxy si a lovi store-ul la fiecare cerere.

### Degradare verificata manual

| Ce s-a oprit | Ce face sistemul |
| --- | --- |
| `redis` (backend-ul cache-ului) | citirile raspund in continuare `200`, servite de noduri; `CacheBackendErrors` creste, `cachedEntries` devine 0, **zero cereri esuate**; costul masurat e ~5ms per citire (p50 11.5ms -> 16.7ms, debit 391 -> 394 req/s) |
| `redis`, scriere in acelasi timp | scrierea reuseste (`201`), invalidarea nu are unde sa se duca si se logheaza ca `Error` (singurul caz care poate lasa o valoare veche in alta instanta) |
| `redis` pornit din nou | prima citire e miss, se stocheaza, urmatoarea e `HIT`; cache-ul reporneste de la generatia 0 (Redis nu persista nimic), o linie de log marcheaza revenirea |
| toate cele 3 noduri DW | `503 UpstreamUnavailable`; primele 3 cereri costa ~4s (3 incercari x deadline-ul de 2s), apoi breaker-ele se deschid si refuzul vine in ~0.1s; `/proxy/health` si `/metrics` raspund in 7ms tot timpul |
| nodurile repornite | prima cerere care nimereste un breaker *half-open* il inchide si traficul revine (0.92s, apoi 6ms) |

Doua lucruri de retinut la citirea cifrelor:

- `/metrics` e **cumulativ** de la pornirea proxy-ului, iar fereastra de latente e ultima
  `PROXY_LATENCY_WINDOW` cereri. Pentru comparatii curate intre scenarii se reporneste proxy-ul;
  raportul tiparit de `LoadTest` e per rulare si e masuratoarea de referinta.
- `p99` la scriere e dominat de store: toate nodurile DW scriu in acelasi fisier SQLite, deci scrierile se
  serializeaza intre ele (de aici si `max` de ordinul secundelor, la citiri plafonul fiind de ~10ms).
  E limita recomandarii din enunt de a folosi Cassandra: store-ul partajat scapa de sincronizarea intre
  instante, dar un singur fisier SQLite nu scaleaza la scriere.

## Configurare

DW: `DW_NODE_NAME`, `DW_BIND_IP`, `DW_BIND_PORT`, `DW_DB_PATH`, `DW_LOG_PATH`, `DW_ACK_TIMEOUT_MS`,
`DW_MAX_ATTEMPTS`, `DW_MAX_BATCH`, `DW_RETRY_DELAY_MS`.

Proxy: `PROXY_BIND_IP`, `PROXY_BIND_PORT`, `PROXY_LOG_PATH`, `PROXY_UPSTREAMS` (`nume=adresa`, separate prin virgula),
`PROXY_CACHE_TTL_MS`, `PROXY_REDIS` (implicit `redis:6379`), `PROXY_REDIS_PREFIX` (implicit `proxy:cache`),
`PROXY_REDIS_TIMEOUT_MS` (implicit 200), `PROXY_UPSTREAM_TIMEOUT_MS`, `PROXY_MAX_ATTEMPTS`,
`PROXY_BACKOFF_BASE_MS`, `PROXY_BACKOFF_MAX_MS`, `PROXY_JITTER_FRACTION`, `PROXY_BREAKER_FAILURES`,
`PROXY_BREAKER_OPEN_MS`, `PROXY_BULKHEAD_CAPACITY`, `PROXY_BULKHEAD_WAIT_MS`, `PROXY_LATENCY_WINDOW`,
`PROXY_MAX_BODY_BYTES`, `PROXY_CACHE_ENABLED` (`true`/`false`), `PROXY_CLIENT_KEEPALIVE_MS`,
`PROXY_MAX_CLIENT_CONNECTIONS` (0 = fara limita).

Clienti: `WAREHOUSE_URL`, `WAREHOUSE_FORMAT` (`json`/`xml`), `WAREHOUSE_TIMEOUT_MS`, plus `RECEIVER_NAME`,
`RECEIVER_SUBJECTS` (lista separata prin virgula; fara ea, receiverul intreaba), `RECEIVER_POLL_MS`,
`RECEIVER_BATCH_SIZE`, `RECEIVER_EXTEND_MS`, `RECEIVER_EFFECTS_DIR`, `RECEIVER_LOG_DIR` si, pentru sender,
`SENDER_NAME` (implicit numele masinii, adica id-ul containerului) si `SENDER_LOG_DIR`.

Fisierele de log si de efecte sunt **per instanta**: `receiver-http-<nume>.log`, `effects-http-<nume>.log`,
`sender-http-<nume>.log`, ca mai multi clienti sa poata rula in acelasi timp fara sa se bata pe acelasi
fisier. `RECEIVER_LOG_PATH` / `SENDER_LOG_PATH` raman valabile si au prioritate, pentru o rulare singura.

LoadTest: `LOAD_CONCURRENCY`, `LOAD_DURATION_MS`, `LOAD_WARMUP_MS`, `LOAD_READ_PERCENT`, `LOAD_SUBJECT`,
`LOAD_PAGE_LIMIT`, `LOAD_SEED`; pentru `--scenarios`: `LOAD_SCENARIOS` (lista, implicit toate),
`LOAD_FAULT_NODE_URL` (`http://localhost:7001`), `LOAD_RESULTS_DIR`, `LOAD_SETTLE_MS` (6000), `LOAD_SLOW_MS` (3000).

## Decizii si limitari

Deciziile, cu alternativele comparate, sunt in `doc/adr/` (ADR 0001-0007). Limitari asumate:

- store-ul e un fisier SQLite comun, deci totul ruleaza pe un singur host (ADR 0001);
- un singur proxy, cu starea (cache, breaker-e) in memorie (ADR 0005);
- dupa o scriere incerta, consistenta cache-ului e marginita de TTL (ADR 0004);
- un nod care inchiriaza dupa ce proxy-ul a renuntat la el poate lasa livrari inchiriate pana la lease (ADR 0007).

O variabila numerica scrisa gresit opreste pornirea (`EnvironmentReader` arunca), nu cade silentios pe default.
