# ADR-0025: Sign-in through the gateway as a backend for frontend

- **Status:** Accepted
- **Date:** 2026-12-16
- **Deciders:** John-Sebastian Mphuthi

## Context

Until now the gateway signed everyone in as fictional people (ADR-0017, ADR-0023). A real deployment needs clients and
staff to sign in with the bank's identity provider, and the API must keep trusting the same identity headers it
already uses, so nothing behind the gateway changes.

Tokens in a browser are the main risk in single-page apps: any script injected into the page can read a token kept
in JavaScript and use it elsewhere, and refresh tokens make that last. OWASP and the IETF's browser-based apps guidance
recommend keeping tokens on the server.

## Decision

1. **The gateway is a backend for frontend.** It runs the OpenID Connect authorization code flow with PKCE as a
   confidential client, and keeps the result in an encrypted session cookie. No access or refresh token is kept at
   all; the ID token is kept, encrypted in the cookie, only as the hint the identity provider needs to end its own
   session on sign-out.
2. **The session cookie** is `__Host-` (this host only, path `/`, HTTPS only), `HttpOnly`, `SameSite=Lax`, and ends
   after 15 minutes without use. Lax, not Strict, because the first page after signing in arrives through the
   identity provider's redirect.
3. **Cross-site request forgery** is stopped by a header the app sends with every change (`X-Requested-With:
   dispute-portal`). A page on another site can send the cookie but cannot add a custom header without a CORS
   preflight, which the gateway never allows. Sign-out is a link carrying the session's own random id, so another site
   cannot sign anyone out.
4. **Identity headers come from the ID token's claims**: `customer_id` for a client, `staff_id` and `staff_role` for
   staff, `given_name` for the name. A claim that is not a valid id or a known role signs nobody in. The identity
   provider is the source of truth for who is staff and what their role is.
5. **Sign-in and the demo identity are exclusive.** The gateway refuses to start with both; the Helm chart refuses to
   render with both, and refuses a production configuration without sign-in, without HTTPS to the identity provider,
   or with several gateway pods and no shared key store for sessions.
6. **Locally**, `make up-signin` adds Keycloak with a realm of fictional people and restarts the gateway with
   sign-in. The demo image keeps the demo identity, so it still runs with one command and no setup.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| Backend for frontend in the gateway (chosen) | No token in the browser; the API is unchanged; one place for session rules | The gateway holds session state (in the cookie) and needs shared keys across pods |
| Tokens in the browser (PKCE public client) with the API validating JWTs | Stateless gateway | Tokens readable by any injected script; refresh tokens in the browser; every service validates tokens |
| Session state in a server-side store keyed by a cookie | Sessions can be listed and revoked centrally | A store to run and fail over; the cookie already carries little (claims, no tokens) |
| `form_post` response mode | The code does not appear in the address bar | Needs `SameSite=None` cookies for the callback; with PKCE and a confidential client, a code in the address is useless to anyone else |

## Consequences

- The ID token's claims must include `customer_id`, or `staff_id` and `staff_role`. The bank's identity team maps
  them from its directory; Keycloak's realm here shows the mappers.
- Session cookies are encrypted with data protection keys. One gateway keeps them in memory (compose), so sessions
  end when it restarts. Several gateways must share them: today a ReadWriteMany volume (EFS on EKS) that the cluster
  provides and the chart mounts; Valkey is the planned store when it joins the platform.
- Sign-out ends the session at the identity provider too, by passing the stored ID token as the hint.

## How it is proven

- `SignInTests` (gateway): the code flow with PKCE and only local return addresses; the cookie's flags; a signed-in
  client and staff member each reach the API as themselves whatever the browser sends; an unknown role signs nobody
  in; a change without the app's header is refused; sign-out needs the session's own id; sign-in and the demo
  identity cannot be on together.
- `scripts/sign-in-smoke.sh`, in CI against the real stack and Keycloak: signs in as a client and a supervisor the way
  a browser does, checks what each can reach, that no token reaches the browser, the CSRF header, and that sign-out
  sends the identity provider the hint to end its session.
- The chart's refusals in CI, and the Terraform test of the chart values.
- Removing the CSRF check, the sign-out session check, and storing the ID token, one at a time, each made a test fail.
