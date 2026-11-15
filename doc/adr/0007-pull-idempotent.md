# ADR 0007 - Pull de livrari idempotent prin pullId

Stare: Acceptat (2026-11-15)

## Context

`GET /subscriptions/{name}/deliveries` inchiriaza livrari: `RecordAttempt` creste `Attempts` si muta
`NextAttemptAt` cu 30 s. Proxy-ul il reincerca totusi ca pe orice citire. Daca o incercare expira dupa ce
nodul a inchiriat, receiverul nu primea nimic, livrarile reveneau abia dupa lease-ul de 30 s, iar dupa 5
astfel de cazuri ajungeau in dead letter doar din cauza timeout-urilor proxy-ului.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. Proxy-ul nu reincearca deloc pull-ul | simplu | nu rezolva livrarile ramase inchiriate si incercarile consumate; pierde failover-ul |
| B. Lease mai scurt | livrarile revin mai repede | consumatorii lenti ar pierde lease-ul; incercarile tot se consuma |
| C. Incercarea se numara abia la ack/nack | timeout-urile nu mai duc in DLQ | un receiver care moare la fiecare mesaj nu ar ajunge niciodata in DLQ |
| **D. Cheie de idempotenta pe pull (`pullId`)** | un pull repetat cu aceeasi cheie primeste aceleasi livrari, fara incercare noua; pull-ul redevine sigur de reincercat, deci failover-ul ramane | o coloana noua (`Deliveries.LeaseId`) |
| E. Lease explicit cu `POST` (non-idempotent prin definitie) | semantica HTTP corecta | tot ar avea nevoie de o cheie ca sa poata fi reincercat |

## Decizie

Optiunea D, plus o plasa de siguranta in proxy:

- DW: livrarile inchiriate de un pull poarta id-ul lui (`LeaseId`). Un pull cu acelasi `pullId` primeste
  intai livrarile inca inchiriate lui (acelasi numar de incercare, fara `RecordAttempt`), apoi locul ramas
  e completat cu inchirieri noi. Un nack retryable sterge `LeaseId`.
- Receiverul HTTP pastreaza `pullId`-ul pana cand un pull primeste raspuns; dupa un esec, urmatorul pull il
  repeta si isi recupereaza livrarile.
- Proxy (`RetryPolicy`): un pull **fara** `pullId` nu e reincercat dupa o incercare care poate fi ajuns la
  nod (timeout, `5xx`, eroare de transport). Refuzurile breaker-ului si bulkhead-ului nu au ajuns la nod,
  deci trec mai departe. Metrica `RetriesSuppressed`.
- Coloana se adauga automat si in store-urile existente (`ALTER TABLE` la pornire).

## Consecinte

- Un raspuns pierdut nu mai blocheaza livrarile 30 s si nu mai consuma incercari.
- Caz rezidual: daca primul nod inchiriaza *dupa* ce proxy-ul a renuntat la el si a reusit pe alt nod,
  livrarile inchiriate tarziu de primul nod nu sunt in raspuns; ele revin dupa lease (o incercare consumata).
  Necesita un nod care raspunde dupa mai mult de 2 s si e rar.
- Teste: pull repetat, pull cu alt id, pull repetat plus mesaj nou, `pullId` invalid, suprimarea retry-ului
  in proxy, failover cu `pullId` si dupa refuzul breaker-ului.
