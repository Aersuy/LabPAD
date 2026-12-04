# Decizii de arhitectura (ADR) - partile 3 si 4

Fiecare ADR descrie o decizie, alternativele comparate si consecintele ei. Formatul: context,
optiuni considerate, decizie, consecinte. Starea "Acceptat" inseamna ca decizia e cea implementata.

| ADR | Decizie |
| --- | --- |
| [0001](0001-store-sqlite-comun.md) | Un singur store SQLite comun pentru toate nodurile DW |
| [0002](0002-livrare-pull.md) | Receiverul trage livrarile (pull cu lease), DW nu le impinge |
| [0003](0003-politici-proxy.md) | Politicile proxy-ului: round robin, timeout, retry cu backoff si jitter, breaker, bulkhead |
| [0004](0004-consistenta-cache.md) | Cache cu TTL, invalidare la orice scriere si contor de generatie |
| [0005](0005-smart-proxy-fara-redis.md) | Smart proxy = conexiuni pastrate pe ambele parti; nu exista "conexiuni" de stocat in Redis (partea despre cache e inlocuita de 0008) |
| [0006](0006-detectie-pasiva-a-nodurilor.md) | Nodurile cazute sunt detectate pasiv, de breaker, fara polling pe /health |
| [0007](0007-pull-idempotent.md) | Pull-ul de livrari e idempotent prin `pullId`; fara `pullId` proxy-ul nu il reincearca |
| [0008](0008-redis-pentru-cache-partajat.md) | Redis e store-ul cache-ului de raspunsuri, deci cache-ul si invalidarea sunt comune instantelor de proxy |
| [0009](0009-cloud-sql-postgres-ca-store.md) | In cloud store-ul e Cloud SQL for PostgreSQL, ales prin `DW_DB_PROVIDER`; SQLite ramane local |
| [0010](0010-memorystore-pentru-cache.md) | Cache-ul proxy-ului in Memorystore for Redis, fara schimbari de cod |
| [0011](0011-ci-cd-containere-registry-iap.md) | CI/CD cu GitHub Actions: teste, imagini in Artifact Registry, livrare prin IAP SSH, autentificare WIF |
| [0012](0012-infrastructura-ca-cod-terraform.md) | Tot mediul Google Cloud in Terraform; VM-urile configurate de startup script |
| [0013](0013-server-mcp-pentru-claude.md) | Server MCP: Claude observa si opereaza sistemul (sanatate, livrari, loguri, fault injection) |
