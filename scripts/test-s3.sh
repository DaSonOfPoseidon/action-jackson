#!/bin/sh
# A throwaway Garage (S3) for the .NET storage tests and the e2e run, on the private network that scripts/test-db.sh
# creates and scripts/dotnet.sh joins. It is the image deploy/pc/compose.yml runs, on that file's garage.toml, with
# one node, a layout, a bucket and a key. Labelled so monitoring and WUD ignore it, and not published on the host.
# The RPC secret, the tokens and the key are random, made when the container is created; none is written to a file.
#   scripts/test-s3.sh up          start it (idempotent) and wait until the S3 API answers
#   scripts/test-s3.sh env [host]  the TEST_S3_* lines to export; with "host", the URL is the container's address, for a
#                                  process that runs on the host (CI) instead of in a container on the network
#   scripts/test-s3.sh down        remove it
set -e
cd "$(dirname "$0")/.."
name=aj-tests3
network=aj-test
bucket=aj-tests3
key_name=aj-test
# The same image as the deployed Garage, read from its compose file so the two cannot drift.
image=$(sed -n 's/^[[:space:]]*image:[[:space:]]*\(dxflrs\/garage:[^[:space:]]*\).*/\1/p' deploy/pc/compose.yml | head -n 1)
[ -n "$image" ] || { echo "test-s3: cannot read the garage image from deploy/pc/compose.yml" >&2; exit 1; }

# The garage binary in the container (the image has only /garage, no shell).
garage() {
	docker exec -e RUST_LOG=warn "$name" /garage "$@"
}

# The container's address on the test network.
address() {
	docker inspect -f "{{(index .NetworkSettings.Networks \"$network\").IPAddress}}" "$name"
}

case "$1" in
up)
	docker network inspect "$network" >/dev/null 2>&1 || docker network create "$network" >/dev/null
	# A container left over from an older image is replaced (it is throwaway).
	if [ "$(docker inspect -f '{{.Config.Image}}' "$name" 2>/dev/null)" != "$image" ]; then
		docker rm -f -v "$name" >/dev/null 2>&1 || true
	fi
	if docker inspect "$name" >/dev/null 2>&1; then
		# A stopped container (after a reboot, say) must be started.
		docker start "$name" >/dev/null
	else
		docker create --name "$name" \
			--label monitoring.ignore=true --label wud.watch=false \
			--network "$network" \
			-e GARAGE_RPC_SECRET="$(openssl rand -hex 32)" \
			-e GARAGE_ADMIN_TOKEN="$(openssl rand -hex 16)" \
			-e GARAGE_METRICS_TOKEN="$(openssl rand -hex 16)" \
			"$image" >/dev/null
		docker cp deploy/pc/garage.toml "$name:/etc/garage.toml"
		docker start "$name" >/dev/null
	fi

	# The node answers its own CLI before the layout is applied.
	tries=0
	until garage status >/dev/null 2>&1; do
		tries=$((tries + 1))
		[ "$tries" -lt 60 ] || { echo "test-s3: garage did not start" >&2; docker logs "$name" >&2; exit 1; }
		sleep 1
	done

	# Layout: version 0 means none was ever applied. Apply exactly version 1; a re-run leaves it alone.
	version=$(garage layout show 2>/dev/null | sed -n 's/^Current cluster layout version: \([0-9][0-9]*\).*/\1/p')
	[ -n "$version" ] || { echo "test-s3: cannot read the layout version" >&2; exit 1; }
	if [ "$version" -eq 0 ]; then
		node=$(garage node id -q 2>/dev/null)
		node=${node%%@*}
		[ -n "$node" ] || { echo "test-s3: cannot read the node ID" >&2; exit 1; }
		garage layout assign -z test -c 1GB "$node" >/dev/null
		garage layout apply --version 1 >/dev/null
	fi

	# The bucket and key commands answer "Layout not ready" for a moment after a layout is applied.
	tries=0
	until garage bucket list >/dev/null 2>&1; do
		tries=$((tries + 1))
		[ "$tries" -lt 60 ] || { echo "test-s3: garage did not become ready after the layout" >&2; exit 1; }
		sleep 1
	done
	garage bucket info "$bucket" >/dev/null 2>&1 || garage bucket create "$bucket" >/dev/null
	garage key info "$key_name" >/dev/null 2>&1 || garage key create "$key_name" >/dev/null
	garage bucket allow "$bucket" --read --write --key "$key_name" >/dev/null

	# Ask the way a client does: the S3 API over TCP at the container's address. An unsigned request is refused with a
	# 403 once the API is up; nothing else listening earlier gives that answer.
	ip=$(address)
	tries=0
	until [ "$(curl -s -o /dev/null -w '%{http_code}' "http://$ip:3900/$bucket" 2>/dev/null)" = 403 ]; do
		tries=$((tries + 1))
		[ "$tries" -lt 60 ] || { echo "test-s3: the S3 API did not answer at $ip:3900" >&2; exit 1; }
		sleep 1
	done
	# A signed request would prove the key too, and the tests do that on their first call. Nothing is printed: the
	# secret is for `env`, never for a log.
	;;
env)
	if [ "$2" = host ]; then
		url="http://$(address):3900"
	else
		url="http://$name:3900"
	fi
	# The key's ID and secret, read from Garage itself.
	info=$(garage key info "$key_name" --show-secret)
	id=$(printf '%s\n' "$info" | sed -n 's/^Key ID:[[:space:]]*\(.*[^[:space:]]\)[[:space:]]*$/\1/p' | head -n 1)
	secret=$(printf '%s\n' "$info" | sed -n 's/^Secret key:[[:space:]]*\(.*[^[:space:]]\)[[:space:]]*$/\1/p' | head -n 1)
	[ -n "$id" ] && [ -n "$secret" ] || { echo "test-s3: cannot read the key from garage" >&2; exit 1; }
	echo "TEST_S3_SERVICE_URL=$url"
	echo "TEST_S3_REGION=garage"
	echo "TEST_S3_BUCKET=$bucket"
	echo "TEST_S3_ACCESS_KEY_ID=$id"
	echo "TEST_S3_SECRET_ACCESS_KEY=$secret"
	;;
down)
	docker rm -f -v "$name" >/dev/null 2>&1 || true
	;;
*)
	echo "usage: $0 up|env [host]|down" >&2
	exit 2
	;;
esac
