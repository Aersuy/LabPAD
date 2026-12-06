# Jurnalul comenzilor - partea 4

Toate comenzile rulate pentru partea 4, in ordine, cu scopul si rezultatul. Shell: Git Bash pe
Windows 11 (unde scrie PowerShell, comanda a rulat in PowerShell 7). Valorile secrete (parole,
token-ul MCP, chei de acces) nu apar: sunt inlocuite cu `<...>`.

## 1. Pregatire

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 1 | `pdftotext -layout "PAD L3.pdf" l3.txt`, `pdftotext -layout "PAD L3.1.pdf" l31.txt` | citirea indicatiilor metodice (cursurile L3 si L3.1) | text extras |
| 2 | `git clone https://github.com/Aersuy/LabPAD LabPAD` | codul laboratoarelor precedente | clonat |
| 3 | `git checkout -b lab4 origin/lab3` | branch nou pentru partea 4, pornind de la partea 3 | branch `lab4` |
| 4 | `dotnet --list-sdks`, `docker --version`, `gh auth status` | uneltele disponibile | .NET 8 si 9, Docker 29.8, GitHub CLI autentificat |
| 5 | `dotnet test LabPAD.sln` | linia de baza inainte de modificari | 326 teste trecute |
| 6 | PowerShell: `winget install --id Hashicorp.Terraform -e` | Terraform (IaC) | Terraform v1.17.2 |
| 7 | PowerShell: `winget install --id Amazon.AWSCLI -e` | AWS CLI (prima varianta, AWS; abandonata, vezi sectiunea 6) | aws-cli/2.43.2 |
| 8 | `dotnet package search ModelContextProtocol.AspNetCore --prerelease` | versiunea SDK-ului MCP oficial | 2.4.0 |
| 9 | `dotnet package search Npgsql.EntityFrameworkCore.PostgreSQL --exact-match` | providerul EF Core pentru PostgreSQL compatibil cu EF 9 | 9.0.4 |

## 2. Store PostgreSQL - cod si teste

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 10 | `docker run -d --name labpad-pg-test -e POSTGRES_PASSWORD=<...> -p 55432:5432 postgres:16-alpine` | un PostgreSQL local, acelasi motor ca in cloud, pentru testele de integrare | container pornit |
| 11 | `LABPAD_TEST_POSTGRES="Host=localhost;Port=55432;..." dotnet test LabPAD.sln` | testele, inclusiv cele noi pe PostgreSQL | prima rulare: 1 test picat (asteptare gresita in test: contractul HTTP normalizeaza ora la UTC); corectat |
| 12 | aceeasi comanda | dupa corectura | 337 trecute |
| 13 | `dotnet test LabPAD.sln` (fara PostgreSQL) | testele de integrare trebuie sa fie "skipped", nu picate | 331 trecute, 6 skipped |

## 3. Server MCP

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 14 | `dotnet new web` + `dotnet add package ModelContextProtocol.AspNetCore --version 2.4.0` (proiect de proba) | verificarea API-ului SDK-ului | compileaza |
| 15 | `curl -X POST http://127.0.0.1:5199/mcp -H "Accept: application/json,text/event-stream" -d '{"jsonrpc":"2.0","id":1,"method":"initialize",...}'` | protocolul MCP peste HTTP, de mana | raspuns `initialize` si `tools/call` corecte |
| 16 | `dotnet sln LabPAD.sln add --solution-folder src/integration-service src/integration-service/WarehouseMcp/WarehouseMcp.csproj` | proiectul nou in solutie | adaugat |
| 17 | `dotnet add test/UnitTests/UnitTests.csproj reference src/integration-service/WarehouseMcp/WarehouseMcp.csproj` | testele il pot folosi | adaugat |
| 18 | `dotnet build src/integration-service/WarehouseMcp` | build | avertisment: AWSSDK.Core 4.1 aduce System.IO.Hashing 11 (doar .NET 10) |
| 19 | `dotnet package search AWSSDK.CloudWatchLogs --exact-match` | o versiune fara acea dependinta | 4.0.108.2 (AWSSDK.Core 4.0.103), build fara avertismente |
| 20 | `dotnet test LabPAD.sln` | testele MCP | 9 picate: rutarea rula inaintea middleware-ului care rescrie `/mcp/<token>`; corectat cu `UseRouting()` explicit |
| 21 | `dotnet test LabPAD.sln` | dupa corectura | 1 picat: SDK-ul ascunde mesajul exceptiilor obisnuite; erorile uneltelor sunt acum `McpException` |
| 22 | `dotnet test LabPAD.sln` | toate | 361 trecute, 6 skipped (PostgreSQL) |

