# LabPAD

Prerequisites: Docker desktop installed and running.

## Part 1 (sockets)

First start the broker

  docker compose up -d broker

Then in a separate terminal you can run the receiver and sender

  docker compose run --rm receiver

  docker compose run --rm sender

You will be asked for ip and port, the default is broker/6001.

To run multiple instances just open a new terminal and run the same commands.
Note: Multiple brokers not supported.

## Part 2 (gRPC)

The same system over gRPC, start the broker

  docker compose up -d broker-grpc

Then in separate terminals

  docker compose run --rm receiver-grpc

  docker compose run --rm sender-grpc

Default is broker-grpc/6002. Contract is in src/shared/grpc-contracts/Protos/broker.proto, see doc/messageProtocolv2.md

## Part 3 (HTTP, data warehouse behind a reverse proxy)

The same system over HTTP. The broker is replaced by three data-warehouse nodes sharing
one store, and the clients reach them only through the reverse proxy. The proxy caches the
safe reads in Redis, so the cache and its invalidation are shared by every proxy instance.

Start the warehouses, Redis and the proxy

  docker compose up -d proxy

Then in separate terminals

  docker compose run --rm receiver-http

  docker compose run --rm sender-http

The clients use http://proxy:7000 and ask for the payload format (json or xml).

The API is reachable from the host too:

  curl http://localhost:7000/messages?limit=4

  curl -H "Accept: application/xml" http://localhost:7000/messages?limit=4

  curl http://localhost:7000/metrics

The cache is shared, which a second proxy instance on port 7010 shows: a read cached
through one instance is a hit on the other, and a write through either invalidates both.

  docker compose --profile multi up -d proxy-2

Load test with p50/p95/p99, and the degradation scenario (one node made slow or unavailable):

  dotnet run --project tools/LoadTest -c Release

Evidence run (every scenario with and without cache, results and logs saved under doc/results/):

  powershell -ExecutionPolicy Bypass -File tools/evidence/run-evidence.ps1

  bash tools/evidence/run-evidence.sh

Design decisions with the alternatives compared: doc/adr/.

See doc/httpApiV3.md for the HTTP methods, the format choice, the proxy policies
(cache TTL, invalidation and its Redis store, round robin, timeout, backoff with jitter,
circuit breaker, concurrency limiting) and how to reproduce the measurements.

## Tests

  dotnet test LabPAD.sln

## Rebuild after code changes

  docker compose build --no-cache <serviceName>
