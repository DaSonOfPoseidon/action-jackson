#!/bin/sh
# The Playwright run through a real edge, all in containers (the host needs only Docker). Run `npm run build` in
# apps/web first (scripts/node.sh npm run build): this stages what it built.
#   1. publishes the edge and the API (scripts/dotnet.sh publish) into build/e2e/edge and build/e2e/api;
#   2. stages build/e2e/sites/<key> from apps/web/dist with scripts/stage-sites.sh, the staging the Pi deploy uses;
#   3. starts two edges (aspnet image) on a throwaway network, with a random per-run Edge__Key (never printed, not a
#      deploy secret): `edge` has an API address nothing listens on, so its API counts as down, and `edge-api` proxies
#      to the real API (a third, `edge-snapshot`, is started in step 5b, and a fourth, `edge-queue`, in step 5c, after the API is up).
#      `edge`'s data folder holds a file that is not a database, so it keeps no queue of requests (docs/reference/offline-queue.md: with
#      no database a write is the 503) and every write the specs send it stays the offline answer they expect;
#   4. starts the real API (aspnet image) on a fresh database of the throwaway Postgres (scripts/test-db.sh, the one the
#      data tests use). It migrates and seeds at start; the script waits until /healthz says "db":"ok" (the port opening
#      is not enough: docs/pitfalls.md, "A readiness probe that passes before the real service is up"). The API gets
#      its connection string, the key and the S3 settings of the throwaway Garage (scripts/test-s3.sh, the one the storage
#      tests use: its key is random, made with the container, and reaches the API only through the environment, never a
#      printed command), so the admin e2e attaches files for real. Redis and SMTP are optional and left out;
#   5. makes the two e2e admin accounts in the running API (`--create-admin`, the password piped to its stdin: it is
#      random per run, never an argument, never printed, and reaches Playwright only as E2E_ADMIN_PASSWORD, and
#      E2E_ADMIN_SIGNOUT_PASSWORD for the second account, which only the sign-out test uses: signing out ends every session
#      of an account, so it must not be an account another parallel test is signed in as);
#   6. runs the Playwright image (the tag is the exact @playwright/test version) on that network. Its Chromium maps
#      *.localhost and localhost to an edge, so the specs open http://<key>.localhost like a visitor. Four addresses go
#      in: EDGE_ORIGIN (the API-down edge, which every spec uses), EDGE_API_ORIGIN (the edge with the API behind it,
#      which e2e/lan-forms.spec.ts, lan-quote.spec.ts and lan-book.spec.ts use for real submissions) and
#      EDGE_API_TUNNEL_ORIGIN (the same edge's tunnel listener, port 8081, which e2e/admin.spec.ts uses: only that
#      listener tells the API the request came over https, so only there can the admin's Secure cookies be issued; and
#      e2e/car-forms.spec.ts, which sets a CF-Connecting-IP of its own there so its rate limits are not the lan blocks') and
#      EDGE_SNAPSHOT_ORIGIN (the third edge, which holds a snapshot and has lost its API: e2e/offline-snapshot.spec.ts) and
#      EDGE_QUEUE_ORIGIN with EDGE_QUEUE_CONTROL (the fourth edge, whose API is cut and restored during the run, and the forwarder's
#      control address: e2e/offline-queue.spec.ts);
#   7. removes the containers, the network and the database on any exit (trap), so a failed run leaves nothing behind
#      (the shared Postgres container stays up, as scripts/check.sh leaves it). The names carry the process id, so no
#      fixed name is ever in use and two runs back to back (or at once) don't clash. Nothing here touches the deployed
#      stack (deploy/pc, project action-jackson) or its volumes.
# Extra arguments go to `playwright test` (scripts/web-e2e.sh e2e/edge.spec.ts). The HTML report is apps/web/playwright-report.
set -eu
cd "$(dirname "$0")/.."

die() {
	echo "web-e2e.sh: $*" >&2
	exit 1
}

