# Token Handler security audit plan

Use this plan to decide whether a specific build of AppForeach.TokenHandler and its host are ready to release. Start a private copy of the [audit worksheet](AUDIT-TEMPLATE.md), record the candidate commit and deployment, then copy the checks below into the results table. For another project, take the worksheet and replace this plan's flows, tests and acceptance criteria.

## Starting evidence

On 2026-12-27 at commit `1ada494`, the local Release run of `dotnet test tests/AppForeach.TokenHandler.Tests -c Release --no-restore` passed **380 of 380 tests** with zero skipped. It used SDK 11.0.100, targeted .NET 10 and reused local restore data. This establishes a library test baseline only. A fresh dependency review, browser run, container review and production configuration review are pending. No release decision has been made.

**First follow-up · DEP-01 (C7)** — The build emitted NU1903 for `Microsoft.Bcl.Cryptography` 10.0.2 in both the library and unit test project. The library's restored graph lists `Microsoft.IdentityModel.Tokens` 8.25.0 as a parent. [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) rates the advisory High and lists 10.0.16 as the patched 10.x package version. Deployed exposure is **unrated**.

Assign the dependency owner before the release review. Reproduce with a fresh restore, check the resolved package graph and the runtime in the shipped host or container separately, and record which artifacts are affected. If applicable, update to supported patched versions through central package management and the host build. Close after a clean advisory recheck and passing regression tests, or document evidence that the shipped artifact is unaffected. An installed SDK version alone cannot resolve this question.

## Run order

| When | Lead | Deliverable |
| --- | --- | --- |
| 1. Before testing | Release owner | Name the reviewer and risk approver. Identify package, consuming host, image digests, realm, Redis deployment and environment. Agree on lifetimes, allowed origins, roles and release criteria. |
| 2. First review session | Maintainer | Triage DEP-01, record fresh build and test results, then review identity and access checks against the flows below. |
| 3. Second review session | Host and platform owners | Run the isolated browser suite. Compare effective production settings with the sample. Supply sanitized evidence for storage, networking, credentials, CI and monitoring. |
| 4. Before release | Independent reviewer and risk approver | Retest fixes on the candidate build. Count outstanding checks, record exceptions and sign the decision in the worksheet. |

For a library-only release, document host obligations and exclude deployment claims explicitly. For a deployed BFF, missing host evidence blocks the relevant checks. Treat all applicable checks below as required by default. The **C** numbers map to the worksheet.

## Trust boundaries and access decisions

| Flow | Data crossing the boundary | Required decision |
| --- | --- | --- |
| F1 · Browser → nginx `/gateway` → Poc.Yarp → Keycloak | Login request, callback, session cookie, logout redirect | Only approved redirects and challenge parameters. Browser application code receives no access or refresh token. Account for the OIDC logout hint separately. |
| F2 · Poc.Yarp → Poc.Api → Poc.InternalApi | Server-selected bearer token | The BFF requires a cookie session. Each API independently validates the bearer and its own audience. |
| F3 · BFF and refresh scheduler → Redis and Keycloak | Ticket, token response, index, locks, key ring and refresh requests | Only authorized services access each record. Expiry and logout remain effective across replicas. |
| F4 · Poc.BackgroundWorker → Keycloak → Poc.Api | Client credentials and service access token | The service identity has only its approved scopes and audience. This client is separate from the session refresh scheduler. |
| F5 · Source and CI → images, packages and diagnostics | Build inputs, credentials, test artifacts and logs | Only approved inputs ship. Operational evidence does not expose credentials or unrestricted personal data. |

## Verification checklist

Each row describes a target to verify. Existing tests supply part of the evidence. Record the observed outcome and any missing evidence for each target separately. Paths under the library are relative to [src/AppForeach.TokenHandler](../../src/AppForeach.TokenHandler/).

### Identity, browser and API access

