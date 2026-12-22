# Consumer contract review — preparation only

Audited selected develop files at these observed immutable revisions. Search-index queries for raw column names returned no results and a rate-limit error; this does not prove absence of direct SQL consumers.

- DholeStorageService: `50e782a0f23fac5d55c34e6b98873d9da0558dcf`
- DholeApiGateway: `b53286afbf8b4ee47c2ef03f624b5d34bc6aad80`
- DholeAnalyticsService: `835182ba9108fb2e035273fc44922a774d8477ec`
- DholeSystem: `08e631ddb6f784ba53820653da581813021bcbab`
- DholeAuthService: `2bc798867ceb9b45dcca75a0ba0518068a8d274a`
- DholeWeb: `43cc8e5ba85567fbbbbf7d7562680c244b43de9e`
- DholePricingService: `1532a970e15b85c654e9ac5a3f1dc29bfbc7b06f`
- DholeReportsService: `68394e3fb5dc10291f19d527eea4ebdcf3768747`
- DholeConfigService: `ec579c414f5bf1e937be2decede46e2a492db421`
- DholeCRMService: `4889c50c13dfa44147b50899c91d199769bcab74`

- Web operationsApi.ts and consolidationItineraryApi.ts call HTTP APIs with versioned DTOs; operationsQuoteApi.ts calls Pricing. Keep routes, JSON field casing, UUIDs, ACL, versions, realtime messages and optimistic concurrency intact.
- Pricing OperationsPricingReviewRequestedStreamHandler and OperationsQuoteLinkRequestedStreamHandler consume versioned Operations events; RateIdtraEndpoints is a separate Pricing contract. Preserve evidence snapshots, correlation and replay semantics; do not change Dynamics.
- API Gateway appsettings routes /api/operations and /hubs/operations to operations-api:8080; GatewayProxyMiddleware enforces credential boundaries and forwards HTTP/WS. No direct schema dependency observed in reviewed files.
- Storage OperationsDocumentStorageEndpoints calls the Operations read-access/upload-access routes; file and version identity must remain stable. No movement or deletion of storage objects.
- Auth OperationsScopes and OperationsTeamPermissionEndpoints own scopes/team authorization. No new scopes or privilege expansions.
- CRM OperationsAccountContractEndpoints exposes scoped service-key-guarded accounts/contacts; preserve IDs and account/company boundaries.
- Config OperationsDestinationProfileEndpoints resolves dynamic country/kind profiles; preserve profile version and configurable fields, do not hardcode mutable profile fields as a replacement for Config.
- Analytics PricingSaleProjectionStore and PricingSalesQueryExecutor operate on Analytics-owned Pricing projections, not Operations tables in the reviewed source. Reports tree contains template and tabular generation; runtime and external ad hoc SQL / BI remain unverified. Audit live DB grants, view/procedure dependencies and read-only query statistics with DBA before cutover.
- DholeSystem develop manifest currently reports ecosystem 7.26.2. 7.27.0 is a proposal only. No coordinated manifest change, branch integration or deployment; recheck all versions and authorize individually. Do not include F10 in normal deploys.

Pending: real cross-service integration and authenticated contract tests; production DBA inventory (views, ETL, scheduled reports, BI, raw clients), restore proof and operational load. This is not an exhaustive consumer certificate.