[ -d apps/web/dist ] || die "apps/web/dist is missing: build the apps first (scripts/node.sh npm run build)"
playwright_version=$(python3 -I -c 'import json; print(json.load(open("apps/web/package.json"))["devDependencies"]["@playwright/test"])')
printf '%s' "$playwright_version" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+$' || die "@playwright/test must be pinned to an exact version in apps/web/package.json"
[ -d apps/web/node_modules/@playwright/test ] || die "apps/web/node_modules is missing: scripts/node.sh npm ci --ignore-scripts"

network=aj-e2e-$$
edge=aj-e2e-edge-$$
edge_api=aj-e2e-edge-api-$$
edge_snapshot=aj-e2e-edge-snapshot-$$
edge_queue=aj-e2e-edge-queue-$$
forwarder=aj-e2e-fwd-$$
forwarder_queue=aj-e2e-fwd-queue-$$
api=aj-e2e-api-$$
database=aj_e2e_$$
database_created=
cleanup() {
	status=$?
	if [ "$status" -ne 0 ]; then
		for name in "$edge" "$edge_api" "$edge_snapshot" "$edge_queue" "$forwarder" "$forwarder_queue" "$api"; do
			if docker inspect "$name" >/dev/null 2>&1; then
				echo "web-e2e.sh: failed (exit $status); last 30 log lines of $name:" >&2
				docker logs --tail 30 "$name" >&2 || true
			fi
		done
	fi
	docker rm -f "$edge" "$edge_api" "$edge_snapshot" "$edge_queue" "$forwarder" "$forwarder_queue" "$api" >/dev/null 2>&1 || true
	docker network rm "$network" >/dev/null 2>&1 || true
	if [ -n "$database_created" ]; then
		docker exec aj-testdb psql -U postgres -c "DROP DATABASE IF EXISTS $database WITH (FORCE)" >/dev/null 2>&1 || true
	fi
}
trap cleanup EXIT
trap 'exit 130' INT TERM

# 1 and 2. The edge, the API and the sites the edge serves.
rm -rf build/e2e
mkdir -p build/e2e
scripts/dotnet.sh publish server/src/ActionJackson.Edge -c Release -p:UseAppHost=false -o build/e2e/edge
[ -f build/e2e/edge/ActionJackson.Edge.dll ] || die "the publish did not produce build/e2e/edge/ActionJackson.Edge.dll"
scripts/dotnet.sh publish server/src/ActionJackson.Api -c Release -p:UseAppHost=false -o build/e2e/api
[ -f build/e2e/api/ActionJackson.Api.dll ] || die "the publish did not produce build/e2e/api/ActionJackson.Api.dll"
scripts/stage-sites.sh apps/web/dist build/e2e/sites

# 3. The edges. The key goes to the containers through the environment of this shell, never into a printed command. Both
# edges and the API share it: the API trusts X-Client-IP only on a request that carries it.
Edge__Key=$(openssl rand -hex 32)
export Edge__Key
docker network create --label monitoring.ignore=true "$network" >/dev/null
start_edge() {
	# $1 container name, $2 network alias, $3 the API address it proxies to; the rest are more arguments for docker run. Each edge has
	# a data folder of its own (a tmpfs of its container, or the folder in $edge_data: the database of the snapshot and of the queue), so
	# the API-down edge has no snapshot and its answers stay the 503s the specs expect.
	edge_name=$1 edge_alias=$2 api_url=$3
	shift 3
	if [ -n "${edge_data:-}" ]; then
		set -- -v "$edge_data:/data" "$@"
	else
		set -- --tmpfs /data "$@"
	fi
	docker run -d --name "$edge_name" --network "$network" --network-alias "$edge_alias" \
		--label monitoring.ignore=true --label wud.watch=false \
		--memory 512m --memory-swap 512m \
		-v "$PWD/build/e2e/edge:/app:ro" -v "$PWD/build/e2e/sites:/sites:ro" -w /app \
		-e Edge__Key -e Edge__WebRoot=/sites -e Edge__ApiUrl="$api_url" -e Edge__DataDir=/data "$@" \
		-e ASPNETCORE_HTTP_PORTS= -e ASPNETCORE_FORWARDEDHEADERS_ENABLED=false -e HTTP_PORT=8080 -e TUNNEL_PORT=8081 \
		-e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
		mcr.microsoft.com/dotnet/aspnet:10.0 dotnet /app/ActionJackson.Edge.dll >/dev/null
}
# The API-down edge's data folder holds a file that is not a database: the edge starts (it logs the damaged database and runs without
# one), keeps no snapshot, and queues nothing, so a consultation or a booking sent to it is the offline answer, as the specs expect.
# The queue itself is run by edge-queue (step 5c).
mkdir -p build/e2e/down-data
head -c 4096 /dev/zero >build/e2e/down-data/edge.db
chmod 777 build/e2e/down-data
chmod 666 build/e2e/down-data/edge.db
edge_data=$PWD/build/e2e/down-data
start_edge "$edge" edge http://127.0.0.1:9
edge_data=
start_edge "$edge_api" edge-api http://api:8080

