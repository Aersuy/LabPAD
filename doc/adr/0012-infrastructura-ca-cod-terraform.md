# ADR 0012 - Infrastructura ca cod cu Terraform

Stare: Acceptat (2026-12-03).

## Context

Tot mediul AWS (retea, instante, baza, cache, registru, API Gateway, IAM, parametri) trebuie sa se
poata crea repetabil, fara click-uri in consola (sarcina "automatizarea provizionarii"), iar
instantele trebuie configurate automat.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| **A. Terraform** | declarativ, `plan` arata diferenta inainte de aplicare; standard in industrie; acelasi limbaj pentru orice provider | starea trebuie pastrata |
| B. AWS CloudFormation | starea o tine AWS | YAML verbos, doar AWS |
| C. AWS CDK | cod C# | sintetizeaza CloudFormation, inca un strat |
| D. Scripturi AWS CLI | nimic nou de invatat | nu sunt idempotente: a doua rulare creeaza duplicate |

## Decizie

Terraform (`infra/terraform/`), un fisier per domeniu: `network.tf`, `security.tf`, `data.tf` (RDS,
ElastiCache, log group), `ecr.tf` (ECR, bucket-ul de release-uri), `iam.tf`, `compute.tf` (EC2,
EIP), `api.tf` (API Gateway), `ssm.tf` (configurare si secrete), `outputs.tf`.

Configurarea instantelor: **cloud-init** (`user-data.sh.tftpl`) instaleaza Docker, pluginul compose,
un swap de 1 GB si scrie `/opt/labpad/instance.env` (rol, regiune, registru, endpoint-uri). Aplicatia
nu e in user data: o livreaza CD-ul, deci o modificare de cod nu recreeaza instante.

Starea e locala (`terraform.tfstate`, ignorata de git): un singur mediu, un singur operator. Pentru
mai multi operatori s-ar folosi un backend S3 cu blocare.

## Consecinte

- Mediu nou de la zero (disaster recovery): `bash tools/cloud/infra-up.sh` si un deploy. Distrugere
  completa (sa nu mai coste nimic): `bash tools/cloud/infra-down.sh`.
- Secretele (parola bazei, tokenul MCP) sunt generate de Terraform (`random_password`) si sunt in
  stare: fisierul de stare e la fel de sensibil ca ele.
