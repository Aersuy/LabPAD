# ADR 0010 - Amazon ElastiCache in locul containerului Redis

Stare: Acceptat (2026-12-03). Completeaza ADR 0008 (ce se tine in Redis ramane identic).

## Context

Cache-ul de raspunsuri al proxy-ului traieste in Redis (ADR 0008): un container `redis:7-alpine`
fara persistenta, cu `volatile-lru`. In cloud trebuie decis cine il ruleaza.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. Container Redis pe instanta edge | gratuit, identic cu local | inca un proces pe 1 GB RAM; il administram noi; cade odata cu instanta |
| **B. ElastiCache for Redis, un nod cache.t3.micro** | serviciu gestionat (patch-uri, monitorizare, inlocuire automata a nodului); cerinta "inlocuiti Cache-ul cu un serviciu al providerului" | un hop de retea in plus; cost dupa free tier |
| C. ElastiCache Serverless | fara dimensionare | pret minim mai mare decat un nod mic |
| D. DynamoDB ca cache (TTL) | free tier permanent | scripturile Lua atomice ale ADR 0008 nu exista acolo: invalidarea pe generatie ar trebui reproiectata |

## Decizie

Optiunea B. **Nicio linie de cod nu se schimba**: proxy-ul primeste `PROXY_REDIS=<endpoint>:6379`.
Grupul de parametri implicit `default.redis7` are deja `maxmemory-policy volatile-lru`, exact politica
pe care ADR 0008 se bazeaza (contorul de generatie, singura cheie fara expirare, nu e evacuat).

`PROXY_REDIS_TIMEOUT_MS` creste de la 200 la 300 ms: serviciul e intr-un alt host (posibil alta
zona de disponibilitate), iar degradarea la cache cazut ramane cea masurata in partea 3.

## Consecinte

- Accesibil doar din security group-ul instantei edge; fara criptare in tranzit (cluster cu un nod,
  in VPC privat). Pentru TLS ar trebui un replication group si `,ssl=true` in `PROXY_REDIS`.
- Daca ElastiCache nu raspunde, proxy-ul serveste din noduri (ADR 0008) si `get_system_health` din
  serverul MCP raporteaza explicit "cache backend failed".