# 4. The API, on a fresh database of the throwaway Postgres. test-db.sh prints the connection string without a database
# (its last line is TEST_DATABASE_URL=...); the password in it is the throwaway one, not a secret. The API container joins
# that network to reach the database, and this run's network (as `api`) so the second edge reaches it.
test_db=$(scripts/test-db.sh up | sed -n 's/^TEST_DATABASE_URL=//p')
[ -n "$test_db" ] || die "scripts/test-db.sh up did not print TEST_DATABASE_URL"
docker exec aj-testdb psql -U postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $database" >/dev/null
database_created=1
ConnectionStrings__Postgres="$test_db;Database=$database"
export ConnectionStrings__Postgres
# The throwaway Garage, on the same network (aj-test), and its values as the API reads them. `up` prints nothing: the key is
# read from `env` into variables here, and handed to the container by name (-e NAME), so it is in no printed command.
scripts/test-s3.sh up
while IFS== read -r name value; do
	case $name in
	TEST_S3_SERVICE_URL) S3__ServiceUrl=$value ;;
	TEST_S3_REGION) S3__Region=$value ;;
	TEST_S3_BUCKET) S3__Bucket=$value ;;
	TEST_S3_ACCESS_KEY_ID) S3__AccessKeyId=$value ;;
	TEST_S3_SECRET_ACCESS_KEY) S3__SecretAccessKey=$value ;;
	esac
done <<ENVLINES
$(scripts/test-s3.sh env)
ENVLINES
[ -n "${S3__SecretAccessKey:-}" ] || die "scripts/test-s3.sh env did not give a key"
export S3__ServiceUrl S3__Region S3__Bucket S3__AccessKeyId S3__SecretAccessKey
docker run -d --name "$api" --network aj-test \
	--label monitoring.ignore=true --label wud.watch=false \
	--memory 512m --memory-swap 512m \
	-v "$PWD/build/e2e/api:/app:ro" -w /app \
	-e Edge__Key -e ConnectionStrings__Postgres \
	-e S3__ServiceUrl -e S3__Region -e S3__Bucket -e S3__AccessKeyId -e S3__SecretAccessKey \
	-e ASPNETCORE_HTTP_PORTS= -e HTTP_PORT=8080 -e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
	mcr.microsoft.com/dotnet/aspnet:10.0 dotnet /app/ActionJackson.Api.dll >/dev/null
docker network connect --alias api "$network" "$api"
# The probe asks over the network, the way the edge does, and wants "db":"ok" (the API listens only after it migrated and
# seeded, and answers 503 while the database is down). A stopped container ends the wait at once.
api_ip=$(docker inspect -f "{{(index .NetworkSettings.Networks \"$network\").IPAddress}}" "$api")
tries=0
until body=$(curl -fsS -m 3 "http://$api_ip:8080/healthz" 2>/dev/null) && printf '%s' "$body" | grep -q '"db":"ok"'; do
	[ "$(docker inspect -f '{{.State.Running}}' "$api")" = true ] || die "the API container stopped before it was ready"
	tries=$((tries + 1))
	[ "$tries" -lt 90 ] || die "the API did not report \"db\":\"ok\" within 90 seconds (last answer: ${body:-none})"
	sleep 1
