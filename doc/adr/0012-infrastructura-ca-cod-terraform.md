# ADR 0012 - Infrastructura ca cod cu Terraform

Stare: Acceptat (2026-12-04).

## Context

Tot mediul Google Cloud (API-uri, retea, firewall, VM-uri, baza, cache, registru, poarta HTTPS, IAM,
secrete) trebuie sa se poata crea repetabil, fara click-uri in consola (sarcina "automatizarea
provizionarii"), iar VM-urile trebuie configurate automat.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Terraform** | declarativ, `plan` arata diferenta inainte de aplicare; standard in industrie; acelasi limbaj pentru orice provider (codul a fost scris intai pentru AWS si portat) | starea trebuie pastrata |
| B. Infrastructure Manager / Deployment Manager | starea o tine Google | Deployment Manager e retras; Infrastructure Manager ruleaza tot Terraform |
| C. Pulumi | cod C# | inca un runtime si un cont |
| D. Scripturi gcloud | nimic nou de invatat | nu sunt idempotente: a doua rulare esueaza sau creeaza duplicate |

## Decizie

Terraform (`infra/terraform/`), un fisier per domeniu: `versions.tf` (provider, API-uri),
`network.tf` (VPC, private service access, firewall), `data.tf` (Cloud SQL, Memorystore),
`registry.tf` (Artifact Registry, Secret Manager), `iam.tf` (service accounts, WIF), `compute.tf`
(VM-uri), `gateway.tf` (Cloud Run), `outputs.tf`.

Configurarea VM-urilor: **startup script** (`startup.sh.tftpl`), idempotent, ruleaza la fiecare
pornire: Docker si pluginul compose, autentificarea la registru, un swap de 1 GB si
`/opt/labpad/instance.env` (rol, proiect, registru, endpoint-uri). Aplicatia nu e in metadata: o
livreaza CD-ul, deci o modificare de cod nu recreeaza VM-uri.

Starea e locala (`terraform.tfstate`, ignorata de git): un singur mediu, un singur operator. Pentru
mai multi operatori s-ar folosi un backend GCS.

## Consecinte

- Mediu nou de la zero (disaster recovery): `bash tools/cloud/infra-up.sh <proiect>` si un deploy.
  Distrugere completa: `bash tools/cloud/infra-down.sh`.
- Secretele (parola bazei, tokenul MCP) sunt generate de Terraform (`random_password`) si sunt in
  stare: fisierul de stare e la fel de sensibil ca ele.
