# ADR 0011 - CI/CD cu GitHub Actions, imagini in ECR, livrare prin SSM

Stare: Acceptat (2026-12-03).

## Context

Enuntul cere: teste in proiect, CI care face build si ruleaza testele din Git, integrat cu branch-ul
principal, si CD care livreaza in cloud **doar** daca build-ul si testele au trecut. Sarcina
"inlocuirea instantelor virtuale cu containere" cere imagini Docker si un serviciu de containere al
providerului.

## Optiuni considerate

**Unde ruleaza containerele**

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Docker Compose pe EC2, imagini din Amazon ECR** | aceleasi fisiere compose ca local; free tier (2 x t3.micro); se depaneaza cu `docker logs` | orchestrarea (restart, ordine) e a noastra |
| B. ECS pe Fargate | fara instante de administrat | cost per vCPU/ora din prima zi; service discovery (Cloud Map) pentru dw-1..3 |
| C. EKS (Kubernetes) | orchestrare completa (L3.1) | ~70 USD/luna doar planul de control |

**Cum ajunge livrarea pe instante**

| Optiune | Pentru | Contra |
| --- | --- | --- |
| SSH din pipeline | simplu | port 22 deschis, cheie privata ca secret in GitHub |
| **SSM Run Command** | fara port deschis, fara chei: agentul SSM de pe instanta trage comanda; iesirea si codul de iesire revin in pipeline | o permisiune IAM in plus |
| CodeDeploy | rollback automat | inca un serviciu si un agent |

**Autentificarea pipeline-ului in AWS**

| Optiune | Pentru | Contra |
| --- | --- | --- |
| Chei de acces ca secrete in GitHub | clasic | chei permanente; secretele repo-ului le poate seta doar proprietarul |
| **OIDC (rol asumat cu tokenul GitHub)** | nicio cheie; rolul poate fi asumat doar din `Aersuy/LabPAD`, doar pe `master`/`lab4` | trebuie creat providerul OIDC (Terraform o face) |

## Decizie

A + SSM + OIDC. Un singur workflow, `.github/workflows/ci-cd.yml`:

1. **build-test** (push, pull request): `dotnet build` + `dotnet test`, inclusiv testele de integrare
   PostgreSQL pe un container de serviciu. Rezultatele (trx) raman ca artefact.
2. **deploy** (`needs: build-test`, doar la push): `tools/cloud/build-images.sh` (3 imagini in ECR,
   tag = commit), apoi `tools/cloud/deploy.sh`: pachetul `deploy/` in S3, apoi pe fiecare instanta,
   intai `warehouse`, apoi `edge`, `deploy/deploy.sh <versiune>` prin SSM, care asteapta ca serviciile
   sa raspunda. La final un smoke test prin URL-ul public. Orice esec opreste pipeline-ul.

Aceleasi scripturi ruleaza si de pe laptop, deci pipeline-ul nu are o logica pe care n-o poti incerca
manual. Rolul si regiunea sunt in `deploy/aws-target.env` (nu sunt secrete); fara rol, CD e sarit
cu o notificare, iar CI continua sa ruleze.

## Consecinte

- Rollback = `bash tools/cloud/deploy.sh <commit-vechi>` (imaginile vechi raman in ECR, ultimele 10).
- Fiecare instanta stie ce versiune ruleaza (`/opt/labpad/current-version`), iar serverul MCP o
  raporteaza (`get_deployment_info`).
- Livrarea nu e fara intrerupere: `docker compose up -d` reporneste containerele (cateva secunde).
  Proxy-ul reincearca pe alt nod, dar toate trei se repornesc impreuna.
