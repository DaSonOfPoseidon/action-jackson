#!/bin/sh
# Runs the .NET SDK in a container so the host needs only Docker. NuGet packages are cached in
# a named volume. Paths are given from the repo root, which is mounted at /src (server/...).
# The labels keep these throwaway containers out of monitoring alerts (ContainerGone) and WUD.
# When scripts/test-db.sh is up, the container joins its network and the data tests use it. The same for
# scripts/test-s3.sh (a throwaway Garage): the storage tests get its TEST_S3_* values.
#   scripts/dotnet.sh ef <args>   runs the dotnet-ef local tool (.config/dotnet-tools.json), e.g.
#   scripts/dotnet.sh ef migrations add <Name> --context LanDbContext -o Migrations/Lan \
#     --project server/src/ActionJackson.Data --startup-project server/src/ActionJackson.Data
set -e
cd "$(dirname "$0")/.."
network=bridge
if docker inspect aj-testdb >/dev/null 2>&1; then
	network=aj-test
	: "${TEST_DATABASE_URL:=Host=aj-testdb;Username=postgres;Password=test}"
	export TEST_DATABASE_URL
fi
if docker inspect aj-tests3 >/dev/null 2>&1; then
	network=aj-test
	# KEY=VALUE lines; the secret is read from Garage here and goes only into the environment of this run.
	while IFS== read -r key value; do
		export "$key=$value"
	done <<ENVLINES
$(scripts/test-s3.sh env)
ENVLINES
fi
# Each run is a fresh container, so the local tool is restored first.
if [ "$1" = ef ]; then
	shift
	set -- sh -c 'dotnet tool restore >/dev/null && exec dotnet tool run dotnet-ef "$@"' ef "$@"
else
	set -- dotnet "$@"
fi
# Memory: 3g, no swap (the default cap is 1g, docker-mem-guard). Api.Tests builds a whole application per test class and peaked
# at about 1 GiB with 830 tests (the next admin test classes crashed its host at the default cap), and at 1.95 GiB with 1560 tests:
# at 2g the kernel's OOM killer ended the test host ("Test host process crashed") as soon as the edge snapshot's tests were added.
# AJ_DOTNET_MEMORY overrides the cap.
memory=${AJ_DOTNET_MEMORY:-3g}
exec docker run --rm -i \
	--label monitoring.ignore=true --label wud.watch=false \
	--memory "$memory" --memory-swap "$memory" \
	-v "$PWD:/src" -w /src \
	-v aj-nuget:/root/.nuget/packages \
	-e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 \
	-e TEST_DATABASE_URL --network "$network" \
	-e TEST_S3_SERVICE_URL -e TEST_S3_REGION -e TEST_S3_BUCKET -e TEST_S3_ACCESS_KEY_ID -e TEST_S3_SECRET_ACCESS_KEY \
	mcr.microsoft.com/dotnet/sdk:10.0 "$@"