done

# 5. The e2e admins, made in the running API (it is migrated and seeded: the health wait above saw "db":"ok"). Each password
# is generated here and piped to the command's stdin by the shell's own printf, so it is in no argument and no log line. The
# second account is the sign-out test's alone: a sign-out updates the account's security stamp and ends all its sessions.
E2E_ADMIN_PASSWORD=$(openssl rand -hex 16)
E2E_ADMIN_SIGNOUT_PASSWORD=$(openssl rand -hex 16)
export E2E_ADMIN_PASSWORD E2E_ADMIN_SIGNOUT_PASSWORD
printf '%s\n' "$E2E_ADMIN_PASSWORD" |
	docker exec -i "$api" dotnet /app/ActionJackson.Api.dll --create-admin --email e2e-admin@example.test --password-stdin >/dev/null ||
	die "the e2e admin could not be made (--create-admin did not exit 0)"
printf '%s\n' "$E2E_ADMIN_SIGNOUT_PASSWORD" |
	docker exec -i "$api" dotnet /app/ActionJackson.Api.dll --create-admin --email e2e-admin-signout@example.test --password-stdin >/dev/null ||
	die "the e2e sign-out admin could not be made (--create-admin did not exit 0)"

# 5b. The third edge, `edge-snapshot`, which holds a snapshot of the real API and then loses the API, so the pages that show the
# snapshot's data can be run against it (e2e/offline-snapshot.spec.ts). It reaches the API through a forwarder (apps/web/scripts/
# tcp-forward.mjs in a node container, the alias `api-snap`) that this script removes once the edge holds a snapshot: the name then
# stops resolving, so the edge's next connect fails at once, its breaker goes Down and it answers the five public reads from the
# snapshot. Nothing is a bare sleep: each step waits for its own proof, and a wait that runs out fails the run.
#   - the forwarder prints its "listening" line (the edge fetches its snapshot once at start and again only after the interval, so
#     the forwarder must be there first);
#   - the edge logs "The snapshot as of ... was taken" (its Information line; the as-of instant only, never the key or the body);
#   - after the cut, a read through the edge answers with X-Data-As-Of.
# Its data folder is a tmpfs of its container, and its health probe is every 2 seconds (the shortest the edge takes).
docker run -d --name "$forwarder" --network "$network" --network-alias api-snap \
	--label monitoring.ignore=true --label wud.watch=false \
	--memory 128m --memory-swap 128m \
	--user "$(id -u):$(id -g)" -e HOME=/tmp \
	-v "$PWD/apps/web/scripts:/scripts:ro" \
	node:24.21.0-bookworm-slim node /scripts/tcp-forward.mjs 8080 api 8080 0.0.0.0 >/dev/null
tries=0
until docker logs "$forwarder" 2>&1 | grep -q '^tcp-forward: listening'; do
	[ "$(docker inspect -f '{{.State.Running}}' "$forwarder")" = true ] || die "the forwarder stopped before it listened"
	tries=$((tries + 1))
	[ "$tries" -lt 30 ] || die "the forwarder did not listen within 30 seconds"
	sleep 1
done
start_edge "$edge_snapshot" edge-snapshot http://api-snap:8080 -e Edge__HealthInterval=00:00:02
tries=0
until docker logs "$edge_snapshot" 2>&1 | grep -q 'The snapshot as of .* was taken'; do
	[ "$(docker inspect -f '{{.State.Running}}' "$edge_snapshot")" = true ] || die "the snapshot edge stopped before it took a snapshot"
	tries=$((tries + 1))
	[ "$tries" -lt 60 ] || die "the snapshot edge did not take a snapshot within 60 seconds"
	sleep 1
