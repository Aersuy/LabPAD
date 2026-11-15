# ADR 0008 - Redis ca store al cache-ului de raspunsuri

Stare: Acceptat (2026-11-15). Inlocuieste concluzia despre cache din ADR 0005 (optiunea B de acolo e
acum cea implementata); restul ADR-ului 0005 (conexiunile pastrate pe ambele parti) ramane valabil.

## Context

Enuntul recomanda Redis "ca sistem de stocare". ADR 0005 a argumentat de ce *conexiunile* nu se pot
stoca intr-un store extern si a lasat cache-ul in memoria procesului. Asta are doua limite reale:

1. Cache-ul si invalidarea lui sunt **per proces**. Cu mai multe instante de proxy, o scriere trecuta
   prin instanta A nu invalideaza ce tine instanta B, deci B ar servi valoarea veche pana la TTL.
2. La repornirea proxy-ului cache-ul porneste de la zero.

Contorul de generatie, hold-off-ul si invalidarea la orice scriere (ADR 0004) rezolva corectitudinea
*in* proces. Mutarea lor intr-un store comun este ce le face sa tina pentru intreg sistemul.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. Cache in memoria procesului (varianta anterioara) | zero dependinte, cea mai mica latenta | nu e partajat: punctele 1 si 2 de mai sus |
| **B. Redis ca store al cache-ului** | cache si invalidare comune tuturor instantelor; supravietuieste repornirii proxy-ului; e exact rolul recomandat de enunt | un hop de retea pe fiecare citire; Redis devine un domeniu de eroare nou |
| C. Redis + cache local in fata lui (two-tier) | cele mai multe hit-uri fara hop de retea | invalidarea locala nu e atomica cu cea comuna, deci reintroduce fereastra de valori vechi pe care ADR 0004 a inchis-o |
| D. Redis si pentru starea breaker-elor | breaker comun intre instante | starea de breaker e per instanta prin natura ei (ce a observat *acel* proces); folos doar la multe instante |
| E. Store relational pentru cache (SQLite comun) | nicio dependinta noua | un cache nu are ce cauta pe disc, iar fisierul e deja punctul de serializare al scrierilor (ADR 0001) |

## Decizie

Optiunea B. `ICacheStore` e portul, `RedisCacheStore` singura implementare din `src/`; nu exista store
in memorie in productie (testele folosesc un dublu, `FakeCacheStore`, pe ceasul lor).

Chei, cu prefixul configurat (`PROXY_REDIS_PREFIX`, implicit `proxy:cache`) invelit in hash tag:

| Cheie | Continut |
| --- | --- |
| `{proxy:cache}:gen` | generatia de invalidare, `INCR` la fiecare scriere |
| `{proxy:cache}:holdoff` | existenta ei = nu se stocheaza nimic (scriere cu rezultat necunoscut) |
| `{proxy:cache}:g<gen>:e:<id>` | un raspuns, cu TTL-ul ca expirare |
| `{proxy:cache}:g<gen>:keys` | indexul intrarilor generatiei, cu aceeasi expirare |

- Generatia face parte din cheile intrarilor, deci o invalidare e un `INCR` plus `UNLINK` pe ce tinea
  generatia precedenta: fara `KEYS` si fara `SCAN`.
- Fiecare operatie e **un singur script Lua**, pentru ca verificarea generatiei si scrierea trebuie sa
  fie atomice; altfel cursa inchisa de ADR 0004 s-ar redeschide intre instante.
- Citirea intoarce si generatia sub care a citit, deci un miss costa tot un singur drum dus-intors.
- Evictia e treaba Redis-ului (`--maxmemory 64mb --maxmemory-policy allkeys-lru`), nu a proxy-ului;
  de aceea `PROXY_CACHE_MAX_ENTRIES` a disparut.

**Backend-ul cazut nu opreste proxy-ul.** Clientul e configurat cu `AbortOnConnectFail = false`, deci
proxy-ul porneste si fara Redis. Cat timp Redis nu raspunde, fiecare citire e servita de un nod,
raspunsurile nu se stocheaza (`CacheStoresSkipped`) si fiecare apel nereusit se numara in
`CacheBackendErrors`. Singurul caz periculos e o **invalidare** nereusita, pentru ca scrierea s-a
aplicat si alta instanta poate tine inca valoarea veche: aceasta se logheaza ca `Error` si nu se
numara ca invalidare.

## Consecinte

- Partajarea se poate arata: `docker compose --profile multi up -d proxy-2` porneste o a doua instanta
  pe 7010, iar o citire cacheata prin 7000 e `HIT` pe 7010, iar o scriere prin 7010 invalideaza pentru 7000.
- Cost: un drum dus-intors la Redis pe fiecare citire cacheabila, cu deadline propriu
  (`PROXY_REDIS_TIMEOUT_MS`, 200 ms), ales mai mic decat timeout-ul unui nod ca un cache lent sa nu
  coste mai mult decat aduce. Se vede in `doc/results/` (acelasi scenariu, cu si fara cache).
- `Enabled` (`PUT /proxy/admin/cache`) ramane **local instantei** apelate: a-l citi din Redis la fiecare
  cerere ar insemna un drum dus-intors chiar si cu cache-ul oprit, adica ar incarca exact scenariul
  "fara cache" al masuratorilor. Oprirea cache-ului sterge totusi intrarile comune, deci alta instanta
  nu mai poate servi din ele. Cu mai multe instante, fiecare se opreste separat - e un instrument de
  laborator, ca `/admin/fault`.
- Un singur Redis, nereplicat: e un domeniu de eroare nou, motiv pentru care degradarea de mai sus
  exista si e testata. Cheile poarta hash tag, deci un cluster le-ar tine in acelasi slot.
- Degradarea trebuie sa fie si **ieftina**, nu doar corecta. Doua lucruri o fac asa, amandoua gasite
  masurand cu Redis oprit (vezi "Degradare verificata manual" in `doc/httpApiV3.md`): clientul e configurat
  `BacklogPolicy.FailFast`, altfel ar pune comenzile la coada si fiecare citire ar astepta expirarea
  timeout-ului, iar store-ul nici nu incearca apelul cand conexiunea e picata (`IsConnected`), la fel cum
  breaker-ul nu mai cheama un nod cazut. Fara ele: citiri la ~1s si debit de 10 ori mai mic; cu ele: ~5ms
  in plus per citire. Esecurile se numara la fiecare apel, dar se logheaza doar tranzitiile, ca un backend
  picat sa nu-si inunde propriul log.
- Store-ul de date ramane SQLite comun, valabil pe un singur host (ADR 0001): Redis cacheaza raspunsuri,
  nu inlocuieste store-ul.
