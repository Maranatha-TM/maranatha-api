#!/bin/bash
# Starts a published release the way the Plesk server does, on a throwaway layout
# (deploy/plesk/README.md): Node.js runs app.js, which starts the API, which migrates an
# empty database; /health must answer through the launcher. A second launcher must reuse
# the running API rather than start another (two would both send the queued emails).
#
#   smoke-test.sh <published-app-dir>
set -euo pipefail

app="$(cd "$1" && pwd)"
home="$(mktemp -d)"
base="$home/maranatha-api/stage"
app_root="$home/api-stage.maranathatm.ro"

mkdir -p "$base/releases" "$base/data" "$app_root"
ln -s "$app" "$base/releases/smoke"
echo smoke > "$base/current"
cat > "$base/api.env" <<'ENV'
ConnectionStrings__Sqlite=Data Source={base}/data/maranatha.db
Storage__Path={base}/data/files
Database__BackupPath={base}/data/backups
DataProtection__KeyPath={base}/data/dp-keys
ENV
cp "$app/deploy/app.js" "$app_root/app.js"
echo stage > "$app_root/maranatha-env"

api_pid() { grep -o '"pid":[0-9]*' "$base/run/api.json" | grep -o '[0-9]*$'; }

HOME="$home" PORT=3199 node "$app_root/app.js" &
first=$!
HOME="$home" PORT=3198 node "$app_root/app.js" &
second=$!
trap 'kill $first $second 2>/dev/null; [ -f "$base/run/api.json" ] && kill "$(api_pid)" 2>/dev/null; true' EXIT

healthy=""
for _ in $(seq 60); do
  if curl -fsS -m 10 http://127.0.0.1:3199/health; then healthy=1; break; fi
  sleep 2
done
echo
if [ -z "$healthy" ]; then
  echo "::error::/health never answered through the launcher"
  cat "$base/run/api.log" || true
  exit 1
fi

pid="$(api_pid)"
curl -fsS -m 10 http://127.0.0.1:3198/health
echo
[ "$(api_pid)" = "$pid" ] || { echo "::error::the second launcher started another API"; exit 1; }
[ -f "$base/data/maranatha.db" ] || { echo "::error::no database at {base}/data"; exit 1; }

# The admins command writes the live database while the API runs: the account it adds can sign
# in through the launcher at once, with a password shorter than the site's rule (it is ours).
mkdir -p "$home/maranatha-api/bin"
cp "$app/deploy/maranatha-admin" "$home/maranatha-api/bin/maranatha-admin"
export MARANATHA_ADMIN_WAKE_URL=http://127.0.0.1:3199/health
printf 'smok\n' | HOME="$home" bash "$home/maranatha-api/bin/maranatha-admin" stage add smoke@maranatha.test Smoke Test
HOME="$home" bash "$home/maranatha-api/bin/maranatha-admin" stage list | grep -q '^smoke@maranatha.test' \
  || { echo "::error::admins list doesn't show the added admin"; exit 1; }
curl -fsS -m 10 -o /dev/null -H 'Content-Type: application/json' \
  -d '{"email":"smoke@maranatha.test","password":"smok"}' http://127.0.0.1:3199/auth/login \
  || { echo "::error::the admin added by the command can't sign in"; exit 1; }

echo "smoke test passed: API pid $pid, database $(du -h "$base/data/maranatha.db" | cut -f1)"
