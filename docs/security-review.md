# SafeVault security review

The course starter contained a username/email form, a sample table and two empty tests. It left the server query and the browser's results view to the implementation. The new app carries forward the earlier authentication lab's Identity, JWT, roles and ownership model and adds persistent records with testable database and browser boundaries.

## Vulnerabilities, fixes, and AI assistance

In SafeVault, I found a privacy bug on shared browser tabs. If one user signed out while a search was still loading, their records could appear after another user signed in. I fixed this by clearing private data on sign-out and making the browser ignore responses from an earlier session. I also fixed a registration bug so that submitting an unexpected `role` field returns `400 Bad Request` and creates no account.

During review, I identified two potential vulnerabilities. I addressed SQL injection by passing search values as SQLite parameters and prevented stored cross-site scripting (XSS) in the results view by rendering user-entered memos as plain text.

I used **OpenAI Codex** to draft fixes and regression tests. A failing API test guided the registration fix. A browser test verified the privacy fix by delaying the first user’s response until the second user had signed in. All 26 NUnit tests and three browser scenarios passed. [Verification record](verification.md)

## Findings and fixes

| Finding | Implementation decision | Verification |
| --- | --- | --- |
| Browser form rules alone let malformed data reach the handler. | Validate username, email, password length, record sizes and amount on the server. Reject invalid identifiers. Preserve valid text exactly, including punctuation in passphrases and memos. | Invalid registration and field-boundary cases return the expected results. An out-of-range amount creates no record. |
| Searching a user-supplied reference introduces a SQL-injection risk if it enters the command text. | Bind the reference and authenticated owner as separate SQLite parameters in a fixed query. Use equality for exact search. Identity handles account lookups and password verification. | The test observes the actual database command and its parameters. Two accounts use the same punctuated reference. Only the caller's row returns, and a standalone percent sign matches no rows. |
| Rendering a stored memo as HTML would allow content to change the page. | Write untrusted fields through DOM `textContent`. Serve JSON from the API. The page also sets a Content Security Policy permitting scripts only from its own origin. | Chromium registered an account, saved and searched a memo containing harmless markup, then checked the displayed entry was exactly one text node. |
| A request carrying an unexpected `role` field initially produced HTTP 500 during development. | Keep the registration contract closed, map binding failures to HTTP 400 and assign the default role on the server. | A regression test sends the extra field and confirms both the 400 response and that the account does not exist. |
| An in-flight list response could update a shared tab after the next person signed in. | Clear private UI state on sign-out and discard replies from a previous session or a superseded list request. | The browser test holds a genuine response for Alice, signs in Bob, releases the response, and checks that Bob's list remains empty. |
| A valid login or an Admin role alone does not identify the owner of a particular record. | Include the authenticated subject in every record query. Restrict the admin endpoint with a server-side policy. | Tests verify 401 for a guest, 403 for a regular user and 200 for an admin on the dashboard. Another user's record returns 404 for both a regular user and an admin. |
| A reusable refresh token or a still-active JWT after sign-out would extend access. | Rotate refresh grants in a transaction. Validate the JWT's signature, issuer, audience, lifetime and active session. Delete the session grant on sign-out. | Tests cover four ticket-validation failures, refresh reuse, two simultaneous refreshes and immediate rejection after logout. |

The SQL and HTML risks above were identified at design and review time. The HTTP 500 and the stale browser response were implementation issues addressed during this build. No customer or production system was used.

## What the demo protects

The API enforces HTTPS, suppresses response caching and logs login outcomes and denied routes using the route name, status and trace ID. Application audit messages omit raw passwords, tokens and financial content. These logs support local diagnosis. Production retention, alerting and per-organization audit requirements are separate design decisions.

The app's local operator controls account elevation. Access JWTs carry role membership as of issuance. Database-backed session and security-stamp checks revoke a session on sign-out or a stamp change. A future role-removal workflow should revoke the affected sessions or update the security stamp when privileges change.

The default local data directory holds both the SQLite file and the record-protection key ring. Restrict access to the service account and protect any backup containing both. Losing the key ring makes the encrypted amounts and memos unreadable. ASP.NET Core User Secrets supplies the development JWT signing key. Use synthetic data in this exercise.

## AI contribution record

OpenAI Codex drafted the field validators, bound lookup, Identity and role integration, browser renderer, and NUnit and Playwright tests. During debugging it used a failing test to correct the malformed-registration response and added a shared-tab regression check while reviewing asynchronous rendering. The linked verification record reports the runs performed.

The course rubric names Microsoft Copilot in three five-point criteria. This project follows a vendor-agnostic workflow and credits Codex for the work above. The reviewer determines whether that satisfies the course’s tool-specific wording.

## References

- [OWASP SQL Injection Prevention Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/SQL_Injection_Prevention_Cheat_Sheet.html)
- [ASP.NET Core guidance on preventing cross-site scripting](https://learn.microsoft.com/en-us/aspnet/core/security/cross-site-scripting)
- [ASP.NET Core Identity configuration](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity-configuration)
- [Configure JWT bearer authentication in ASP.NET Core](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-jwt-bearer-authentication)
