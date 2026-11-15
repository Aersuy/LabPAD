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
| `GET` | `/subscriptions/{receiverName}/deliveries?limit=` | receiver | **pull-request**: cere livrarile scadente |
| `POST` | `/subscriptions/{name}/deliveries/{id}/ack` | receiver | confirma livrarea |
| `POST` | `/subscriptions/{name}/deliveries/{id}/nack` | receiver | respinge (`retryable` true/false) |
| `POST` | `/subscriptions/{name}/deliveries/{id}/extend` | receiver | prelungeste lease-ul |
| `GET` | `/messages/{messageId}/deliveries` | nodul sursa | **pull-request**: ce s-a intamplat cu mesajul trimis |
| `GET` | `/health` | operator (curl) | starea nodului; proxy-ul **nu** o interogheaza si docker-compose nu are healthcheck, vezi ADR 0006 |
| `GET`/`POST` | `/admin/fault` | demo | face nodul lent / indisponibil |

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
decat TTL-ul e aruncata in loc sa fie servita. Orice scriere reusita invalideaza imediat familia `/message`.
Raspunsul poarta `X-Proxy-Cache: HIT|MISS` si `X-Proxy-Upstream: <nod>`.

**Load balancing.** Round robin: fiecare cerere porneste de la nodul urmator, iar restul rotatiei e ordinea de
failover, deci un nod picat costa doar prima incercare.

**Timeout.** Deadline per incercare (`PROXY_UPSTREAM_TIMEOUT_MS`), impus cu token, nu cu `HttpClient.Timeout`,
ca cele doua sa nu poata fi in dezacord.

**Retry cu backoff si jitter.** Maxim `PROXY_MAX_ATTEMPTS` incercari, delay exponential plafonat la
`PROXY_BACKOFF_MAX_MS`, cu *equal jitter* (`PROXY_JITTER_FRACTION`, 0.5 implicit): delay-ul cade in
`[exp*(1-f), exp]`. Jitter-ul imprastie reincercarile clientilor concurenti in loc sa loveasca nodul care
se reface toti in acelasi moment. Toate scrierile API-ului sunt idempotente (PUT pe id de mesaj,
ack/nack/extend pe (mesaj, receiver) cu garda pe status), deci o reincercare nu poate dubla un efect.

**Circuit breaker.** Unul per nod: `PROXY_BREAKER_FAILURES` esecuri consecutive il deschid pentru
`PROXY_BREAKER_OPEN_MS`, apoi *half-open* lasa exact o cerere de proba - reusita inchide breaker-ul, eroarea
il redeschide. Un `4xx` e nodul care functioneaza corect si respinge cererea, deci **nu** conteaza ca eroare;
doar `5xx`, timeout si erorile de transport conteaza. Cu breaker-ul deschis, un nod mort costa un refuz imediat
in loc de un timeout.

**Limitarea concurentei (bulkhead).** `PROXY_BULKHEAD_CAPACITY` cereri in zbor per nod. Cand e saturat,
cererea e refuzata pe loc si trimisa altui nod in loc sa se aseze la coada: un nod lent tine doar sloturile
lui, nu intreaga capacitate a proxy-ului. Bulkhead-ul e luat inaintea breaker-ului, ca o cerere refuzata sa
elibereze mereu ce a ocupat.

**Smart proxy.** Un singur `HttpClient` cu `SocketsHttpHandler` pooled, deci conexiunile TCP spre nodurile DW
sunt pastrate si reutilizate, nu redeschise la fiecare cerere.

Daca nicio incercare nu reuseste, proxy-ul raspunde `503 UpstreamUnavailable` in numele nodurilor - degradare
controlata, clientul primeste un refuz rapid in loc sa atarne. Daca nodurile au raspuns `5xx`, se intoarce
raspunsul lor, nu unul inventat.

## Masurare: p50 / p95 / p99

`GET /metrics` (JSON sau XML) da, pentru o fereastra de ultimele `PROXY_LATENCY_WINDOW` cereri:
latenta end-to-end si cea a cache hit-urilor, plus `CacheHits`, `CacheMisses`, `CacheInvalidations`,
`UpstreamAttempts`, `UpstreamFailures`, `Retries`, `BreakerShortCircuits`, `BulkheadRejections`,
`FailedRequests` si, per nod, starea breaker-ului, cereri in zbor si distributia lui de latente.

Percentilele sunt *nearest-rank*, fara interpolare, deci valoarea raportata a fost efectiv observata.
Atentie la citire: cu 100 de cereri, o singura cerere lenta se vede in `max`, nu in `p99`.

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

### Masuratori observate

Doua noduri, 16 clienti, 80% citiri, fereastra de 6s dupa 1s de warmup, timeout de 2s pe incercare,
breaker la 5 esecuri (o singura masina, deci cifrele sunt orientative):

| Scenariu | req/s | p50 | p95 | p99 | cereri eșuate |
| --- | --- | --- | --- | --- | --- |
| ambele noduri sanatoase | 805 | 0.5ms | 13.9ms | 479ms | 0 |
| `dw-1` lent (3s) | 441 | 0.6ms | 169ms | 681ms | 0 |
| `dw-1` indisponibil (100%) | 568 | 0.6ms | 74ms | 512ms | 0 |

Niciun client nu primeste eroare in niciun scenariu: se pierde doar debit. Nodul indisponibil e **mai ieftin**
decat nodul lent (568 vs 441 req/s, p95 74ms vs 169ms) pentru ca un breaker deschis refuza instant, in timp
ce un nod lent costa 2s de timeout pe fiecare incercare pana se deschide breaker-ul.

Doua lucruri de reținut la citirea cifrelor:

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
`PROXY_CACHE_TTL_MS`, `PROXY_CACHE_MAX_ENTRIES`, `PROXY_UPSTREAM_TIMEOUT_MS`, `PROXY_MAX_ATTEMPTS`,
`PROXY_BACKOFF_BASE_MS`, `PROXY_BACKOFF_MAX_MS`, `PROXY_JITTER_FRACTION`, `PROXY_BREAKER_FAILURES`,
`PROXY_BREAKER_OPEN_MS`, `PROXY_BULKHEAD_CAPACITY`, `PROXY_BULKHEAD_WAIT_MS`, `PROXY_LATENCY_WINDOW`,
`PROXY_MAX_BODY_BYTES`.

Clienti: `WAREHOUSE_URL`, `WAREHOUSE_FORMAT` (`json`/`xml`), `WAREHOUSE_TIMEOUT_MS`, plus `RECEIVER_NAME`,
`RECEIVER_POLL_MS`, `RECEIVER_BATCH_SIZE`, `RECEIVER_EXTEND_MS`, `RECEIVER_EFFECTS_DIR`.

LoadTest: `LOAD_CONCURRENCY`, `LOAD_DURATION_MS`, `LOAD_WARMUP_MS`, `LOAD_READ_PERCENT`, `LOAD_SUBJECT`,
`LOAD_PAGE_LIMIT`, `LOAD_SEED`.

O variabila numerica scrisa gresit opreste pornirea (`EnvironmentReader` arunca), nu cade silentios pe default.
