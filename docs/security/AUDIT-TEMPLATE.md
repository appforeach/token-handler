# Security audit worksheet

Copy this file for each release or review. Replace the bracketed fields, keep the control IDs stable and add rows for project-specific risks. Store the completed copy and supporting evidence where only the review team can access them.

## 1. Agree on scope

| Field | Record for this review |
| --- | --- |
| Target | [Project, commit, artifact digest, environment, review date] |
| Decision | [What is being approved, by whom and by when?] |
| People | [Reviewer, engineering owner, operations owner, risk approver] |
| Scope | [Components, data, third parties, entry points and release pipeline] |
| Limits | [Excluded systems, reasons, evidence still needed and who can supply it] |
| Test conditions | [Authorized environment, synthetic accounts, data reset and stop conditions] |
| Requirements | [Organizational policy, contractual obligations, standard and version, applicable requirement IDs] |
| Evidence | [Restricted location, allowed readers, retention and deletion date] |

For web applications, select applicable requirements from [OWASP ASVS 5.0.0](https://asvs.owasp.org/). Map each selected requirement to a check below. A subset review only supports conclusions about that subset.

## 2. Map what must stay true

Start with the three flows whose failure would cause the most harm. Include one background or administrative flow where applicable. Trace each across processes, networks, identities and persistent stores. Include backups, telemetry and deletion.

| Flow ID | Actor → entry → destination | Sensitive data | Who enforces access? | Required outcome on success and failure | Owner |
| --- | --- | --- | --- | --- | --- |
| F1 | [Actor → service → store] | [Data] | [Policy and component] | [Allowed effect, denied effect, cleanup] | [Name] |

Write an access matrix for each protected operation. Include anonymous users, a resource owner, a different user or tenant, and service identities where applicable. Specify the permitted side effects as well as the response.

| Flow / operation | Actor and resource relationship | Expected result | Prohibited side effect | Evidence ID |
| --- | --- | --- | --- | --- |
| [F1 / read] | [Different tenant] | [Denied by policy] | [No data returned or changed] | [E1] |

## 3. Verify controls

Translate each applicable row into a check with a responsible person, an observable pass condition and an evidence source. Review effective settings alongside code. Use existing automated tests and synthetic fixtures for allowed, denied and dependency-failure cases. Prioritize checks protecting access, sensitive data and release integrity.

| ID | Review question | Evidence to collect |
| --- | --- | --- |
| C1 | Which identities can authenticate, how are credentials renewed, and when does access end? | Identity policy, session lifetime and logout or revocation test results |
| C2 | Does each service enforce the access matrix for every operation, object and tenant? | Policy bindings, allow and deny assertions including side effects |
| C3 | How are untrusted inputs, browser requests and outbound destinations constrained? | Validation rules, safe rendering, request-origin policy and destination controls |
| C4 | Which services can read, change or export sensitive data and keys? When are copies removed? | Access grants, transport and storage protection, key rotation and retention evidence |
| C5 | Do retries, concurrent changes, outages and recovery preserve access and data rules? | Bounded timeout, duplicate operation, restore and cleanup test results |
| C6 | Are production settings, service identities and network paths limited to their intended use? | Redacted deployment configuration, environment differences and access review |
| C7 | Can maintainers account for dependencies, build inputs, secrets and published artifacts? | Inventory with versions and digests, advisory dispositions, CI permissions and artifact provenance |
| C8 | Can operators detect and contain incidents while protecting sensitive information? | Sanitized events, alert delivery, access and retention settings, incident exercise record |

Add relevant checks for domain rules such as payment limits, file handling, approval separation or data deletion. Record the expected result **before** checking the actual result.

| Check / flow / requirement | Priority and owner | Procedure and pass condition | Actual result | Evidence ID | Status / finding ID |
| --- | --- | --- | --- | --- | --- |
| [C2.1 / F1 / policy] | [Required / name] | [Run named test. Other tenant receives no data.] | [Observation] | [E1] | Pending |

Use **Pass** for a demonstrated result, **Fail** for an observed mismatch, **Blocked** for unavailable evidence, **Pending** for work yet to start and **N/A** for an exclusion with an approved reason. Split a row if its checks have different outcomes. Keep failures visible even when someone accepts the risk.

| Evidence ID | Date, reviewer, target revision and environment | Source, command or test, tool version | Sanitized result and restricted link |
| --- | --- | --- | --- |
| [E1] | [Details] | [How to reproduce the check] | [Observation and location] |

Remove credentials, session identifiers, personal data and private keys from review material. Check screenshots, traces, URLs, crash dumps and build artifacts before sharing. Record presence, counts or policy settings where raw values are unnecessary.

## 4. Triage and retest

Assess impact and likelihood separately. Document affected users, data, duration, prerequisites, exposure and existing safeguards. Keep external advisory severity separate from project risk. Use the organization's rating policy or agree on these defaults before starting.

| Impact if the control fails | Likely in normal use | Plausible under specific conditions | Unlikely with verified safeguards |
| --- | --- | --- | --- |
| Severe, such as broad unauthorized access or sustained outage | Critical | High | Medium |
| Material but contained, such as a limited disclosure | High | Medium | Low |
| Minor and readily reversible | Medium | Low | Low |

When evidence is missing, record **Unrated** with a decision owner and due date. Never assume low likelihood from missing evidence.

### Finding [ID] — [short description]

- **Scope and evidence** — [Check IDs, target, expected outcome, observation and evidence IDs]
- **Risk** — [Affected parties, impact, likelihood, safeguards, rating and confidence]
- **Action** — [Containment if needed, fix, named owner, deadline and ticket]
- **Verification** — [Regression check, expected outcome, fixed revision, independent reviewer, result and date]
- **Disposition** — [Open, fixed pending retest, verified closed or accepted with rationale, approver, compensating controls and expiry]

## 5. Make the decision

Suggested release rule for the team to approve or adapt before review

- **Hold** when a required check is pending or blocked, a material issue remains unrated, or a Critical or High finding remains open. Require documented risk approval for any exception allowed by policy.
- **Approve with conditions** when all remaining risks have an owner, deadline, compensating controls and dated approval. Reopen expired exceptions.
- **Approve** when all required checks pass or have justified exclusions and no unresolved risks remain.

| Decision record | Complete at closeout |
| --- | --- |
| Coverage | [Pass / fail / blocked / pending / N/A counts, scope gaps and residual risk] |
| Decision | [Hold / approve with conditions / approve, rationale, approver and date] |
| Follow-up | [Finding IDs, owners, due dates, retest evidence and next review date] |

Rerun affected checks after changes to identity, data flows, permissions, dependencies or infrastructure. Add regression tests for confirmed failures. At the next review, recheck open exceptions and refresh evidence for the exact artifact under review.
