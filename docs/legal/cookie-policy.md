# Cookie policy

**Effective date:** 11 December 2026 (demonstration version 0.1)

> **In this demonstration** the portal sets no cookies and stores nothing in your browser. Tests prove it: no response
> from the gateway or the API sets a cookie, and a lint rule stops the web app from using browser storage or
> `document.cookie`.

## What cookies are

A cookie is a small file a website stores in your browser, so it can recognise your browser the next time it sends a
request. Some cookies are needed for a site to work at all; others track what you do, for statistics or advertising.

## The cookies the portal uses

When sign-in is added, the portal will set only the two cookies it needs to keep you signed in securely:

| Cookie | What it does | How long it lasts |
|---|---|---|
| `__Host-session` | Keeps you signed in. It holds an encrypted session reference, not your personal information, and your browser's scripts cannot read it | Until you sign out, or after a period without activity |
| `__Host-xsrf` | Protects you from another website making requests in your name (cross-site request forgery) | Until you sign out |

Both are first-party cookies, sent only to the portal itself, only over a secure connection (HTTPS), and never with
requests from other websites. The `__Host-` prefix tells your browser to enforce this.

**Not used:** no analytics, advertising, social media or other third-party cookies, and no tracking pixels. Our
monitoring of how the service performs happens on our servers and does not use cookies.

## Why there is no cookie banner

South Africa has no law specific to cookies. The Protection of Personal Information Act applies to any information a
cookie can link to you, and the accepted practice is to ask for consent before setting cookies that are not strictly
necessary, such as analytics or advertising cookies. The portal uses only strictly necessary cookies, which you cannot
switch off without breaking sign-in, so there is nothing to consent to.

If we ever add a cookie that is not strictly necessary, we will ask for your consent first, with the choice to say no
as easy as the choice to say yes, and update this policy.

## Controlling cookies

You can delete cookies or block them in your browser's settings. If you block the portal's cookies, you will not be
able to sign in.

## More information

How we handle your personal information is explained in our [privacy notice](privacy-notice.md). For questions about
this policy, contact our Information Officer at privacy@dispute-portal.example.
