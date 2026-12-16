#!/usr/bin/env bash
# Signs in through the gateway the way a browser does, and proves the backend-for-frontend works end to end:
#   - signing in goes to the identity provider and comes back with a session cookie, and no token reaches the browser;
#   - a signed-in client reaches their own data, and the staff area refuses them;
#   - a signed-in supervisor reaches the staff area, and a client route gives them nothing;
#   - a change without the app's own header is refused, and one with it is allowed through;
#   - signing out needs the session's own id, and afterwards the session is gone.
#
# Usage: scripts/sign-in-smoke.sh            (needs the sign-in stack: make up-signin)
# Reads DEMO_USER_PASSWORD from the environment or .env. Needs curl and jq.
set -euo pipefail

base="${BASE_URL:-http://localhost:8080}"
root="$(cd "$(dirname "$0")/.." && pwd)"
if [ -z "${DEMO_USER_PASSWORD:-}" ] && [ -f "$root/.env" ]; then
  DEMO_USER_PASSWORD="$(grep '^DEMO_USER_PASSWORD=' "$root/.env" | cut -d= -f2-)"
fi
: "${DEMO_USER_PASSWORD:?Set DEMO_USER_PASSWORD, or run make up-signin, which writes it to .env}"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

fail() { echo "FAILED: $*" >&2; exit 1; }

# Signs in as a user and keeps the cookies in a jar named after them.
sign_in() {
  local user="$1" jar="$work/$1.cookies" page action landed
  page="$(curl --silent --show-error --fail --location --cookie-jar "$jar" --cookie "$jar" "$base/auth/login?returnUrl=%2F")"
  action="$(grep -o 'action="[^"]*"' <<<"$page" | head -n 1 | sed -e 's/^action="//' -e 's/"$//' -e 's/&amp;/\&/g')"
  [ -n "$action" ] || fail "the identity provider's sign-in form was not found"
  landed="$(curl --silent --show-error --fail --location --cookie-jar "$jar" --cookie "$jar" --output /dev/null \
    --write-out '%{url_effective}' --data-urlencode "username=$user" --data-urlencode "password=$DEMO_USER_PASSWORD" "$action")"
  [ "$landed" = "$base/" ] || fail "$user ended up at $landed instead of the app"
  grep -q '__Host-dispute-portal-session' "$jar" || fail "no session cookie for $user"
  echo "Signed in as $user."
}

status() { curl --silent --output /dev/null --write-out '%{http_code}' "$@"; }

sign_in thandiwe
client="$work/thandiwe.cookies"
curl --silent --fail --cookie "$client" "$base/auth/me" | jq -e '.signedIn and .kind == "client" and .firstName == "Thandiwe"' > /dev/null \
  || fail "the app was not told Thandiwe is signed in"
curl --silent --fail --cookie "$client" "$base/auth/me" | jq -e 'has("accessToken") or has("idToken") | not' > /dev/null \
  || fail "a token reached the browser"
curl --silent --fail --cookie "$client" "$base/api/v1/me" | jq -e '.firstName == "Thandiwe"' > /dev/null \
  || fail "Thandiwe could not see her own profile"
[ "$(status --cookie "$client" "$base/api/v1/staff/work")" = 401 ] || fail "a client reached the staff area"
echo "A client sees her own data and not the staff area."

# The app's header decides whether a change is allowed through; the body here is deliberately incomplete.
[ "$(status --cookie "$client" -X POST -H 'Content-Type: application/json' --data '{}' "$base/api/v1/disputes")" = 403 ] \
  || fail "a change without the app's header was not refused"
[ "$(status --cookie "$client" -X POST -H 'Content-Type: application/json' -H 'X-Requested-With: dispute-portal' --data '{}' "$base/api/v1/disputes")" != 403 ] \
  || fail "a change with the app's header was refused"
echo "A change needs the app's own header."

sign_in johan
staff="$work/johan.cookies"
curl --silent --fail --cookie "$staff" "$base/api/v1/staff/me" | jq -e '.firstName == "Johan" and .role == "Supervisor"' > /dev/null \
  || fail "Johan was not signed in as a supervisor"
[ "$(status --cookie "$staff" "$base/api/v1/transactions")" = 401 ] || fail "staff reached a client route as a client"
echo "A supervisor reaches the staff area with his role, and no client's data."

# Signing out: refused without this session's id, then the real link ends the session here and at the provider.
[ "$(status --cookie "$client" "$base/auth/logout?session=not-this-one")" = 400 ] || fail "sign-out worked without the session's id"
sign_out="$(curl --silent --fail --cookie "$client" "$base/auth/me" | jq -r '.signOutUrl')"
# The identity provider must be told which session to end, or it asks the person to confirm and keeps its session.
to_provider="$(curl --silent --show-error --cookie-jar "$client" --cookie "$client" --output /dev/null --write-out '%{redirect_url}' "$base$sign_out")"
if ! grep -q 'id_token_hint=' <<<"$to_provider" || ! grep -q 'client_id=' <<<"$to_provider"; then
  fail "signing out did not tell the identity provider which session to end: $to_provider"
fi
curl --silent --show-error --fail --location --cookie-jar "$client" --cookie "$client" --output /dev/null "$to_provider"
curl --silent --fail --cookie "$client" "$base/auth/me" | jq -e '.signedIn == false' > /dev/null || fail "still signed in after signing out"
echo "Signing out needs the session's own id, and ends the session."

echo "Sign-in works end to end."
