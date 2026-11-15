# Rezultate LoadTest

Rulat: 2026-11-15 20:59:48 +02:00
Tinta: http://localhost:7000/, nodul degradat: http://localhost:7001/
Incarcare: 32 clienti, 80% citiri, Json, fereastra 20s dupa 2s warmup, pauza intre scenarii 6s, nod lent = 3000ms

Latentele sunt masurate de client (end-to-end prin proxy), contoarele proxy-ului sunt diferenta
dintre `/metrics` dupa si inainte de scenariu.

| Scenariu | dw-1 | Cache | req/s | p50 | p95 | p99 | max | esuate | hit ratio | incercari upstream | esecuri upstream | retry | short-circuit | req/conexiune |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| healthy-cache | Healthy | da | 403.2 | 12.5ms | 467.5ms | 1394.0ms | 3996.7ms | 0 | 26.4 % | 6540 | 46 | 46 | 0 | 256.9 |
| healthy-nocache | Healthy | nu | 400.3 | 19.2ms | 462.8ms | 1069.3ms | 2798.8ms | 0 | 0.0 % | 8969 | 18 | 18 | 0 | 279.7 |
| slow-cache | Slow | da | 254.0 | 108.9ms | 317.8ms | 918.8ms | 2286.3ms | 0 | 9.7 % | 4832 | 34 | 1599 | 1565 | 162.5 |
| slow-nocache | Slow | nu | 191.1 | 175.3ms | 336.8ms | 496.9ms | 1244.3ms | 0 | 0.0 % | 4341 | 0 | 1447 | 1447 | 135.7 |
| down-cache | Unavailable | da | 165.9 | 166.7ms | 418.1ms | 499.3ms | 1689.8ms | 0 | 16.0 % | 3216 | 0 | 1073 | 1073 | 115.2 |
| down-nocache | Unavailable | nu | 118.2 | 363.8ms | 523.7ms | 561.9ms | 626.0ms | 0 | 0.0 % | 2589 | 0 | 864 | 864 | 81.0 |

Pe operatii (citirile sunt cele pe care le serveste cache-ul):

| Scenariu | Operatie | n | esuate | p50 | p95 | p99 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| healthy-cache | ReadPage | 6435 | 0 | 11.8ms | 17.8ms | 23.2ms |
| healthy-cache | WriteMessage | 1630 | 0 | 166.8ms | 1385.7ms | 2333.4ms |
| healthy-nocache | ReadPage | 6368 | 0 | 18.3ms | 85.5ms | 134.3ms |
| healthy-nocache | WriteMessage | 1638 | 0 | 163.9ms | 1069.2ms | 2045.1ms |
| slow-cache | ReadPage | 4040 | 0 | 114.4ms | 235.0ms | 343.8ms |
| slow-cache | WriteMessage | 1040 | 0 | 69.7ms | 628.5ms | 1103.6ms |
| slow-nocache | ReadPage | 3032 | 0 | 192.6ms | 322.8ms | 374.5ms |
| slow-nocache | WriteMessage | 789 | 0 | 70.0ms | 488.2ms | 768.2ms |
| down-cache | ReadPage | 2645 | 0 | 275.9ms | 415.8ms | 454.9ms |
| down-cache | WriteMessage | 674 | 0 | 58.7ms | 472.0ms | 943.1ms |
| down-nocache | ReadPage | 1890 | 0 | 401.7ms | 533.0ms | 569.9ms |
| down-nocache | WriteMessage | 473 | 0 | 50.3ms | 257.8ms | 433.2ms |
