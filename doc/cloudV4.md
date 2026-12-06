## Partea 4 - Aplicatia in nori (Google Cloud)

Sistemul din partea 3 (sender -> proxy -> trei noduri data-warehouse -> receiver) ruleaza in Google
Cloud. Functionalitatea e aceeasi; se schimba **unde** si **cu ce** ruleaza: VM-uri Compute Engine,
containere din Artifact Registry, store-ul in Cloud SQL, cache-ul in Memorystore, intrarea publica
HTTPS printr-un serviciu Cloud Run, totul creat de Terraform si livrat de GitHub Actions. In plus, un
server MCP ii permite lui Claude sa observe si sa opereze sistemul.

(Prima varianta a infrastructurii a fost scrisa pentru AWS; s-a trecut la Google Cloud pentru ca
contul disponibil e un Free Trial GCP. Codul aplicatiei nu s-a schimbat la mutare, doar
`infra/`, `deploy/`, `tools/cloud/`, jobul de CD si cititorul de loguri al serverului MCP.)

### Ce sarcina acopera fiecare parte

| Sarcina din enunt | Implementare | Unde |
| --- | --- | --- |
| Optiunea 2: migrarea in cloud (instante, aplicatii, reverse proxy, diagrama) | 2 VM-uri e2-micro: `edge` (nginx + proxy + MCP) si `warehouse` (dw-1..dw-3); nginx ca reverse proxy in fata smart proxy-ului | `infra/terraform/compute.tf`, `deploy/` |
| CI/CD | GitHub Actions: build + 370 teste (si integrare pe PostgreSQL) la fiecare push/PR; deploy doar daca trec | `.github/workflows/ci-cd.yml`, ADR 0011 |
| Containere | 3 imagini Docker in Artifact Registry, rulate cu Docker Compose pe VM-uri; poarta HTTPS e un container pe Cloud Run | `tools/cloud/build-images.sh`, `gateway.tf`, ADR 0011 |
| Servicii cloud in locul dependentelor | SQLite -> **Cloud SQL PostgreSQL**; Redis -> **Memorystore**; HTTPS -> **Cloud Run**; loguri -> **Cloud Logging**; secrete -> **Secret Manager** | ADR 0009, 0010 |
| Automatizarea provizionarii | Terraform pentru tot mediul (inclusiv API-urile si IAM); startup script pentru configurarea VM-urilor | `infra/terraform/`, ADR 0012 |
| Integrare AI | Server MCP (custom connector Claude): sanatate, livrari, loguri, fault injection | `src/integration-service/WarehouseMcp`, ADR 0013 |

### Diagrama

```mermaid
flowchart LR
    subgraph Internet
        C[sender / receiver / curl]
        CL[Claude<br/>custom connector]
        GH[GitHub Actions]
    end

    RUN[Cloud Run labpad-gateway<br/>HTTPS, Caddy pass-through]

    subgraph VPC["VPC labpad-vpc, subnet 10.40.0.0/24 (us-central1)"]
        subgraph EDGE["VM labpad-edge (e2-micro)"]
            NG[nginx :80]
            PX[reverse proxy :7000<br/>round robin, retry, breaker, cache]
            MCP[MCP server :7100]
        end
        subgraph WH["VM labpad-warehouse (e2-micro)"]
            D1[dw-1 :7001]
            D2[dw-2 :7002]
            D3[dw-3 :7003]
        end
    end

    subgraph PSA["Private service access (IP privat)"]
        SQL[(Cloud SQL PostgreSQL 16<br/>db-f1-micro)]
        MEM[(Memorystore Redis 7.2<br/>Basic 1 GB)]
    end

    LOG[Cloud Logging]
    AR[Artifact Registry: 3 imagini]
    SM[Secret Manager:<br/>conexiunea DB, token MCP]
    IAP[Identity-Aware Proxy<br/>SSH]

    C --> RUN
    CL -- /mcp/token --> RUN
    RUN -- Direct VPC egress --> NG
    NG -- / --> PX
    NG -- /mcp/ --> MCP
    MCP --> PX
    MCP -. /admin/fault .-> D1 & D2 & D3
    PX --> D1 & D2 & D3
    PX <--> MEM
    D1 & D2 & D3 --> SQL
    EDGE & WH -. gcplogs .-> LOG
    MCP -. citeste .-> LOG
    GH -- WIF: push imagini --> AR
    GH -- WIF: gcloud compute ssh --> IAP
    IAP -. deploy.sh .-> EDGE & WH
    EDGE & WH -. pull .-> AR
    EDGE & WH -. la deploy .-> SM
```

Straturi de load balancing (PAD L3.1, "layered load balancing"): Cloud Run (L7 gestionat, TLS,
scaleaza la zero) -> nginx (reverse proxy clasic, rutare pe cale, blocheaza `/admin`) -> smart
proxy-ul din partea 3 (round robin peste noduri, retry, breaker, cache) -> noduri.

Securitate de retea: VM-urile nu accepta nimic din internet. nginx accepta doar din subnet (poarta
Cloud Run intra in VPC cu adrese din subnet), nodurile doar de la VM-ul edge, SSH doar din plaja
Identity-Aware Proxy. Cloud SQL si Memorystore nu au adrese publice.

Numar de instante: M = 3 noduri + proxy + SGBD + cache = 6; folosim 2 VM-uri plus 2 servicii
gestionate si un serviciu Cloud Run (enuntul permite intre 2 si M).

### Cum se ridica de la zero

