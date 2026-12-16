#!/usr/bin/env bash
# Starts the demo in a GitHub Codespace. It runs the image the Images workflow built, scanned and signed, so nothing is
# built here and the portal is up in under a minute. If that image can't be pulled (the package is private, or the
# registry is down), it builds the same image from this checkout instead, which takes a few minutes.
set -euo pipefail

image=ghcr.io/johnnybooks-star/dispute-portal-demo:latest

if ! docker pull --quiet "$image"; then
  echo "Could not pull $image; building it here instead." >&2
  docker build --tag "$image" .
fi

docker rm --force dispute-portal-demo > /dev/null 2>&1 || true

# A Codespace's address is not localhost, so the demo's host check must also accept GitHub's forwarding domain.
docker run --detach --name dispute-portal-demo \
  --publish 8080:8080 \
  --env 'AllowedHosts=localhost;127.0.0.1;*.app.github.dev' \
  "$image"

echo "The Dispute Portal demo is starting on port 8080 (fictional data, not a Capitec product)."