| ID / flow | Review and evidence | Pass condition |
| --- | --- | --- |
| C1.1 / F1 | Compare `Authentication/Extensions/AuthenticationRegistrationExtensions.cs`, host OIDC options and effective Keycloak client settings. Review `TokenHandlerOpenIdConnectEventsTests` and the [OAuth security guidance](https://www.rfc-editor.org/rfc/rfc9700.html#section-2.1). | Code flow uses PKCE S256, state/correlation and nonce validation. Callback URIs match the intended gateway. A failed callback establishes no authenticated browser session. |
| C3.1 / F1 | Review `LoginEndpointTests`, `RedirectUriValidatorTests`, host allowlists and sign-out settings. | Local or approved return destinations only. Invalid or repeated return values fall back to `/`. Reserved OIDC fields cannot be overridden. Failure and post-logout destinations come from trusted configuration. |
| C1.2 / F1 | Record cookie attributes and browser storage assertions from `Login_ReturnsToFrontendWithSession`. Review the logout redirect and log redaction together. | The session cookie is opaque, Secure, HttpOnly and scoped to the intended host, path, SameSite policy and lifetime. Tokens stay out of app storage. Any `id_token_hint` goes only to the approved end-session endpoint and is redacted from diagnostics. |
| C3.2 / F1 | Review `samples/Poc.Yarp/Program.cs`, nginx, frontend logout and every cookie-authenticated write. Record the [CSRF control](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html) and its test result per operation. | Only approved origins receive credentialed CORS access. Cross-site requests without the required protection cannot change state. POST-only routing alone does not demonstrate CSRF protection. |
| C2.1 / F1–F2 | Review `TokenHandlerPipelineTests`, `SessionTokenMiddlewareTests`, endpoint mappings and YARP transforms. Confirm outbound header names with a synthetic downstream handler. | Login and POST logout are anonymous. Unsupported methods other than OPTIONS return 405 on handler paths. Missing sessions yield 401 on protected routes without proxying. Only the server-selected bearer reaches the intended API. The BFF cookie stays at the gateway. |
| C2.2 / F2 | Compare both API `Program.cs` files, controller policies, `InternalDataProxyController` and realm audience mappings. Record allow and deny outcomes per API. | Each API validates signature, issuer, lifetime and its own audience (`api` or `internalapi`). Authorization matches the operation. Only the configured internal destination receives the forwarded bearer. |
| C2.3 / F1–F2 | Compare `UserInfoEndpointTests`, `UserInfoEndpoint` and the host's authorization policies. Document how quickly a role change must take effect. | Userinfo returns only approved profile fields with `no-store`. The latest ID token supplies profile roles. Login-time cookie claims meet the host's required permission revocation interval or the host revalidates them. |
| C2.4 / F4 | Compare `samples/Poc.BackgroundWorker/Services`, service-account grants and token cache settings with the operation matrix. | The worker uses its own credentials. Cache entries respect audience, scopes and lifetime. Service permissions are independently justified. |

### Session integrity and recovery

| ID / flow | Review and evidence | Pass condition |
| --- | --- | --- |
| C4.1 / F3 | Compare `SessionStoreTests`, `DataProtectionRedisTests`, `TokenStorageService` and `CacheService` with Redis grants, transport, backups and [key protection settings](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0#protect-keys-configuration-api-protectkeyswith). | Protected tickets are session-bound. Replicas share the intended key ring and unrelated environments cannot access it. Record protection at rest for keys, backups and JSON token records separately. Ticket protection alone covers none of those three. |
| C1.3 / F3 | Compare cookie lifetime, cache TTLs, refresh window, polling interval and absolute expiration across BFF and worker. Review `SharedSessionStorageTests` and `BackgroundTokenRefreshTests`. | The configured lifetime meets policy. Rotation preserves a fixed deadline when enabled. When disabled, document the resulting session duration and stale-record cleanup. The scheduler renews eligible sessions within the approved window. |
| C5.1 / F3 | Review `SharedSessionStorageTests`, `SessionLockServiceTests`, `BackgroundTokenRefreshServiceTests` and synthetic outage tests. | A busy session is skipped by the worker. Concurrent refresh cannot restore a removed session. Missing records or storage failures grant no protected access. Recovery clears stale index entries. |
| C5.2 / F1–F3 | Review `LogoutEndpointTests`, `SessionLifecycle` and browser logout, missing-record and restart results. Distinguish local logout from provider revocation. | Logout removes the local cookie, ticket, token and index entry. The previous cookie no longer grants access. Revocation timeouts are bounded and observable. Restart preserves only valid sessions. |

### Deployment and operations

| ID / flow | Review and evidence | Pass condition |
| --- | --- | --- |
| C6.1 / F1–F4 | Compare `docker-compose.yml`, `.keycloak/realms/poc-realm.json`, nginx, host settings and effective deployment policy. Both sample API programs set `RequireHttpsMetadata = false`. YARP gates its setting by environment. | Production uses trusted HTTPS metadata, approved TLS termination, explicit proxy trust and restricted service networks. TimeMachine, development certificates, permissive development CORS, seeded accounts and diagnostic pages are excluded. Check the deployed realm independently of the import file. |
| C7.1 / F5 | Review DEP-01, `Directory.Packages.props`, frontend lockfile, Dockerfiles, resolved images and workflow inputs. Record dependency, image and secret review reports. | Shipped versions and digests are traceable. Advisory dispositions have owners. Development keys and credentials stay out of release artifacts. CI permissions, publishing approvals and secret access are limited to the intended jobs. |
| C8.1 / F1–F5 | Review [logging fields](../../README.md#token-handler-logging), including personal data in event 1000 and session IDs in lifecycle events. Check gateway, HTTP client, API, browser traces and CI artifacts against [logging guidance](https://cheatsheetseries.owasp.org/cheatsheets/Logging_Cheat_Sheet.html#data-to-exclude). | No raw credentials, cookies, tokens or session identifiers reach retained diagnostics. Personal fields have an approved purpose, access policy and retention period. A simulated refresh failure reaches the responsible operator. |
| C8.2 / F3–F5 | Walk through session invalidation, client-secret rotation and recovery from a Redis restore with the on-call owner using synthetic records. | Owners can invalidate affected sessions, rotate credentials and verify recovery without reactivating revoked access. Record elapsed time against the agreed recovery target. |

## Collect repeatable evidence

Run from the repository root in a clean checkout using approved package feeds. Record command exit codes, test counts, skipped cases and advisory timestamps. The [NuGet report](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-list) includes transitive dependencies. [npm audit](https://docs.npmjs.com/cli/v11/commands/npm-audit/) sends dependency metadata to the configured registry.

```powershell
git rev-parse HEAD
git status --short
dotnet --version
dotnet restore AppForeach.TokenHandler.slnx
dotnet build AppForeach.TokenHandler.slnx -c Release --no-restore
dotnet test tests/AppForeach.TokenHandler.Tests -c Release --no-build
dotnet package list --project AppForeach.TokenHandler.slnx --include-transitive --vulnerable --format json
npm --prefix samples/poc-frontend audit --json
```

If restore or build fails, stop before interpreting subsequent test results. A feed error leaves dependency coverage blocked. Record frontend and backend results separately.

Follow the [E2E guide](../E2E-TESTING.md) on an isolated Docker host with the required ports free. The fixture creates its own Compose project and removes its volumes. Keep only sanitized results. [CI](../../.github/workflows/ci.yml) excludes E2E and the [browser workflow](../../.github/workflows/e2e.yml) runs after merge to master. Match browser evidence to the release revision or run it separately before approval.

**Closeout** — Apply the worksheet's decision rule. Link each failed check to a finding, owner and retest. Repeat the affected rows when host configuration, realm rules, Redis sharing, dependencies or routes change. For unchanged releases, review outstanding advisories and expiring exceptions monthly as a suggested starting cadence.
