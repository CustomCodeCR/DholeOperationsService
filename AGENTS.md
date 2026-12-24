# Dhole — Mandatory Instructions for Codex and Contributors

These rules apply to DholeWeb, DholeApiGateway, all Dhole microservices and every future component.

1. **SemVer:** Every change included in a release must bump global and component versions (`MAJOR.MINOR.PATCH`). Never decrease or reset versions. Synchronize `version.json`, native metadata (`package.json`, lockfile, `Directory.Build.targets` or equivalent), and `CHANGELOG.md`.
2. **Git policy:** Never develop directly on `develop` or `master`. Create intermediate branches per repository, accumulate one coordinated batch, integrate first into `develop` and validate staging, then promote the same release to `master`. Do not modify `main` without explicit permission.
3. **Production safety:** Do not deploy production without explicit authorization. Audit deployment triggers before any `master` merge.
4. **Realtime:** Current and future Dhole services must participate in the SignalR/Redis Streams architecture with durable Outbox/Inbox, idempotency, reconnect reconciliation and REST compatibility.
5. **Verification:** Run build, tests and CI version gates. Check the central release manifest; record previous/new versions, commits, PRs, staging evidence and rollback plan.
6. **Required checks:** Configure `Dhole semantic version gate` as a required status check in GitHub branch protection for `develop` and `master`. A workflow alone does not enforce branch protection.

A documentation-only repository is exempt from executable assembly metadata, not from release tracking.

## Operations: operational edit standard

Edit simple fields inline in the stage timeline. Use existing DhModal only for complex child collections; Apply changes updates a shared temporary draft, never writes to the backend. The stage has one Save changes and one Cancel; persist the parent and children together with version checks, transaction, audit and Outbox. Origin and Documentation alone may write cargo with stage authorization; Transit and Destination are read-only. Independent status, notes, checklist and file actions retain their own workflows.

## Operations: mandatory cross-stage parity

Origin, Transit, Documentation and each Destination/HUB instance are configured instances of one shared operational workspace, not independent UI implementations. Use the same Operations-scoped DH layout, numbered timeline, cards, editing and save patterns, documents, private stage/team log, status feedback and realtime behavior. Respect the actual owner's effective resource ACL on every read and write (including direct API access); show only corresponding authorized tabs, and expose only allowlisted logistical facts in the consolidated summary, never private notes or evidence. Multiple HUBs retain separate stage identities. Do not expand privileges, duplicate persistence, delete history or reintroduce retired checklist activities as handoff prerequisites. Preserve progressive save, legitimate workflow events and Pricing isolation.
