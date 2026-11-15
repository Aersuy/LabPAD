# ADR 0004 - Cache cu TTL, invalidare la orice scriere si contor de generatie

Stare: Acceptat (2026-11-15, inlocuieste varianta din 2026-11-08)

## Context

Proxy-ul cacheaza citirile din familia `/messages`, `/message` ca sa scada timpul de raspuns. Varianta
initiala avea doua probleme:

1. Un `GET` pornit **inainte** de un `PUT` putea pune in cache raspunsul vechi **dupa** ce `PUT`-ul
   invalidase. Valoarea veche era servita pana la expirarea TTL-ului (5 s).
2. Un `PUT` care expira la proxy (sau primea `5xx`) nu invalida deloc, desi nodul il putea aplica.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. Doar TTL | simplu | orice scriere e invizibila pana la TTL |
| B. TTL + invalidare dupa scrierile reusite (varianta initiala) | scrierile reusite se vad imediat | problemele 1 si 2 de mai sus |
| **C. TTL + invalidare la orice scriere + contor de generatie + hold-off dupa o scriere incerta** | inchide cursa GET/PUT; o scriere incerta nu lasa valori vechi in cache | o scriere esuata goleste cache-ul (cateva miss-uri in plus) |
| D. Revalidare cu ETag / `If-None-Match` | corect fara invalidare | fiecare hit tot ajunge la nod, deci castigul de latenta dispare in mare parte |
| E. Fara cache | mereu corect | pierde cerinta de caching din enunt |

## Decizie

Optiunea C:

- `ResponseCache` are un **contor de generatie**. Un `GET` citeste generatia inainte sa fie trimis la nod;
  raspunsul e stocat, si mai tarziu servit, doar daca intre timp nu a avut loc nicio invalidare.
- **Orice scriere invalideaza**, indiferent de rezultat (succes, `5xx`, timeout, client plecat), pentru ca
  un esec la proxy nu dovedeste ca scrierea nu a fost aplicata.
- O scriere cu **rezultat necunoscut** opreste stocarea pentru inca un TTL (hold-off): nodul o poate aplica
  dupa ce proxy-ul a renuntat, iar o citire facuta intre timp ar aduce valoarea veche.
- Generatia e globala, nu per cale: toate caile cacheabile sunt sub familia invalidata.

## Consecinte

- Garantia: dupa ce raspunsul unei scrieri a ajuns la client, nicio citire nu mai primeste din cache o
  valoare de dinaintea ei. Ramane fereastra inevitabila dintre aplicarea scrierii pe nod si sosirea
  raspunsului la proxy.
- Dupa o scriere incerta, garantia e marginita de TTL: daca nodul ar aplica scrierea la mai mult de un TTL
  dupa ce proxy-ul a renuntat, o citire facuta intre timp ar putea fi cacheata (practic exclus: timeout-ul
  per incercare e 2 s, TTL-ul 5 s).
- Metrici noi: `CacheStoresSkipped` (raspunsuri nestocate din aceste motive). Teste: cursa GET-inainte-de-PUT,
  scriere cu timeout, scriere cu `5xx`, hold-off.
- Cache-ul poate fi oprit la runtime (`PUT /proxy/admin/cache`), ca sa se masoare cu si fara el.
