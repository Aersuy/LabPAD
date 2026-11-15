# ADR 0002 - Receiverul trage livrarile (pull cu lease)

Stare: Acceptat (2026-11-08)

## Context

In partea 2, brokerul gRPC impingea livrarile pe un stream deschis. Peste HTTP, cu trei noduri DW in
spatele unui proxy, un stream deschis ar lega receiverul de un singur nod. Enuntul cere pull-request
(interogari repetate) si accepta optional push.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Pull**: `GET /subscriptions/{name}/deliveries` inchiriaza livrarile scadente, receiverul confirma cu `POST .../ack` | nicio stare de conexiune pe nod, orice nod raspunde, trece prin proxy ca orice cerere; exact metoda din enunt | latenta de pana la un interval de polling; cereri in gol cand nu e nimic; GET-ul schimba stare, deci nu e "safe" in sens HTTP (vezi ADR 0004 si 0007) |
| B. Push: DW face `POST` spre receiver cand apare un mesaj | latenta minima | receiverul trebuie sa fie server HTTP accesibil; DW trebuie sa stie adresa si sa reincerce; ocoleste proxy-ul |
| C. Long polling | latenta mica fara push | o cerere tinuta deschisa ocupa un slot de bulkhead si se loveste de timeout-ul de 2 s al proxy-ului |
| D. SSE / WebSocket | push peste HTTP | conexiune lunga legata de un nod, deci de un upstream al proxy-ului; aceeasi problema ca stream-ul din partea 2 |

## Decizie

Optiunea A, cu lease de `DW_ACK_TIMEOUT_MS` (30 s) si `extend` pentru consumatorii lenti.

## Consecinte

- Nodurile DW sunt interschimbabile, ceea ce face posibil load balancing-ul fara afinitate.
- Pull-ul nu se cacheaza niciodata (`CachePolicy`).
- Pull-ul nu e idempotent prin natura lui; ADR 0007 il face idempotent, ca proxy-ul sa-l poata reincerca.
