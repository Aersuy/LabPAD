# Rezultate masurate (dovezi)

Fiecare subfolder `AAAALLZZ-HHMMSS/` e o rulare completa a scenariilor, generata de

```
powershell -ExecutionPolicy Bypass -File tools/evidence/run-evidence.ps1   # Windows
bash tools/evidence/run-evidence.sh                                        # Linux / macOS / Git Bash
```

Scriptul reporneste nodurile DW si proxy-ul (contoare si loguri curate), ruleaza `LoadTest --scenarios`
si strange totul in folder:

| Fisier | Continut |
| --- | --- |
| `summary.md`, `summary.csv` | tabelul comparativ: dw-1 sanatos / lent / indisponibil, fiecare **cu si fara cache** |
| `<scenariu>.json` | p50/p95/p99 din partea clientului, plus contoarele proxy-ului inainte, dupa si diferenta |
| `console.txt` | ce a tiparit LoadTest |
| `proxy.log`, `dw-1.log`, `dw-2.log`, `dw-3.log` | logurile aplicatiei (FileLogger): retry-uri, timeout-uri, breaker, invalidari |
| `docker-logs.txt` | `docker compose logs` pentru aceleasi servicii, cu timestamp |
| `commit.txt`, `stack.txt` | commit-ul masurat si containerele care rulau |

Cifrele depind de masina; ce conteaza e comparatia dintre scenarii din aceeasi rulare.

## Dovezi partea 4 (cloud)

Fiecare subfolder `cloud-AAAALLZZ-HHMMSS/` e starea livrarii in Google Cloud, generata de

```
bash tools/cloud/collect-evidence.sh
```

Scriptul ruleaza smoke test-ul prin URL-ul HTTPS public (`tools/cloud/smoke-test.sh`, acelasi pe care
il ruleaza si pipeline-ul dupa fiecare livrare) si descarca din API-ul public GitHub rularile
pipeline-ului `ci-cd` cu verdictul fiecarui pas. Indexul fiecarui folder e `README.md`-ul lui.
