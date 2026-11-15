# ADR 0003 - Politicile proxy-ului

Stare: Acceptat (2026-11-08, completat 2026-11-15)

## Context

Un nod DW poate deveni lent sau indisponibil. Proxy-ul trebuie sa degradeze controlat: clientul sa
primeasca raspuns rapid (sau un refuz rapid), nu sa atarne, iar un nod bolnav sa nu traga dupa el tot
sistemul.

## Optiuni considerate si alegeri

| Problema | Alternative | Ales | De ce |
| --- | --- | --- | --- |
| Distribuirea | round robin, random, least-connections, latenta ponderata | **round robin**, restul rotatiei e ordinea de failover | ceruta in enunt, determinista, usor de verificat in teste; least-connections ar ajuta doar cu noduri inegale |
| Cat asteptam un nod | timeout al `HttpClient`, timeout per incercare cu token, fara timeout | **2 s per incercare, cu token** | un singur mecanism, deci nu exista doua timeout-uri in dezacord |
| Reincercari | fara retry, retry imediat, backoff exponential, backoff cu jitter | **max 3 incercari, backoff exponential plafonat la 500 ms, equal jitter 0.5** | jitter-ul imprastie reincercarile clientilor concurenti; doar cererile sigure de repetat (ADR 0007) |
| Nod care tot cade | doar retry, circuit breaker per nod, breaker global | **breaker per nod**: 5 esecuri consecutive -> deschis 5 s -> half-open cu o singura cerere de proba | un nod mort costa un refuz imediat in loc de 2 s de timeout; un `4xx` nu conteaza ca esec |
| Nod lent care strange cereri | coada nelimitata, limita globala, limita per nod | **bulkhead per nod**: 32 in zbor, refuz dupa 100 ms si trecere la alt nod | un nod lent isi tine doar sloturile lui |
| Implementare | YARP + Polly, cod propriu | **cod propriu**, in etape compuse (`CachingForwarder` -> `RetryingForwarder` -> `UpstreamCaller`) | laboratorul cere intelegerea mecanismelor; fiecare etapa e testata separat |

## Consecinte

- Masuratorile din `doc/results` arata ca un nod indisponibil costa mai putin decat unul lent: breaker-ul
  deschis refuza instant, nodul lent costa un timeout pe fiecare incercare pana se deschide breaker-ul.
- Valorile sunt configurabile (`PROXY_*`) si citite o singura data la pornire.
