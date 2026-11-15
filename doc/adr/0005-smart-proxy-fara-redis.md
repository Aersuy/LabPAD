# ADR 0005 - Smart proxy: conexiuni pastrate pe ambele parti; Redis nu e folosit

Stare: Acceptat (2026-11-15) pentru partea despre conexiuni; concluzia despre Redis e **inlocuita de
ADR 0008**, care foloseste Redis ca store al cache-ului de raspunsuri (optiunea B de mai jos).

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
| **B. Redis pentru cache-ul de raspunsuri** (adoptata ulterior, ADR 0008) | cache comun pentru mai multe instante de proxy | un hop de retea in plus pe fiecare hit; invalidarea trebuie facuta in Redis |
| C. Redis pentru "conexiuni" (sesiuni / afinitate client -> nod) | util daca nodurile ar avea stare per client | nodurile DW nu au stare per client (ADR 0002), deci nu exista nimic de pastrat |
| D. Redis pentru starea breaker-elor | breaker comun intre instante de proxy | are sens doar cu mai multe instante de proxy |

## Decizie

Pentru **conexiuni**: nimic de stocat in Redis. O conexiune TCP nu poate fi mutata intr-un store extern;
ce s-ar putea stoca e starea asociata ei (sesiune, afinitate), pe care sistemul nu o are, pentru ca
nodurile DW nu au stare legata de un client (optiunea C de mai sus).

Pentru **cache**: initial optiunea A (in memoria procesului), inlocuita de optiunea B in ADR 0008 - cu
cache-ul in Redis, invalidarea e comuna tuturor instantelor de proxy.

## Consecinte

- Partea spre clienti e masurabila: un `RequestsPerClientConnection` mult peste 1 arata ca o conexiune de
  client duce multe cereri.
- Cu cache-ul in Redis (ADR 0008), mai multe instante de proxy devin posibile fara sa serveasca valori
  vechi una dupa alta; D (breaker comun) ar avea rost doar la multe instante.
- Storage-ul de date ramane SQLite comun, valabil pe un singur host (ADR 0001); Cassandra ar fi pasul
  urmator pentru mai multe masini.
