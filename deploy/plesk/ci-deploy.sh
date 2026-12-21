#!/bin/bash
# Sends a release to the Plesk server from GitHub Actions (deploy/plesk/README.md).
#
#   ci-deploy.sh <prod|stage> <release-id> <tarball>
#
# PLESK_DEPLOY_KEY is the deploy key's private half (an environment secret). The server's
# authorized_keys pins that key to ssh-deploy, which accepts only upload and activate.
set -euo pipefail

env_name="$1"
id="$2"
tarball="$3"
here="$(cd "$(dirname "$0")" && pwd)"

: "${PLESK_DEPLOY_KEY:?the PLESK_DEPLOY_KEY secret is not set for this environment}"
mkdir -p ~/.ssh
chmod 700 ~/.ssh
printf '%s\n' "$PLESK_DEPLOY_KEY" > ~/.ssh/plesk_deploy
chmod 600 ~/.ssh/plesk_deploy

ssh_plesk() {
  ssh -i ~/.ssh/plesk_deploy -o IdentitiesOnly=yes -o BatchMode=yes \
    -o StrictHostKeyChecking=yes -o UserKnownHostsFile="$here/known_hosts" \
    -o ConnectTimeout=20 -p 65432 auqyygqq@plesk.adventist.ro "$@"
}

case "$env_name" in
  prod) host=api.maranathatm.ro ;;
  stage) host=api-stage.maranathatm.ro ;;
esac

ssh_plesk upload "$env_name" "$id" < "$tarball"
ssh_plesk activate "$env_name" "$id"

# From outside, certificate verified: what a visitor gets.
curl -fsS -m 30 "https://$host/health"
echo
