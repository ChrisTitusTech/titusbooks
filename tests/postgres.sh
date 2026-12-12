#!/usr/bin/env bash
# Run against an isolated PostgreSQL instance, never a configured development database.
set -Eeuo pipefail
trap 'echo "PostgreSQL test failed at line $LINENO" >&2' ERR
umask 077
cd "$(dirname "$0")/.."
runtime=${CONTAINER_RUNTIME:-podman}
for tool in "$runtime" openssl curl jq dotnet; do
	command -v "$tool" >/dev/null || {
		echo "Missing $tool" >&2
		exit 1
	}
done
unset TITUSBOOKS_CONNECTIONSTRING
dotnet build src/FinancialApp.Api -c Release --nologo -v quiet
root=$PWD
work=$(mktemp -d /tmp/titusbooks-tests.XXXXXXXX)
cd "$work"
container=
api=
# shellcheck disable=SC2329
cleanup() {
	if [[ -n $api ]]; then
		kill "$api" 2>/dev/null || true
		wait "$api" || true
	fi
	if [[ -n $container ]]; then "$runtime" stop -t 5 "$container" >/dev/null; fi
	rm -rf -- "$work"
}
trap cleanup EXIT
trap 'exit 130' INT TERM HUP
password=$(openssl rand -hex 32)
container=$(POSTGRES_PASSWORD="$password" "$runtime" run -d --rm --tmpfs /var/lib/postgresql/data:rw \
	-p 127.0.0.1::5432 -e POSTGRES_PASSWORD -e POSTGRES_DB=books docker.io/library/postgres:16-alpine)
port=$("$runtime" port "$container" 5432/tcp)
for ((i = 0; i < 60; i++)); do
	if "$runtime" exec "$container" pg_isready -q -h 127.0.0.1 -U postgres -d books; then break; fi
	sleep 0.5
done
db() { "$runtime" exec -i "$container" psql -XqAt -v ON_ERROR_STOP=1 -U postgres -d books "$@"; }
request() { curl --max-time 20 --noproxy '*' --unix-socket "$work/api.sock" "$@"; }
url=http://localhost
get() { request -fsS "$url/$1"; }
post() { request -fsS -H 'Content-Type: application/json' -d "$2" "$url/$1"; }
reject() {
	local code
	code=$(request -sS -o rejected.json -w '%{http_code}' -H 'Content-Type: application/json' -d "$2" "$url/$1")
	[[ $code == 400 ]] && jq -e --arg error "$3" '.error | contains($error)' rejected.json >/dev/null
}
start_api() {
	(
		mapfile -t inherited < <(compgen -e)
		export -n "${inherited[@]}"
		export HOME PATH TITUSBOOKS_RUN_MIGRATIONS=true
		export TITUSBOOKS_CONNECTIONSTRING="Host=127.0.0.1;Port=${port##*:};Database=books;Username=postgres;Password=$password"
		exec dotnet "$root/src/FinancialApp.Api/bin/Release/net10.0/FinancialApp.Api.dll" --urls "http://unix:$work/api.sock"
	) >api.log 2>&1 &
	api=$!
	for ((i = 0; i < 60; i++)); do
		if request -fs "$url/health/database" >/dev/null; then return; fi
		kill -0 "$api" 2>/dev/null || break
		sleep 0.5
	done
	echo "Database migration or API startup failed" >&2
	grep -E 'failed|Exception|ERROR' api.log | head -10 >&2 || true
	exit 1
}

echo 'Checking migrations, restart and period controls'
start_api
kill "$api"
wait "$api"
api=
start_api
db <"$root/tests/period-controls.sql"
org=$(post organizations '{"name":"Example Studio"}' | jq -er .id)
url="$url/organizations/$org"
accounts=$(post accounts/defaults '{}' | jq -e .createdAccounts)
account() { jq -er --arg name "$1" '.[] | select(.name==$name).id' <<<"$accounts"; }
checking=$(account Checking)
cash=$(account Cash)
income=$(account 'Sales Income')

