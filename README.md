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

### 1. Start the stack

  bash tools/stack/up.sh

  powershell -ExecutionPolicy Bypass -File tools/stack/up.ps1

It starts Redis, the three warehouse nodes and the proxy, waits until a node answers
through the proxy, and prints the commands below. The plain compose equivalent is
"docker compose up -d proxy": its depends_on pulls the nodes and Redis along, but it
returns before the nodes are ready.

### 2. Add receivers, one per terminal

  docker compose run --rm receiver-http

It asks for a receiver name, the subjects to subscribe to (comma separated) and the
payload format (json or xml, empty for json). Give those three as variables instead and
it starts without asking anything, which is what to use for a second or third receiver:

  docker compose run --rm -e WAREHOUSE_FORMAT=json -e RECEIVER_NAME=alice -e RECEIVER_SUBJECTS=orders receiver-http

  docker compose run --rm -e WAREHOUSE_FORMAT=xml -e RECEIVER_NAME=bob -e RECEIVER_SUBJECTS=orders,billing receiver-http

Add -d to either one to leave it running in the background instead of holding the
terminal (docker logs <container> shows what it is doing).

Add as many as you like. The name is the identity: it is hashed into the receiver id,
so a receiver keeps its subscription and its place in the delivery state across
restarts. Two receivers started with different names both get every message of a
subject they share; two started with the *same* name are a competing pair on one
subscription, and each message goes to whichever of them pulls it first.

### 3. Add senders

  docker compose run --rm sender-http

It asks for the subjects and the content of each message, then offers to print what
happened to it: one delivery line per subscribed receiver, with its state and attempts.
Several senders can run at once.

### 4. Watch what happened

  curl http://localhost:7000/messages?limit=5

  curl -H "Accept: application/xml" http://localhost:7000/messages?limit=5

  curl http://localhost:7000/metrics

Each receiver writes its own files on the receiver volume, named after it:
effects-http-<name>.log (what it actually did, once per message) and
receiver-http-<name>.log (its own log). To read them:

  docker compose run --rm --no-deps --entrypoint sh receiver-http -c 'ls /data && cat /data/effects-http-*.log'

### 5. Stop it

  bash tools/stack/down.sh

  powershell -ExecutionPolicy Bypass -File tools/stack/down.ps1

Only the part 3 services are stopped and no volume is removed, so the store survives.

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