Preconditii: Google Cloud CLI autentificat (`gcloud auth login` si
`gcloud auth application-default login`, pentru Terraform), un proiect cu facturare (Free Trial),
Terraform, Docker, Git Bash.

```
bash tools/cloud/infra-up.sh <project-id>   # terraform apply (~15 min), scrie deploy/gcp-target.env
bash tools/cloud/build-images.sh            # 3 imagini -> Artifact Registry (sau lasati CD-ul)
bash tools/cloud/deploy.sh                  # IAP SSH pe ambele VM-uri + smoke test prin HTTPS
bash tools/cloud/mcp-url.sh                 # URL-ul pentru Claude (secret)
```

Dupa ce `deploy/gcp-target.env` (proiect, provider WIF, service account) e in repository, fiecare
push pe `master` sau `lab4` face build, teste, imagini si deploy automat.

Totul se sterge cu `bash tools/cloud/infra-down.sh`.

### Livrare, rollback si dovezi

- **Nicio rulare verde fara livrare**: daca `deploy/gcp-target.env` nu numeste un mediu, jobul de
  deploy pica cu eroare in loc sa fie sarit, deci un pipeline verde inseamna ca acel commit ruleaza
  in cloud.
- **Rolling**: `deploy/deploy.sh` inlocuieste serviciile unul cate unul si asteapta ca fiecare sa
  raspunda inainte de urmatorul; cele trei noduri nu se mai repornesc impreuna, deci proxy-ul
  gaseste mereu noduri care raspund.
- **Rollback automat**: daca livrarea sau smoke test-ul pica, `tools/cloud/deploy.sh` livreaza din
  nou versiunea pe care o rulau VM-urile (`/opt/labpad/current-version`) si iese cu cod de eroare.
  La cerere: `bash tools/cloud/deploy.sh <commit-vechi>`.
- **Smoke test**: `bash tools/cloud/smoke-test.sh` verifica lantul complet prin URL-ul public si
  faptul ca `/admin`, `/proxy/admin` si un token MCP gresit nu trec. Il ruleaza si pipeline-ul.
- **Dovezi in repository**: `bash tools/cloud/collect-evidence.sh` scrie `doc/results/cloud-<data>/`
  cu smoke test-ul si rularile pipeline-ului (verdictul fiecarui pas, din API-ul public GitHub).
  Ultima rulare: [cloud-20261206-173256](results/cloud-20261206-173256/README.md).

Detaliile si alternativele: ADR 0011.

### Verificare

```
. deploy/gcp-target.env; URL=$PUBLIC_URL
curl $URL/health                       # un nod raspunde prin Cloud Run -> nginx -> proxy
curl $URL/proxy/upstreams              # breaker-ul fiecarui nod
curl "$URL/messages?limit=5"
curl $URL/metrics                      # hit-uri Memorystore, latente p50/p95/p99
curl -i $URL/admin/fault               # 403: instrumentele de laborator nu sunt publice
```

Clientii din partea 3 functioneaza neschimbati, doar cu alt URL (HTTPS):

```
docker compose run --rm -e WAREHOUSE_URL=$URL -e RECEIVER_NAME=alice -e RECEIVER_SUBJECTS=orders -e WAREHOUSE_FORMAT=json receiver-http
docker compose run --rm -e WAREHOUSE_URL=$URL sender-http
```

Local, aceeasi topologie (PostgreSQL in loc de SQLite, nginx cu configuratia din cloud pe :8080):

```
docker compose -f docker-compose.yml -f docker-compose.cloud-local.yml up -d --build proxy mcp nginx
curl http://localhost:8080/health
```

### Claude - custom connector

1. `bash tools/cloud/mcp-url.sh` afiseaza `https://labpad-gateway-<...>.run.app/mcp/<token>`.
2. claude.ai -> Settings -> Connectors -> **Add custom connector**: un nume (LabPAD) si URL-ul de mai
   sus, fara OAuth.
3. Intr-o conversatie, activati connectorul si intrebati, de exemplu:
   - "Este sistemul LabPAD sanatos? Daca nu, ce nod e problema si ce spun logurile lui?"
   - "Fa nodul dw-2 lent (1500 ms), trimite cateva mesaje si explica ce a facut proxy-ul; apoi curata."
   - "Sunt mesaje nelivrate? La ce receiveri si de ce?"
   - "Ce versiune ruleaza acum?"

Uneltele si regulile lor: ADR 0013.

### Cost (Free Trial: 300 USD credit, 90 de zile)

| Resursa | Always Free | Altfel (aprox., us-central1) |
| --- | --- | --- |
| VM e2-micro (2) | 1 VM/luna in us-central1 | ~7 USD/luna al doilea |
| Cloud SQL db-f1-micro, 10 GB HDD | nu | ~10 USD/luna |
| Memorystore Redis Basic 1 GB | nu | ~35 USD/luna |
| Cloud Run (scaleaza la zero) | 2M cereri/luna | ~0 |
| Artifact Registry | 0.5 GB | centi |
| Secret Manager, Cloud Logging | 6 versiuni / 50 GB | ~0 |
| IPv4 externe pe VM-uri (2) | nu | ~3 USD/luna fiecare |

In total ~60 USD/luna, adica ~2 USD/zi din credit. `infra-down.sh` opreste orice cost cand
laboratorul s-a terminat; Memorystore e primul de sters daca trebuie economisit (ADR 0010).

### Jurnalul comenzilor

Toate comenzile rulate pentru aceasta parte, in ordine, cu rezultatul: [commands-log.md](commands-log.md).