echo 'Checking account isolation and repeat imports'
csv() {
	jq -nc --arg id "$1" '{sourceAccountId:$id,source:"Bank of America",fileName:"sample.csv",
		csvContent:"Date,Description,Amount,Running Bal.\n01/03/2026,Client,25.25,25.25\n02/03/2026,Client,10.00,35.25",
		mapping:{dateColumn:"Date",descriptionColumn:"Description",amountColumn:"Amount",balanceColumn:"Running Bal."}}'
}
reject imports/csv "$(csv "$income")" 'active source account'
for id in "$checking" "$cash"; do
	post imports/csv/preview "$(csv "$id")" | jq -e --arg id "$id" '.validCount==2 and .sourceAccountId==$id' >/dev/null
	post imports/csv "$(csv "$id")" | jq -e '.pendingCount==2 and .duplicateCount==0' >/dev/null
	post imports/csv "$(csv "$id")" | jq -e '.pendingCount==0 and .duplicateCount==2' >/dev/null
done
[[ $(db -c 'SELECT count(*) FROM import_batches') == 2 ]]
rows=$(get 'imports/transactions?status=Pending')
jq -e 'length==4' <<<"$rows" >/dev/null
ids=$(jq -ce --arg id "$checking" 'map(select(.sourceAccountId==$id).id) | select(length==2)' <<<"$rows")
post imports/transactions/categorize "$(jq -nc --argjson ids "$ids" --arg id "$income" '{transactionIds:$ids,categoryAccountId:$id}')" | jq -e '.categorizedCount==2' >/dev/null
batch() { jq -nc --argjson ids "$ids" --arg id "$1" '{transactionIds:$ids,sourceAccountId:$id}'; }
reject imports/transactions/post "$(batch "$cash")" 'posting account'

echo 'Checking atomic posting, balanced entries and Profit and Loss'
db -v org="$org" <<'SQL'
SELECT change_period(:'org',NULL,'2026-01-31','Test closing');
SQL
reject imports/transactions/post "$(batch "$checking")" 'period is closed'
[[ $(db -c 'SELECT count(*) FROM journal_entries') == 0 ]]
get 'imports/transactions?status=Categorized' | jq -e 'length==2' >/dev/null
db -v org="$org" <<'SQL'
SELECT change_period(:'org','2026-01-31',NULL,'Test reopening');
-- Force a failure after journal entries and lines have been written.
CREATE FUNCTION reject_posted_status() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT FROM journal_lines) THEN
        RAISE EXCEPTION 'Test rollback' USING ERRCODE = 'TB001';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER fail_after_lines BEFORE UPDATE OF status ON imported_transactions
    FOR EACH ROW WHEN (NEW.status = 'posted') EXECUTE FUNCTION reject_posted_status();
SQL
reject imports/transactions/post "$(batch "$checking")" 'period is closed'
[[ $(db -c 'SELECT count(*) FROM journal_entries') == 0 ]]
[[ $(db -c 'SELECT count(*) FROM journal_lines') == 0 ]]
get 'imports/transactions?status=Categorized' | jq -e 'length==2' >/dev/null
db -c 'DROP TRIGGER fail_after_lines ON imported_transactions; DROP FUNCTION reject_posted_status()'
post imports/transactions/post "$(batch "$checking")" | jq -e '.postedCount==2' >/dev/null
reject imports/transactions/post "$(batch "$checking")" 'categorized'
[[ $(db -c 'SELECT count(*) FROM (SELECT journal_entry_id FROM journal_lines GROUP BY journal_entry_id HAVING sum(debit)=sum(credit) AND sum(debit)>0) balanced') == 2 ]]
get 'reports/profit-and-loss?startDate=2026-01-01&endDate=2026-02-28' | jq -e '.netIncome==35.25' >/dev/null
get 'reports/trial-balance?endDate=2026-02-28' | jq -e '.totalDebits==35.25 and .totalCredits==35.25' >/dev/null
echo 'Checking uniqueness constraints and legacy imports'
db <<'SQL'
DO $$
DECLARE
    example imported_transactions%ROWTYPE;
BEGIN
    SELECT * INTO STRICT example FROM imported_transactions WHERE status='pending' LIMIT 1;
    example.id := gen_random_uuid();
    BEGIN
        INSERT INTO imported_transactions SELECT example.*;
        RAISE EXCEPTION 'Same-account duplicate was accepted';
    EXCEPTION WHEN unique_violation THEN
        IF SQLERRM NOT LIKE '%ux_imported_transactions_account_fingerprint%' THEN RAISE; END IF;
    END;
END;
$$;
UPDATE imported_transactions SET source_account_id=NULL WHERE status='pending';
SQL
post imports/csv "$(csv "$cash")" | jq -e '.pendingCount==0 and .duplicateCount==2' >/dev/null
echo 'PostgreSQL integration checks passed'
