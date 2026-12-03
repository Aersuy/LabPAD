## Partea 4 - Aplicatia in nori (AWS)

Sistemul din partea 3 (sender -> proxy -> trei noduri data-warehouse -> receiver) ruleaza in AWS.
Functionalitatea e aceeasi; se schimba **unde** si **cu ce** ruleaza: instante EC2, containere din
ECR, store-ul in RDS, cache-ul in ElastiCache, intrarea publica prin API Gateway, totul creat de
Terraform si livrat de GitHub Actions. In plus, un server MCP ii permite lui Claude sa observe si sa
opereze sistemul.

### Ce sarcina acopera fiecare parte

| Sarcina din enunt | Implementare | Unde |
| --- | --- | --- |
| Optiunea 2: migrarea in cloud (instante, aplicatii, reverse proxy, diagrama) | 2 instante EC2 t3.micro: `edge` (nginx + proxy + MCP) si `warehouse` (dw-1..dw-3); nginx ca reverse proxy in fata smart proxy-ului | `infra/terraform/compute.tf`, `deploy/` |
| CI/CD | GitHub Actions: build + 300+ teste (si integrare pe PostgreSQL) la fiecare push/PR; deploy doar daca trec | `.github/workflows/ci-cd.yml`, ADR 0011 |
| Containere in loc de instante configurate manual | 3 imagini Docker in Amazon ECR, rulate cu Docker Compose pe EC2 | `tools/cloud/build-images.sh`, ADR 0011 |
| Servicii cloud in locul dependentelor | SQLite -> **RDS PostgreSQL**; Redis -> **ElastiCache**; HTTPS -> **API Gateway**; loguri -> **CloudWatch Logs**; secrete -> **SSM Parameter Store** | ADR 0009, 0010 |
| Automatizarea provizionarii | Terraform pentru tot mediul; cloud-init pentru configurarea instantelor | `infra/terraform/`, ADR 0012 |
| Integrare AI | Server MCP (custom connector Claude): sanatate, livrari, loguri, fault injection | `src/integration-service/WarehouseMcp`, ADR 0013 |

### Diagrama

```mermaid
flowchart LR
    subgraph Internet
        C[sender / receiver / curl]
        CL[Claude<br/>custom connector]
        GH[GitHub Actions]
    end

    APIGW[API Gateway HTTP API<br/>HTTPS, throttling]

    subgraph VPC["VPC 10.40.0.0/16 (eu-central-1)"]
        subgraph EDGE["EC2 edge (t3.micro)"]
            NG[nginx :80]
            PX[reverse proxy :7000<br/>round robin, retry, breaker, cache]
            MCP[MCP server :7100]
        end
        subgraph WH["EC2 warehouse (t3.micro)"]
            D1[dw-1 :7001]
            D2[dw-2 :7002]
            D3[dw-3 :7003]
        end
        RDS[(RDS PostgreSQL 16<br/>db.t4g.micro)]
        EC[(ElastiCache Redis 7<br/>cache.t3.micro)]
    end

    CW[CloudWatch Logs]
    ECR[ECR: 3 imagini]
    S3[S3: release bundles]
    SSM[SSM: parametri, secrete,<br/>Run Command]

    C --> APIGW
    CL -- /mcp/token --> APIGW
    APIGW --> NG
    NG -- / --> PX
    NG -- /mcp/ --> MCP
    MCP --> PX
    MCP -. /admin/fault .-> D1 & D2 & D3
    PX --> D1 & D2 & D3
    PX <--> EC
    D1 & D2 & D3 --> RDS
    EDGE & WH -. awslogs .-> CW
    MCP -. citeste .-> CW
    GH -- push imagini --> ECR
    GH -- bundle --> S3
    GH -- send-command --> SSM
    SSM -. deploy.sh .-> EDGE & WH
    EDGE & WH -. pull .-> ECR
```

Straturi de load balancing (PAD L3.1, "layered load balancing"): API Gateway (L7 gestionat, TLS) ->
nginx (reverse proxy clasic, rutare pe cale, blocheaza `/admin`) -> smart proxy-ul din partea 3
(round robin peste noduri, retry, breaker, cache) -> noduri.

Securitate de retea: din internet e deschis doar portul 80 al instantei edge. Nodurile accepta
conexiuni doar de la edge, RDS doar de la warehouse, ElastiCache doar de la edge. Nu exista SSH:
acces la instante prin SSM Session Manager.

Numar de instante: M = 3 noduri + proxy + SGBD + cache = 6; folosim 2 instante EC2 plus 2 servicii
gestionate (enuntul permite intre 2 si M).

### Cum se ridica de la zero

Preconditii: AWS CLI configurat (`aws configure`), Terraform, Docker, Git Bash.

```
bash tools/cloud/infra-up.sh          # terraform init + apply (~10 min), scrie deploy/aws-target.env
bash tools/cloud/build-images.sh      # 3 imagini -> ECR (sau lasati CD-ul sa o faca)
bash tools/cloud/deploy.sh            # S3 + SSM Run Command pe ambele instante + smoke test
bash tools/cloud/mcp-url.sh           # URL-ul pentru Claude (secret)
```

Dupa ce `deploy/aws-target.env` (cu rolul OIDC) e in repository, fiecare push pe `master` sau `lab4`
face build, teste, imagini si deploy automat.

Totul se sterge cu `bash tools/cloud/infra-down.sh`.

### Verificare

```
URL=$(aws ssm get-parameter --name /labpad/public-url --query Parameter.Value --output text)
curl $URL/health                       # un nod raspunde prin API Gateway -> nginx -> proxy
curl $URL/proxy/upstreams              # breaker-ul fiecarui nod
curl "$URL/messages?limit=5"
curl $URL/metrics                      # hit-uri ElastiCache, latente p50/p95/p99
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

1. `bash tools/cloud/mcp-url.sh` afiseaza `https://<api>.execute-api.eu-central-1.amazonaws.com/mcp/<token>`.
2. claude.ai -> Settings -> Connectors -> **Add custom connector**: un nume (LabPAD) si URL-ul de mai
   sus, fara OAuth.
3. Intr-o conversatie, activati connectorul si intrebati, de exemplu:
   - "Este sistemul LabPAD sanatos? Daca nu, ce nod e problema si ce spun logurile lui?"
   - "Fa nodul dw-2 lent (1500 ms), trimite cateva mesaje si explica ce a facut proxy-ul; apoi curata."
   - "Sunt mesaje nelivrate? La ce receiveri si de ce?"
   - "Ce versiune ruleaza acum?"

Uneltele si regulile lor: ADR 0013.

### Cost (cont nou, AWS Free plan)

| Resursa | Free tier | Dupa |
| --- | --- | --- |
| 2 x EC2 t3.micro | 750 h/luna in total | ~8 USD/luna fiecare |
| RDS db.t4g.micro, 20 GB | 750 h/luna | ~13 USD/luna |
| ElastiCache cache.t3.micro | acoperit din credite | ~12 USD/luna |
| IPv4 publice (EIP + 1 instanta) | acoperit din credite | ~3.6 USD/luna fiecare |
| API Gateway, ECR, S3, CloudWatch | 1M cereri / 500 MB / 5 GB | centi |

Contul nou primeste credite; `infra-down.sh` opreste orice cost cand laboratorul s-a terminat.

### Jurnalul comenzilor

Toate comenzile rulate pentru aceasta parte, in ordine, cu rezultatul: [commands-log.md](commands-log.md).