## 4. Infrastructura si livrare (fisiere, varianta AWS)

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 23 | `terraform fmt && terraform init -backend=false && terraform validate` (in `infra/terraform`) | sintaxa si coerenta configurarii | "The configuration is valid." |
| 24 | `bash -n tools/cloud/*.sh deploy/deploy.sh` | sintaxa scripturilor | fara erori |
| 25 | `docker compose -f docker-compose.yml -f docker-compose.cloud-local.yml config --quiet` | fisierul override al topologiei cloud | valid |
| 26 | `docker compose -f docker-compose.yml -f docker-compose.cloud-local.yml up -d --build proxy mcp nginx` | topologia cloud local: PostgreSQL, 3 noduri, proxy, Redis, MCP, nginx | vezi sectiunea 5 |
| 27 | `cat >> .dockerignore` (`**/.terraform`, `infra/`, `deploy/`, `doc/`) | build-ul lua minute: contextul Docker includea cache-ul de provideri Terraform (809 MB) | contextul redus, build normal |
| 28 | `docker compose -f docker-compose.yml -f docker-compose.cloud-local.yml up -d --force-recreate proxy mcp nginx` | dupa build, un container ramas din rularea intrerupta ("No such container") | toate 8 servicii `running` |

## 5. Verificarea locala a topologiei cloud (prin nginx, ca prin poarta HTTPS)

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 29 | `curl http://localhost:8080/health` | lantul nginx -> proxy -> nod -> PostgreSQL | `{"node":"dw-1","status":"ok","faultActive":false}` |
| 30 | `curl -o /dev/null -w "%{http_code}" http://localhost:8080/admin/fault` si `.../proxy/admin/cache` | instrumentele de laborator nu sunt publice | `403`, `403` |
| 31 | `curl -X PUT .../subscriptions/alice -d '{"receiverName":"alice","subjects":["orders"]}'` | abonament | `receiverId f96ec71b-...` |
| 32 | `curl -X PUT .../messages/<id> -d '{... "subjects":["orders"],"content":"hello cloud"}'` | publicare, stocare in PostgreSQL | `"duplicate":false,"targetReceivers":1` |
| 33 | `curl -X POST .../mcp/nope` | token gresit | `404` |
| 34 | `curl -X POST .../mcp/<token> -d '{"method":"initialize",...}'` | handshake MCP | `serverInfo.name = labpad-warehouse` |
| 35 | `tools/call get_system_health` | verdictul | `"verdict":"healthy"`, trei noduri `Closed` |
| 36 | `tools/call find_undelivered_messages {"scan":5}` | mesajul neconfirmat de alice e gasit | `"withProblems":1`, status `Pending` |
| 37 | `tools/call set_node_fault {"node":"dw-2","failurePercent":100}` + 30 x `curl .../messages?...` + `get_system_health` | experiment de rezilienta condus prin MCP | `"verdict":"degraded"`, dw-2 `breakerState: Open`, `"failedRequests":0` (proxy-ul a ocolit nodul), constatarea "dw-2: circuit breaker is Open" |
| 38 | `tools/call set_node_fault {"node":"dw-2"}` | curatarea experimentului | `failurePercent: 0` |
| 39 | `docker compose -f docker-compose.yml -f docker-compose.cloud-local.yml stop` | oprirea stack-ului local | oprit |

