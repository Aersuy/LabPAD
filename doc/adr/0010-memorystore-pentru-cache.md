# ADR 0010 - Memorystore for Redis in locul containerului Redis

Stare: Acceptat (2026-12-04). Completeaza ADR 0008 (ce se tine in Redis ramane identic).

## Context

Cache-ul de raspunsuri al proxy-ului traieste in Redis (ADR 0008): un container `redis:7-alpine`
fara persistenta, cu `volatile-lru`. In cloud trebuie decis cine il ruleaza.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. Container Redis pe VM-ul edge | gratuit, identic cu local | inca un proces pe 1 GB RAM; il administram noi; cade odata cu VM-ul |
| **B. Memorystore for Redis, Basic, 1 GB** | serviciu gestionat (patch-uri, monitorizare, inlocuirea nodului); cerinta "inlocuiti Cache-ul cu un serviciu al providerului" | cea mai scumpa piesa (~35 USD/luna, din credite); un hop de retea |
| C. Memorystore for Valkey / Redis Cluster | scalare | minim mai mare; cluster-ul cere hash tag-uri (le avem) dar nu aduce nimic la un singur proxy |
| D. Firestore cu TTL ca cache | Always Free | scripturile Lua atomice ale ADR 0008 nu exista acolo: invalidarea pe generatie ar trebui reproiectata |

## Decizie

Optiunea B. **Nicio linie de cod nu se schimba**: proxy-ul primeste `PROXY_REDIS=<ip privat>:6379`.
`maxmemory-policy` implicit in Memorystore este `volatile-lru`, exact politica pe care ADR 0008 se
bazeaza (contorul de generatie, singura cheie fara expirare, nu e evacuat).

`PROXY_REDIS_TIMEOUT_MS` creste de la 200 la 300 ms: serviciul e pe alt host, iar degradarea la cache
cazut ramane cea masurata in partea 3.

## Consecinte

- Accesibil doar prin IP privat (private service access), fara AUTH si fara TLS in tranzit (o
  instanta Basic in VPC privat). Pentru TLS: `transit_encryption_mode` si `,ssl=true` in `PROXY_REDIS`.
- Daca Memorystore nu raspunde, proxy-ul serveste din noduri (ADR 0008) si `get_system_health` din
  serverul MCP raporteaza explicit "cache backend failed".
- E prima resursa de oprit cand creditele scad: fara ea sistemul merge, doar fara cache.
