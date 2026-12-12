#!/usr/bin/env bash
set -euo pipefail
umask 077
if [[ -z ${DISPLAY:-} ]]; then
	echo 'Start the private trial from a desktop session with X11 or XWayland.' >&2
	exit 1
fi
cd "$(dirname "$0")/../.."
for tool in dotnet podman openssl curl; do
	command -v "$tool" >/dev/null || {
		echo "Missing $tool" >&2
		exit 1
	}
done
if [[ $(podman info --format '{{.Host.Security.Rootless}}') != true ]]; then
	echo 'Run this trial as a regular user with rootless Podman.' >&2
	exit 1
fi

dotnet build TitusBooks.slnx -c Release --nologo -v quiet
root=$PWD
work=$(mktemp -d /tmp/titusbooks-trial.XXXXXXXX)
database=
api=
# Invoked indirectly by the EXIT trap.
# shellcheck disable=SC2329
cleanup() {
	if [[ -n $api ]]; then
		kill "$api" 2>/dev/null || true
		wait "$api" || true
	fi
	if [[ -n $database ]]; then
		podman stop -t 5 "$database" >/dev/null || echo "Check trial container $database" >&2
	fi
	rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT TERM HUP
cd "$work"
ulimit -c 0
echo 'Private trial - all database changes are discarded when you close TitusBooks.'
password=$(openssl rand -hex 32)
database=$(POSTGRES_PASSWORD="$password" podman run --rm -d --log-driver=none \
	-p 127.0.0.1::5432 --tmpfs /var/lib/postgresql/data:rw \
	-e POSTGRES_PASSWORD -e POSTGRES_DB=books docker.io/library/postgres:16-alpine)
port=$(podman port "$database" 5432)
for ((i = 0; i < 60; i++)); do
	if podman exec "$database" pg_isready -q -h 127.0.0.1 -U postgres -d books; then break; fi
	sleep 0.5
done
socket=$work/api.sock
(
	# Keep inherited host configuration and database secrets out of the API command line.
	mapfile -t inherited < <(compgen -e)
	export -n "${inherited[@]}"
	export HOME PATH TITUSBOOKS_RUN_MIGRATIONS=true
	export TITUSBOOKS_CONNECTIONSTRING="Host=127.0.0.1;Port=${port##*:};Database=books;Username=postgres;Password=$password"
	exec dotnet "$root/src/FinancialApp.Api/bin/Release/net10.0/FinancialApp.Api.dll" --urls "http://unix:$socket"
) >api.log 2>&1 &
api=$!
unset password TITUSBOOKS_CONNECTIONSTRING
for ((i = 0; i < 60; i++)); do
	if curl --noproxy '*' --unix-socket "$socket" -fs http://localhost/health/database >/dev/null; then
		TITUSBOOKS_TRIAL_SOCKET="$socket" dotnet "$root/src/FinancialApp.Desktop/bin/Release/net10.0/FinancialApp.Desktop.dll"
		exit 0
	fi
	kill -0 "$api" 2>/dev/null || break
	sleep 0.5
done
echo 'Trial database or private API failed to start.' >&2
exit 1
