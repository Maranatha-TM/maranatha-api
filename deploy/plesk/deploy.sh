#!/bin/bash
# Activates a release that ssh-deploy has unpacked (deploy/plesk/README.md).
#
# Runs on the Plesk server in the chrooted SSH shell, which has bash and a few coreutils but
# no sleep, date, sort or find: waits use `read -t` on an idle coprocess instead.
#
#   deploy.sh <prod|stage> <release-id>
set -euo pipefail

env_name="$1"
id="$2"
case "$env_name" in
  prod) host=api.maranathatm.ro ;;
  stage) host=api-stage.maranathatm.ro ;;
  *) echo "unknown environment: $env_name" >&2; exit 2 ;;
esac

home="${HOME%/}"
base="$home/maranatha-api/$env_name"
app_root="$home/$host"
release="$base/releases/$id"

coproc PAUSER { cat; }
trap 'kill "$PAUSER_PID" 2>/dev/null || true' EXIT
pause() { read -rt "$1" -u "${PAUSER[0]}" || true; }
log() { printf '%(%Y-%m-%d %H:%M:%S)T UTC  %s\n' -1 "$*"; }

[ -x "$release/Maranatha.Api" ] || { log "no Maranatha.Api in $release"; exit 1; }
[ -f "$base/api.env" ] || { log "missing $base/api.env: see deploy/plesk/README.md"; exit 1; }
[ -d "$app_root" ] || { log "missing $app_root: the subdomain must exist in Plesk with Node.js on"; exit 1; }
mkdir -p "$base/run" "$base/data" "$app_root/tmp" "$app_root/public"

previous="$(cat "$base/current" 2>/dev/null || true)"

# The launcher ships with each release. Passenger reloads it on tmp/restart.txt.
cp "$release/deploy/app.js" "$app_root/app.js.new"
mv "$app_root/app.js.new" "$app_root/app.js"

# So does the admin-accounts command.
mkdir -p "$home/maranatha-api/bin"
cp "$release/deploy/maranatha-admin" "$home/maranatha-api/bin/maranatha-admin.new"
chmod 700 "$home/maranatha-api/bin/maranatha-admin.new"
mv "$home/maranatha-api/bin/maranatha-admin.new" "$home/maranatha-api/bin/maranatha-admin"
printf '%s\n' "$env_name" > "$app_root/maranatha-env"

stop_api() {
  local pid
  pid="$(grep -o '"pid":[0-9]*' "$base/run/api.json" 2>/dev/null | grep -o '[0-9]*$' || true)"
  [ -n "$pid" ] || return 0
  kill -TERM "$pid" 2>/dev/null || return 0
  # Up to 30 s to stop cleanly (Kestrel drains, the mail sender finishes its email).
  for ((i = 0; i < 60; i++)); do
    kill -0 "$pid" 2>/dev/null || return 0
    pause 0.5
  done
  log "the API (pid $pid) did not stop in 30 s: killing it"
  kill -KILL "$pid" 2>/dev/null || true
}

switch_to() {
  printf '%s\n' "$1" > "$base/current.new"
  mv "$base/current.new" "$base/current"
  stop_api
  touch "$app_root/tmp/restart.txt"
}

# The first request starts the API (and its migrations), through the launcher. -k: the
# chrooted shell has no CA certificates, and this request never leaves the server. CI checks
# the same URL from outside, certificate verified, after this script succeeds.
healthy() {
  for ((i = 0; i < 40; i++)); do
    if curl -fsSk -o /dev/null -m 20 "https://$host/health"; then
      return 0
    fi
    pause 3
  done
  return 1
}

log "activating $id on $env_name (was: ${previous:-nothing})"
switch_to "$id"

if healthy; then
  log "healthy: $id is live on https://$host"
else
  log "not healthy; the end of the API's log:"
  tail -n 40 "$base/run/api.log" || true
  if [ -n "$previous" ] && [ "$previous" != "$id" ] && [ -d "$base/releases/$previous" ]; then
    log "rolling back to $previous"
    switch_to "$previous"
    if healthy; then log "rolled back to $previous"; else log "$previous is not healthy either"; fi
  fi
  exit 1
fi

# Keep the five newest releases, never the live one or the one before it.
ls -1dt "$base"/releases/*/ | tail -n +6 | while read -r dir; do
  name="${dir%/}"
  name="${name##*/}"
  if [ "$name" != "$id" ] && [ "$name" != "$previous" ]; then
    rm -rf "$dir"
  fi
done