## 6. Trecerea la Google Cloud

Contul AWS nu a putut fi folosit; s-a trecut pe un cont Google Cloud Free Trial. Codul aplicatiei
ramane; se rescriu infrastructura, livrarea si cititorul de loguri al serverului MCP.

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 40 | PowerShell: `winget install --id Google.CloudSDK -e --silent` | Google Cloud CLI | Google Cloud SDK 594.0.1 |
| 41 | `dotnet test LabPAD.sln` | dupa inlocuirea `CloudWatchLogReader` cu `CloudLoggingReader` (API REST + token din serverul de metadata, fara SDK) si a pachetului AWSSDK | 366 trecute, 6 skipped |
| 42 | `git rm -r infra/terraform deploy/aws-target.env tools/cloud/target.sh` | configurarea AWS | stearsa |
| 43 | `terraform fmt && terraform init -backend=false && terraform validate` (in `infra/terraform`, provider `google`) | noua configurare | hashicorp/google v6.50.0, "The configuration is valid." |
| 44 | `docker compose -f deploy/edge/compose.yml config --quiet` (si `warehouse`) | compose-urile per VM cu driverul `gcplogs` | valide |
| 45 | `bash -n tools/cloud/*.sh deploy/deploy.sh` | sintaxa scripturilor rescrise pentru gcloud | fara erori |
| 46 | `python -c "import yaml; yaml.safe_load(open('.github/workflows/ci-cd.yml'))"` | workflow-ul cu jobul de deploy pe WIF | valid |
| 47 | `gcloud auth login --update-adc` | autentificarea CLI-ului si a Terraform (Application Default Credentials) prin browser, fara chei | autentificat |
| 48 | `gcloud projects list`, `gcloud billing accounts list`, `gcloud billing projects describe <proiect>` | proiectul si facturarea (Free Trial) | un proiect, `billingEnabled: True` |
| 49 | `gcloud config set project <proiect>`, `gcloud auth application-default set-quota-project <proiect>` | proiectul implicit | setat |
| 50 | `bash tools/cloud/infra-up.sh <proiect>` | prima creare a mediului | API-urile, VPC-ul, VM-urile create; esec la `google_service_networking_connection`: "invalid authentication credentials" (API-ul Service Networking abia activat, permisiunile agentului de serviciu nu se propagasera) |
| 51 | `bash tools/cloud/infra-up.sh <proiect>` (a doua oara) | Terraform reia de unde a ramas (idempotent) | "Apply complete! Resources: 9 added"; scrie `deploy/gcp-target.env` (URL public `https://labpad-gateway-<...>.run.app`, provider WIF, service account de deploy) |
| 52 | `docker build` x3 (cache local) si `bash tools/cloud/build-images.sh` | cele 3 imagini in Artifact Registry, tag = commit | `data-warehouse`, `reverse-proxy`, `warehouse-mcp` urcate |
| 53 | `bash tools/cloud/deploy.sh 6428e03d5feb` | prima livrare | blocat: PuTTY (clientul SSH al gcloud pe Windows) cerea confirmarea cheii de host a VM-ului nou; procesul oprit |
| 54 | `--strict-host-key-checking=no` si `</dev/null` in `tools/cloud/deploy.sh` | fara intrebari interactive (si in CD) | - |
| 55 | `bash tools/cloud/deploy.sh 6428e03d5feb` | livrarea | warehouse: dw-1..dw-3 raspund (store Postgres); edge: nginx, proxy, mcp raspund; smoke test prin HTTPS trecut |
| 56 | `curl $URL/health`, `curl $URL/admin/fault`, `curl $URL/proxy/admin/cache` | lantul Cloud Run -> nginx -> proxy -> nod -> Cloud SQL; instrumentele ascunse | `{"node":"dw-3","status":"ok"}`, `403`, `403` |
| 57 | `curl -X PUT $URL/subscriptions/alice ...`, `curl -X PUT $URL/messages/<id> ...`, 3 x `GET /messages`, `curl $URL/metrics` | abonare, publicare, cache in Memorystore | `targetReceivers: 1`; `cacheHits 2, cacheBackendErrors 0` |
| 58 | `curl -X POST $URL/mcp/wrong-token-... -d '{}'` | token gresit | `404` |
| 59 | MCP `initialize`, `get_system_health`, `get_deployment_info`, `find_undelivered_messages` | serverul MCP prin HTTPS | `labpad-warehouse`, `healthy`, `environment gcp, region us-central1`, mesajul lui alice `Pending` |
| 60 | MCP `get_recent_logs {"service":"dw-1"}` | logurile din Cloud Logging | liniile vin, dar ca JSON intreg: driverul `gcplogs` pune textul in `jsonPayload.message`, nu `data`; corectat in `CloudLoggingReader` si teste |
| 61 | `dotnet test LabPAD.sln` | dupa corectura | 366 trecute, 6 skipped |
| 62 | `bash tools/cloud/build-images.sh aaa1f4a6ad5f && bash tools/cloud/deploy.sh aaa1f4a6ad5f` | a doua livrare | toate serviciile raspund, smoke test trecut |
| 63 | MCP `get_recent_logs`, `set_node_fault {"node":"dw-2","failurePercent":100}`, 30 x `GET /messages`, `get_system_health`, `set_node_fault {"node":"dw-2"}` | logurile si un experiment de rezilienta in cloud | linia "Node dw-1 listening ... store: Postgres"; `degraded`, dw-2 `Open`, `failedRequests 0`; fault curatat |
| 64 | `bash tools/cloud/mcp-url.sh` | URL-ul connectorului; claude.ai -> Settings -> Connectors -> Add custom connector | connector adaugat; Claude a rulat toate cele 12 unelte |
| 65 | (constatarea lui Claude) `list_nodes` cu dw-3 la 100% esecuri raporta `faultActive: false` | `/health` e blocat chiar de defectiune | corectat: defectiunea se citeste din `GET /admin/fault` (niciodata blocat), nodul apare `faulted`; test nou |
| 66 | `dotnet test LabPAD.sln` | dupa corectura | 367 trecute, 6 skipped |
| 67 | `bash tools/cloud/build-images.sh 25332da8f1ba && bash tools/cloud/deploy.sh 25332da8f1ba` | livrarea corecturii | toate serviciile raspund |
| 68 | MCP `set_node_fault {"node":"dw-3","failurePercent":100}`, `list_nodes`, `set_node_fault {"node":"dw-3"}`, `list_nodes` | verificarea in cloud | dw-3 `faulted`, `failurePercent 100`; dupa curatare `ok` |
| 69 | `git push -u origin lab4` | branch nou pe GitHub; porneste pipeline-ul | CI picat la build: `ILogReader` not found |
| 70 | `git check-ignore -v src/integration-service/WarehouseMcp/Logs/LogReader.cs` | de ce lipseste fisierul | `.gitignore:35:[Ll]ogs/` (sablonul Visual Studio ignora orice folder `Logs/`): fisierul nu fusese niciodata in git, local exista pe disc |
| 71 | `!src/integration-service/WarehouseMcp/Logs/` in `.gitignore`, `git add`, build pe o clona curata | corectura, verificata ca pe runner | "Build succeeded." |
| 72 | `git push` (a doua rulare a pipeline-ului) | CI dupa corectura | **Build and test: trecut**. Deploy: WIF, gcloud si imaginile din CD reusite; deploy-ul pe VM picat: `rm: cannot remove '/tmp/labpad-release/...': Permission denied` (folderul fusese creat de livrarile de pe laptop, cu alt utilizator OS Login) |
| 73 | pachetul pus in `~/labpad-release` al celui care livreaza; `bash tools/cloud/deploy.sh 25332da8f1ba` | corectura, verificata local | toate serviciile raspund, smoke test trecut |

