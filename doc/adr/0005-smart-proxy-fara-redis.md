# ADR 0005 - Smart proxy: conexiuni pastrate pe ambele parti; Redis nu e folosit

Stare: Acceptat (2026-11-15)

## Context

Enuntul cere un "smart-proxy, pentru pastrarea conexiunilor spre clienti" si recomanda Redis "ca sistem
de stocare a conexiunilor". Varianta initiala argumenta doar partea spre noduri (un `HttpClient` cu
conexiuni reutilizate spre DW), desi enuntul vorbeste de partea spre clienti.

## Interpretare

Intr-un reverse proxy HTTP exista doua seturi de conexiuni:

1. **client -> proxy**: Kestrel tine conexiunile HTTP/1.1 persistente (keep-alive), deci un client care
   trimite mai multe cereri o reutilizeaza pe aceeasi, iar clientii (`WarehouseClientFactory`) folosesc un
   `HttpClient` pooled care o pastreaza. Acum timeout-ul e explicit si configurabil
   (`PROXY_CLIENT_KEEPALIVE_MS`, 130 s), cu limita optionala (`PROXY_MAX_CLIENT_CONNECTIONS`), iar
   `/metrics` arata `ClientConnectionsAccepted`, `ClientConnectionsOpen` si `RequestsPerClientConnection`.
   Un raport mult peste 1 e dovada ca, in practica, conexiunile clientilor sunt pastrate si refolosite.
2. **proxy -> DW**: un `SocketsHttpHandler` comun pastreaza si refoloseste conexiunile TCP spre fiecare nod.

## Optiuni considerate pentru Redis

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. Fara Redis (o singura instanta de proxy, starea in memorie) | nimic de rulat in plus; starea (cache, breaker, contoare) e locala si rapida | la repornirea proxy-ului cache-ul si breaker-ele pornesc de la zero |
| B. Redis pentru cache-ul de raspunsuri | cache comun pentru mai multe instante de proxy | un hop de retea in plus pe fiecare hit; invalidarea trebuie facuta in Redis |
| C. Redis pentru "conexiuni" (sesiuni / afinitate client -> nod) | util daca nodurile ar avea stare per client | nodurile DW nu au stare per client (ADR 0002), deci nu exista nimic de pastrat |
| D. Redis pentru starea breaker-elor | breaker comun intre instante de proxy | are sens doar cu mai multe instante de proxy |

## Decizie

Optiunea A. Exista un singur proxy, iar nodurile DW nu au stare legata de un client, deci nu exista
"conexiuni" de stocat in Redis. O conexiune TCP nu poate fi oricum mutata intr-un store extern: ce se poate
stoca e starea asociata ei (sesiune, afinitate), pe care sistemul nu o are.

## Consecinte

- Proxy-ul e un singur punct de cadere. Pentru mai multe instante de proxy ar deveni necesare B si D, adica
  Redis ar avea un rol real.
- Storage-ul ramane SQLite comun, valabil pe un singur host (ADR 0001); Cassandra ar fi pasul urmator
  pentru mai multe masini.