done
docker rm -f "$forwarder" >/dev/null
snapshot_ip=$(docker inspect -f "{{(index .NetworkSettings.Networks \"$network\").IPAddress}}" "$edge_snapshot")
tries=0
until curl -sS -m 3 -D - -o /dev/null -H 'Host: lan.localhost' "http://$snapshot_ip:8080/api/lan/quotes/pricing" 2>/dev/null | grep -qi '^x-data-as-of:'; do
	[ "$(docker inspect -f '{{.State.Running}}' "$edge_snapshot")" = true ] || die "the snapshot edge stopped"
	tries=$((tries + 1))
	[ "$tries" -lt 30 ] || die "the snapshot edge did not answer a read from its snapshot (X-Data-As-Of) within 30 seconds of the cut"
	sleep 1
done

# 5c. The fourth edge, `edge-queue`, takes the consultations and bookings it is sent while its API is down and sends them when the API is
# back (e2e/offline-queue.spec.ts). Like edge-snapshot it reaches the API through a forwarder, but this one has a control port (a test
# tool, on this run's network only) so the spec cuts and restores the API during the run: `POST /cut` refuses new connections and
# drops the open ones, `POST /restore` listens again. Each step waits for its proof, never a sleep: the forwarder's two lines, and the
# edge's "snapshot ... was taken" (a booking needs a usable snapshot to be taken in). The spec cuts and restores, and waits for the
# edge's breaker itself.
docker run -d --name "$forwarder_queue" --network "$network" --network-alias api-queue \
	--label monitoring.ignore=true --label wud.watch=false \
	--memory 128m --memory-swap 128m \
	--user "$(id -u):$(id -g)" -e HOME=/tmp \
	-v "$PWD/apps/web/scripts:/scripts:ro" \
	node:24.21.0-bookworm-slim node /scripts/tcp-forward.mjs 8080 api 8080 0.0.0.0 9000 >/dev/null
tries=0
until docker logs "$forwarder_queue" 2>&1 | grep -q '^tcp-forward: control'; do
	[ "$(docker inspect -f '{{.State.Running}}' "$forwarder_queue")" = true ] || die "the queue forwarder stopped before it listened"
	tries=$((tries + 1))
	[ "$tries" -lt 30 ] || die "the queue forwarder did not listen within 30 seconds"
	sleep 1
done
start_edge "$edge_queue" edge-queue http://api-queue:8080 -e Edge__HealthInterval=00:00:02
tries=0
until docker logs "$edge_queue" 2>&1 | grep -q 'The snapshot as of .* was taken'; do
	[ "$(docker inspect -f '{{.State.Running}}' "$edge_queue")" = true ] || die "the queue edge stopped before it took a snapshot"
	tries=$((tries + 1))
	[ "$tries" -lt 60 ] || die "the queue edge did not take a snapshot within 60 seconds"
	sleep 1
done

# 6. Playwright. Its global setup waits until each edge serves a real page of every site, and until the API answers a
# real request through the second edge (docs/pitfalls.md: /healthz alone passes before the files are served), so there is no
# sleep here.
docker run --rm -i \
	--label monitoring.ignore=true --label wud.watch=false \
	--memory 2g --memory-swap 2g --shm-size 1g \
	--network "$network" \
	--user "$(id -u):$(id -g)" -e HOME=/tmp \
	-e CI -e EDGE_ORIGIN=http://edge:8080 -e EDGE_API_ORIGIN=http://edge-api:8080 -e EDGE_API_TUNNEL_ORIGIN=http://edge-api:8081 \
	-e EDGE_SNAPSHOT_ORIGIN=http://edge-snapshot:8080 -e EDGE_QUEUE_ORIGIN=http://edge-queue:8080 -e EDGE_QUEUE_CONTROL=http://api-queue:9000 \
	-e E2E_ADMIN_PASSWORD -e E2E_ADMIN_SIGNOUT_PASSWORD \
	-v "$PWD:/src" -w /src/apps/web \
	"mcr.microsoft.com/playwright:v$playwright_version-noble" \
	npx --no-install playwright test "$@"
