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

## Part 4 (cloud: Google Cloud, CI/CD, Terraform, MCP server for Claude)

The part 3 system deployed on Google Cloud: two Compute Engine VMs running the containers (images in
Artifact Registry), the store on Cloud SQL for PostgreSQL, the proxy cache on Memorystore for Redis,
HTTPS through a Cloud Run gateway, logs in Cloud Logging, secrets in Secret Manager. Terraform creates
all of it; GitHub Actions tests every push and deploys the deploy branches when the tests pass
(Workload Identity Federation, no keys). An MCP server lets Claude (custom connector) check the health
of the system, find undelivered messages, read the logs and run fault-injection experiments.

  bash tools/cloud/infra-up.sh <project-id>   # create the Google Cloud environment (terraform)
  bash tools/cloud/build-images.sh            # build and push the images to Artifact Registry
  bash tools/cloud/deploy.sh                  # deploy to the VMs over IAP SSH, smoke test, roll back on failure
  bash tools/cloud/smoke-test.sh              # check the deployed system through the public URL
  bash tools/cloud/collect-evidence.sh        # save the pipeline runs and the smoke test under doc/results/
  bash tools/cloud/mcp-url.sh                 # URL of the Claude custom connector (secret)
  bash tools/cloud/infra-down.sh              # remove everything

### Delivery, rollback and evidence

Every push and pull request builds the solution and runs the tests; a push to master or lab4 then
builds the images and delivers them to the VMs. The delivery replaces the containers one service at
a time, each one answering before the next is touched, so the three nodes no longer restart
together, and it ends with the smoke test above.

A green pipeline means the commit is running in the cloud: if the delivery or the smoke test fails,
the VMs are rolled back to the version they were running and the run is red, and a run that cannot
deliver at all (deploy/gcp-target.env names no environment) fails instead of being skipped.

The evidence stays in the repository, not only in the pipeline: doc/results/cloud-*/ holds the
verdict of every pipeline step as GitHub reports it and the output of the smoke test.

The same topology locally (PostgreSQL instead of SQLite, nginx on :8080, MCP at /mcp/local-token-0123456789):

  docker compose -f docker-compose.yml -f docker-compose.cloud-local.yml up -d --build proxy mcp nginx

The MCP server alone, next to the part 3 stack (anonymous, http://localhost:7100/mcp):

  docker compose up -d mcp

Architecture, diagram, verification and the connector setup: doc/cloudV4.md.
Design decisions: doc/adr/0009 to 0013. Every command run, with its result: doc/commands-log.md.
The submitted version of this part is the tag lab4-v1.0.

## Tests

  dotnet test LabPAD.sln

The PostgreSQL integration tests (part 4 store) run when a server is given, as in CI:

  docker run -d --name pg -e POSTGRES_PASSWORD=test -p 55432:5432 postgres:16-alpine
  LABPAD_TEST_POSTGRES="Host=localhost;Port=55432;Username=postgres;Password=test;Database=postgres" dotnet test LabPAD.sln

## Rebuild after code changes

  docker compose build --no-cache <serviceName>
