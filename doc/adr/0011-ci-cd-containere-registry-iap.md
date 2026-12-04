# ADR 0011 - CI/CD cu GitHub Actions, imagini in Artifact Registry, livrare prin IAP SSH

Stare: Acceptat (2026-12-04).

## Context

Enuntul cere: teste in proiect, CI care face build si ruleaza testele din Git, integrat cu branch-ul
principal, si CD care livreaza in cloud **doar** daca build-ul si testele au trecut. Sarcina
"inlocuirea instantelor virtuale cu containere" cere imagini Docker si un serviciu de containere al
providerului.

## Optiuni considerate

**Unde ruleaza containerele**

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Docker Compose pe Compute Engine + Cloud Run ca poarta HTTPS** | aceleasi fisiere compose ca local; un e2-micro e Always Free; Cloud Run (container gestionat) da HTTPS si scaleaza la zero | orchestrarea pe VM e a noastra |
| B. Totul pe Cloud Run | fara VM-uri | enuntul (optiunea 2) cere instante virtuale; nodurile au nevoie de adrese stabile pentru proxy |
| C. GKE (Kubernetes, L3.1) | orchestrare completa | ~70 USD/luna planul de control Standard; Autopilot plateste per pod |

**Cum ajunge livrarea pe VM-uri**

| Optiune | Pentru | Contra |
| --- | --- | --- |
| SSH pe IP public | simplu | port 22 deschis spre internet, cheie privata ca secret in GitHub |
| **SSH prin Identity-Aware Proxy + OS Login** | niciun port deschis spre internet (doar din plaja IAP); fara chei de gestionat: `gcloud compute ssh` genereaza una efemera, legata de identitatea pipeline-ului | o permisiune IAM in plus |
| Imagine noua de VM la fiecare livrare (instance template) | imutabil | minute per livrare, mai multa infrastructura |

**Autentificarea pipeline-ului in Google Cloud**

| Optiune | Pentru | Contra |
| --- | --- | --- |
| Cheie JSON de service account ca secret in GitHub | clasic | cheie permanenta; secretele repo-ului le poate seta doar proprietarul |
| **Workload Identity Federation** | nicio cheie: tokenul OIDC al GitHub e schimbat pe unul Google; conditia permite doar `Aersuy/LabPAD`, doar `master`/`lab4` | pool + provider de creat (Terraform o face) |

## Decizie

A + IAP + WIF. Un singur workflow, `.github/workflows/ci-cd.yml`:

1. **build-test** (push, pull request): `dotnet build` + `dotnet test`, inclusiv testele de integrare
   PostgreSQL pe un container de serviciu. Rezultatele (trx) raman ca artefact.
2. **deploy** (`needs: build-test`, doar la push): `tools/cloud/build-images.sh` (3 imagini in
   Artifact Registry, tag = commit), apoi `tools/cloud/deploy.sh`: pe fiecare VM, intai `warehouse`,
   apoi `edge`, copiaza pachetul `deploy/` prin IAP si ruleaza `deploy/deploy.sh <versiune>`, care
   asteapta ca serviciile sa raspunda. La final un smoke test prin URL-ul public. Orice esec opreste
   pipeline-ul.

Aceleasi scripturi ruleaza si de pe laptop, deci pipeline-ul nu are o logica pe care n-o poti incerca
manual. Proiectul, providerul WIF si service account-ul sunt in `deploy/gcp-target.env` (nu sunt
secrete); fara ele CD e sarit cu o notificare, iar CI continua sa ruleze.

## Consecinte

- Rollback = `bash tools/cloud/deploy.sh <commit-vechi>` (imaginile vechi raman, ultimele 10).
- Fiecare VM stie ce versiune ruleaza (`/opt/labpad/current-version`), iar serverul MCP o raporteaza
  (`get_deployment_info`).
- Livrarea nu e fara intrerupere: `docker compose up -d` reporneste containerele (cateva secunde).
  Proxy-ul reincearca pe alt nod, dar toate trei se repornesc impreuna.
