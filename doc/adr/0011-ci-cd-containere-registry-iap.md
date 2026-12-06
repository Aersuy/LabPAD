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
   inlocuieste containerele **unul cate unul** si asteapta ca fiecare sa raspunda inainte de
   urmatorul. La final `tools/cloud/smoke-test.sh` prin URL-ul public. Orice esec opreste
   pipeline-ul si declanseaza rollback-ul.

Aceleasi scripturi ruleaza si de pe laptop, deci pipeline-ul nu are o logica pe care n-o poti incerca
manual. Proiectul, providerul WIF si service account-ul sunt in `deploy/gcp-target.env` (nu sunt
secrete); daca fisierul nu numeste un mediu, jobul de deploy **pica**: o rulare verde inseamna ca
acel commit ruleaza in cloud, nu doar ca testele au trecut.

**Livrare si rollback.** Rolling: nodurile `dw-1`, `dw-2`, `dw-3` sunt repornite pe rand, deci
proxy-ul gaseste mereu noduri care raspund (pe `edge` exista cate o instanta din fiecare serviciu,
asa ca proxy-ul e indisponibil cateva secunde, iar nginx e inlocuit ultimul). Daca livrarea sau
smoke test-ul pica, `tools/cloud/deploy.sh` livreaza din nou versiunea pe care o rulau VM-urile
(`/opt/labpad/current-version`, imaginile sunt in registry) si iese cu cod de eroare: mediul ramane
functional, pipeline-ul rosu.

## Consecinte

- Rollback automat la versiunea anterioara daca livrarea sau smoke test-ul pica; la cerere,
  `bash tools/cloud/deploy.sh <commit-vechi>` livreaza orice versiune din registry.
- Rollback-ul reface imaginile, nu pachetul `deploy/`: compose-urile si `deploy.sh` sunt cele ale
  commit-ului livrat. O schimbare incompatibila in ele se repara cu un `deploy.sh <commit-vechi>` de
  pe commit-ul vechi.
- Fiecare VM stie ce versiune ruleaza (`/opt/labpad/current-version`), iar serverul MCP o raporteaza
  (`get_deployment_info`).
- Livrarea nu e complet fara intrerupere: nodurile se inlocuiesc pe rand, dar proxy-ul si nginx
  exista intr-o singura instanta, deci au cateva secunde de indisponibilitate.
- Dovezile rularilor (verdictul fiecarui pas din pipeline, smoke test-ul) se pastreaza in repository,
  in `doc/results/cloud-*/`, generate de `tools/cloud/collect-evidence.sh`.