## 7. Corecturi dupa feedback (tag, pipeline verde fara livrare, dovezi, rollback, livrare rolling)

| # | Comanda | Scop | Rezultat |
| --- | --- | --- | --- |
| 74 | `curl -s "https://api.github.com/repos/Aersuy/LabPAD/actions/workflows/ci-cd.yml/runs"` | starea pipeline-ului, din API-ul public | 3 rulari: #1 build picat (`ILogReader`), #2 deploy picat (`/tmp` al altui utilizator), #3 **verde cap-coada** (commit `d8d264b5e11f`) |
| 75 | `bash -n tools/cloud/*.sh deploy/deploy.sh` | sintaxa scripturilor modificate si a celor doua noi (`smoke-test.sh`, `collect-evidence.sh`) | fara erori |
| 76 | `python -c "import yaml; yaml.safe_load(open('.github/workflows/ci-cd.yml'))"` | workflow-ul in care jobul de deploy pica daca `gcp-target.env` nu numeste un mediu | valid |
| 77 | `dotnet test LabPAD.sln -c Release` | regresie dupa modificari (codul aplicatiei neatins) | 367 trecute, 6 skipped (PostgreSQL) |
| 78 | `bash tools/cloud/smoke-test.sh` | smoke test-ul extras, prin URL-ul public | 7 verificari trecute: lantul complet, cele 3 noduri in proxy, citire din store, metrici, `/admin` 403, `/proxy/admin` 403, token MCP gresit 404 |
| 79 | `bash tools/cloud/collect-evidence.sh` | dovezile in repository | `doc/results/cloud-20261206-173256/`: rularile pipeline-ului cu verdictul fiecarui pas, smoke test-ul, commit-ul |
| 80 | `curl -X PUT $URL/subscriptions/review-check -d '{"receiverName":"review-check","subjects":["orders"]}'` | abonament nou prin HTTPS | `receiverId 71806306-...` |
| 81 | `curl -X PUT $URL/messages/<guid> -d '{...,"subjects":["orders"],"content":"review fixes end-to-end"}'` | publicare prin Cloud Run -> nginx -> proxy -> nod -> Cloud SQL | `targetReceivers: 3`; `duplicate: true`, pentru ca prima incercare a picat pe o poarta rece si proxy-ul a reincercat (PUT e idempotent, ADR 0007) |
| 82 | `curl "$URL/subscriptions/review-check/deliveries?limit=5&pullId=<guid>"` | pull-request-ul receiverului | livrarea cu mesajul publicat, `attempt: 1` |
| 83 | `curl -X POST $URL/subscriptions/review-check/deliveries/<guid>/ack -d '{}'` | confirmarea livrarii | `{"recorded":true}` (fara corp: `411 Length Required`) |
| 84 | `curl $URL/messages/<guid>/deliveries` | ce s-a intamplat cu mesajul | `review-check` **Acked**; `alice` si `bob` raman `Pending`, nimeni nu trage pentru ei |
| 85 | `git push origin lab4` | livrarea corecturilor prin pipeline-ul modificat | rularea #4 **verde cap-coada**: build, 367 teste, imagini, livrare rolling pe ambele VM-uri, smoke test |
| 86 | `bash tools/cloud/collect-evidence.sh` | dovezile rularii #4 | `doc/results/cloud-20261206-173256/`; contoarele proxy-ului pornite de la zero (`totalRequests: 7`) arata ca livrarea a inlocuit containerul, iar mesajul publicat la #81 e in continuare in Cloud SQL (`total: 8`) |
| 87 | `git tag -a lab4-v1.0 && git push origin lab4-v1.0` | versiunea predata a partii 4 | tag pe commit-ul rularii verzi |
