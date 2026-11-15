# ADR 0006 - Detectie pasiva a nodurilor cazute, fara polling pe /health

Stare: Acceptat (2026-11-15)

## Context

Fiecare nod DW expune `GET /health`. Un comentariu din cod spunea ca proxy-ul face polling pe acest
endpoint; nu era adevarat: proxy-ul nu il apeleaza, iar `docker-compose.yml` nu are nici el `healthcheck`.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Pasiv**: breaker-ul fiecarui nod se deschide dupa esecuri reale (5xx, timeout, transport) | nicio cerere in plus; masoara exact ce vede clientul (inclusiv un nod "viu" dar lent) | primele cereri spre un nod abia cazut platesc esecul (un timeout sau un refuz) pana se deschide breaker-ul |
| B. Activ: proxy-ul interogheaza `/health` periodic | scoate nodul din rotatie inainte sa-l loveasca trafic | un `/health` care raspunde `ok` nu dovedeste ca nodul serveste bine (un nod lent sau cu storage blocat trece verificarea); cereri in plus; inca o stare de sincronizat cu breaker-ul |
| C. Ambele | detectie rapida si reala | complexitate dubla pentru castig mic la trei noduri |
| D. Healthcheck docker | docker vede nodul nesanatos | imaginea `aspnet` nu are `curl`; docker nu scoate nodul din rotatia proxy-ului |

## Decizie

Optiunea A. Breaker-ul per nod (ADR 0003) e mecanismul de detectie; `/health` ramane o sonda manuala.

## Consecinte

- Dupa ce un nod cade, cel mult `PROXY_BREAKER_FAILURES` (5) cereri platesc esecul, apoi nodul e refuzat
  instant. Cu retry pe alt nod, clientul nu vede eroarea (masuratorile din `doc/results`).
- Revenirea e detectata tot pasiv: dupa `PROXY_BREAKER_OPEN_MS`, starea half-open lasa o cerere de proba.
- Comentariile din `NodeContracts.cs`, `NodeController.cs` si tabelul din `httpApiV3.md` au fost corectate.
