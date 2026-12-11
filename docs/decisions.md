# Design Decisions

Full ADR records for AuctionKings. For a brief summary see [architecture.md — Key Design Decisions](architecture.md#13-key-design-decisions).

---

## ADR-001: Optimistic Concurrency via PostgreSQL `xmin`

> **Update:** the concurrency control described below is implemented with an application-level `Auction.Version` integer column as the EF Core concurrency token, not with `xmin`: Npgsql 10 does not reliably read `xid` system columns back through `RETURNING`, so the tracked value stayed 0 and every update failed (see the comment in `AuctionConfiguration.cs`). The goal and the retry behaviour are unchanged; the `xmin` rationale below is kept as the original record.

### Context

Multiple bidders can submit bids on the same auction simultaneously. Without concurrency control, two concurrent bids could both read the same "current highest bid", pass validation, and both be persisted — meaning the auction ends with an incorrect winner.

### Decision

Use PostgreSQL's built-in `xmin` system column as an optimistic concurrency token via EF Core's `UseXminAsConcurrencyToken()`. When a bid is placed:

1. The `Auction` aggregate is loaded with its current `xmin` value.
2. The bid is validated against the current state.
3. On `SaveChanges`, EF Core generates `WHERE xmin = <original_value>`. If another transaction has modified the row since the read, `xmin` will have changed and the update will affect 0 rows — EF Core throws `DbUpdateConcurrencyException`.
4. The handler retries up to a configured number of times.

### Why `xmin` over application-managed row versions

- Zero migration overhead: `xmin` is always present on every PostgreSQL row; no extra column or trigger.
- Updated by PostgreSQL on every write — no risk of application forgetting to increment.
- Works correctly under SKIP LOCKED (the Outbox query pattern), unlike advisory locks.

### Limitations

- PostgreSQL-only: migrating to another database requires replacing `xmin` with a standard `rowversion`/`timestamp` column.
- `xmin` wraps around after ~4 billion transactions (extremely unlikely in practice, but theoretically possible on very high-write tables).
- Retry on conflict adds latency under high contention. Under sustained load (see load test results), p99 latency increases with concurrency above ~50 simultaneous bidders on a single auction.

---

## ADR-002: Outbox Pattern for Reliable Domain Event Delivery

### Context

After a bid is placed, domain events (`BidPlaced`, `AuctionClosed`) must be delivered to SignalR (real-time updates) and SQS (downstream services). Publishing directly inside the transaction risks:

- Events fired but transaction rolls back → phantom notifications.
- Transaction commits but publish fails → silent data loss.

### Decision

Use the Transactional Outbox Pattern:

1. Domain events are serialized and saved to the `outbox_messages` table **inside the same database transaction** as the aggregate change.
2. `OutboxProcessor` (background worker) polls the table with `SELECT ... FOR UPDATE SKIP LOCKED`, processes each message, and marks it `processed_at = now()`.
3. If processing fails, `retry_count` is incremented and `next_attempt_at` is set to now + min(2^`retry_count` s, 5 min); the message is not fetched before that time. After `MaxRetries` (default: 10), the message is marked `failed = true` and alerts via structured log.

### Why Outbox over direct publish

- **At-least-once delivery**: the message is durable from the moment the transaction commits.
- **SKIP LOCKED**: multiple instances of the worker can run concurrently without message duplication.
- **Decoupled retry**: failed deliveries don't block the request path.

### Limitations

- **Ordering**: a message that is backing off does not hold back newer ones, so consumers must not rely on events arriving in `occurred_on` order.
- **Bounded retry window**: with the default limits a message survives an outage of about 13 minutes; longer ones still end in `failed = true` and need a manual reset (runbook).
- **Eventual consistency**: SQS consumers and in-process event handlers see events up to one outbox polling interval late (default 1 s, `Outbox:PollingIntervalSeconds`). SignalR pushes for `BidPlaced` and `AuctionClosed` do not wait for the outbox: the command handlers send them right after the commit (ADR-011 covers the worker path).
- **At-least-once, not exactly-once**: consumers must be idempotent. The `X-Request-Id` idempotency key on the bid endpoint prevents duplicate bids, but downstream SQS consumers must handle re-delivery.
- **Stuck message risk**: if the database is healthy but SQS/SignalR is down, messages accumulate. The `OutboxHealthCheck` reports `Degraded` when messages are stuck > 5 minutes.

---

## ADR-003: Current System Limits

| Limit | Value | Reason |
|-------|-------|--------|
| Max page size (bids/auctions) | 50 | Prevents unbounded query result sets |
| Rate limit (bids per user) | 10 req / 10 s | Redis sliding window; prevents bid flooding |
| Outbox batch size | 20 messages | Tunable via `Outbox:BatchSize` |
| Outbox polling interval | 1 s | Tunable via `Outbox:PollingIntervalSeconds` |
| Outbox max retries | 10 | Tunable via `Outbox:MaxRetries`; then the message is marked `failed` |
| Outbox retry backoff | 2^n s, max 5 min | About 13 minutes between the first and the last attempt |
| Local JWT expiry (Development only) | 60 min | Configurable via `Jwt:ExpiresInMinutes`; Cognito sets the lifetime of its own tokens |
| SignalR backplane | Redis | Required for multi-instance deployments |

### Known gaps (not yet implemented)

- **No horizontal scale testing**: the Redis backplane and SKIP LOCKED have been designed for multi-instance, but load tests run against a single API instance.
- **No circuit breaker**: SQS publish failures cause outbox message retry accumulation; no automatic back-pressure or circuit breaker pattern.
- **No audit trail for failed bids**: bids rejected by domain validation are not persisted; post-mortem analysis relies on structured logs.

---

## ADR-004: Explicit CORS Origin Allowlist

### Context

The API had no CORS configuration (security audit finding H-1, issue #100). Without CORS headers browsers
already block cross-origin reads, and authentication is a bearer token (header, or `access_token` query
parameter for `/hubs/*`) rather than a cookie, so a foreign site cannot ride a user's session. The gap was
the absence of a deliberate, reviewable policy — which the planned Blazor WASM frontend (served from a
different origin via CloudFront) will need anyway.

### Decision

- A single default policy (`API/Cors/CorsExtensions.cs`) built from `Cors:AllowedOrigins`:
  - origins: exact allowlist only, with `AllowCredentials()` (required by the SignalR browser client);
  - methods: `GET`, `POST`, `PUT`, `DELETE`;
  - request headers: `Authorization`, `Content-Type`, `X-Request-Id`, `X-Correlation-Id`, `X-Requested-With`, `X-SignalR-User-Agent`;
  - exposed headers: `X-Correlation-Id`, `X-RateLimit-Limit`, `X-RateLimit-Remaining`, `Retry-After`;
  - preflight cache: 10 minutes.
- `CorsSettingsValidator` fails startup on wildcards or anything that is not an exact `scheme://host[:port]` origin.
- The same list feeds `WebSocketOptions.AllowedOrigins`, because CORS does not apply to WebSocket upgrades.
- `UseApiCors()` runs before `UseHttpsRedirection()` (browsers reject redirected preflights) and before authentication.
- The default list is empty in every environment until a browser frontend exists.

### Limitations

- With an empty list the WebSocket middleware performs no origin check (framework behavior). Cross-origin
  `negotiate` is still blocked by CORS and hub access still requires a valid JWT.
- Once origins are configured, browser WebSocket connections from any unlisted origin — including the API's
  own origin — get `403`. The API serves no browser UI that uses the hubs today.
- Staging Terraform does not set origins yet; add a `cors.allowed_origins` input when the frontend lands. Staging
  serves HTTPS (ADR-013), so a frontend on HTTPS only needs its origin listed.

---

## ADR-005: Bidding Is Never Public

### Context

Audit finding H-3 (issue #102): `GET /auctions/{id}/bids` was anonymous and returned every bid with its `BidderId`, letting anyone map user activity and bidding strategy. Auditing the neighbouring surfaces showed the same identity leaking through the anonymous `GET /auctions/{id}` (`TopBids`), the hub's join payload, and the realtime `BidPlaced` event.

### Decision

- Bid data requires authentication; there is no anonymous bid view.
- A bidder never sees another bidder's identity, in any state of the auction (including after it closes).
- `GET /auctions/{id}/bids` requires login and returns `AuctionBidDto` — amount, currency, time, status, and `IsOwnBid` — with no `BidderId`. The caller's own bids are the only ones identified, via the flag.
- The query handler caches the full page (including `BidderId`) because the cache is shared across callers, and projects it per caller on every response. The cache entry is never returned directly.
- `AuctionDetailDto` no longer carries `TopBids`; the public auction view shows only the current price and `BidCount`. Bids are read from the authenticated endpoint.
- The realtime `BidPlaced` event no longer carries `bidderId`; clients get `auctionId`, `bidId`, `amount`, `currency`.
- `GET /users/{id}/bids` is unchanged: it returns `BidDto` (with `BidderId`) but only to that user or an Admin (#157).

### Limitations

- `AuctionClosed` still broadcasts `winnerId` to the auction group. Whether the winner is revealed at close is a product decision not covered here.
- Admins get no extra view of other bidders on the per-auction list; moderation tooling would need its own endpoint.
- Other participants can still see that bids exist (amounts and counts) once authenticated; only identities are hidden.

---

## ADR-006: No Signing Secrets in Source Control

### Context

Audit finding H-5 (issue #104): the Development JWT signing key (`dev-only-secret-key-at-least-32-chars!!`) was committed in `appsettings.Development.json`. If that value ever reached a deployed environment through a mis-set `ASPNETCORE_ENVIRONMENT` or configuration, anyone could forge valid tokens. Staging was not affected: it runs as `Staging` and gets a random secret from Secrets Manager.

### Decision

- No signing key is committed. `appsettings.Development.json` carries only `Issuer`, `Audience` and `ExpiresInMinutes`.
- Local development gets a per-checkout random secret in the git-ignored `.env.local`, generated by `scripts/setup-local-env.sh` (`openssl rand -hex 32`, 256 bits). The script also adds a secret to an existing `.env.local` that lacks one and replaces an empty `Jwt__Secret=` line, without touching anything else. This reuses the mechanism already used for the DB and Redis passwords (`DotNetEnv` loads `.env.local`) instead of introducing `dotnet user-secrets` as a second place for secrets.
- Docker keeps using `JWT_SECRET` from `docker/.env.local`. Deployed environments have no signing secret at all: the local scheme is Development-only (see "Update" below).
- `JwtOptionsValidator` runs in `Program.cs` before the signing key is built (and again through `ValidateOnStart`). When the local scheme is on (`Jwt:Enabled`, Development only, see "Update" below) it fails startup if the secret is missing or blank, under 32 bytes (the HS256 minimum), or equal to the previously committed placeholder, and it also requires `Issuer` and `Audience`. When the scheme is off, which is every other environment, it requires nothing.

### Update: the local scheme exists only in Development (issue #237)

- **`Jwt:Enabled`** (default `false`) switches the local HS256 scheme on. Only `appsettings.Development.json` turns it on, which covers `dotnet run` and the local compose stack; the integration tests set it in their factory.
- **Off, there is nothing to leak.** The API registers no local scheme, `JwtOptionsValidator` asks for no secret, issuer or audience, and every bearer token goes to Cognito, whatever issuer it claims. A token signed with any shared key is a 401.
- **On outside Development is a startup error** (`JwtOptionsValidator`), so a future environment cannot reintroduce the risk by configuration. `/dev/token` needs `Jwt:Enabled` too (`DevTokenOptionsValidator`), and the API refuses to start when neither Cognito nor the local scheme is on.
- **Staging has no `Jwt__*` setting, no `jwt-secret` secret and no `jwt` Terraform variable.** Cognito is its only way in.
- Rejected: validating issuer and audience (whoever holds the secret chooses them) and rotating the secret (it narrows the window, not the capability).
- Existing checkouts need no change: Development turns the scheme on and `.env.local` already has the secret.

### Why reject the placeholder everywhere, not just outside Development

The key was public the moment it was committed and remains in git history, so it must be treated as burned. It no longer exists in configuration, which makes "only outside Development" a rule with no legitimate use; rejecting it everywhere also catches a developer pasting it back in.

### Limitations

- The placeholder stays in git history. It was never a real secret, but any environment that ever ran with it must be treated as compromised and re-keyed.
- Developers must re-run `./scripts/setup-local-env.sh` once after pulling this change; until then the API refuses to start, with a message that says so.
- The validator checks length and the known placeholder, not entropy. A short guessable value that is 32+ bytes would pass.
- Staging used to enable `Features:EnableDevTokenEndpoint` for demos, and the endpoint mints tokens signed with the real staging secret for any role, `Admin` included. **Resolved:** staging no longer enables it and has no key secret (ADR-013). The key gate stays in the code: outside Development the API refuses to start with the endpoint on and no `Features:DevTokenKey` (`DevTokenOptionsValidator`).
- Staging used to keep `Jwt__Secret`, because the validator required it in every environment, and the API accepted tokens signed with it: whoever could read that secret in Secrets Manager could sign a token for any role. **Resolved (issue #237):** see "Update" below.

---

## ADR-007: SignalR Throttling

### Context

Audit finding H-7 (issue #106): hub methods accepted unlimited calls, so an authenticated user could flood `JoinAuctionAsync` / `RequestStateSyncAsync` and open any number of connections. `JoinAuctionAsync` also added the connection to the group *before* checking the auction existed, so a single connection could collect an unbounded number of groups by joining random GUIDs, and every unknown GUID cost a database query because failed lookups are not cached.

### Decision

- One global `HubThrottlingFilter` (`IHubFilter`) registered through `HubOptions`, rather than checks at the top of each method, so every current and future hub method is covered and both hubs are covered.
- **Invocations** are limited per *user* (`rate:hub:{userId}`), not per connection, so extra connections do not buy extra calls. It uses the existing Redis sliding-window limiter through a new per-call overload `IsAllowedAsync(key, limit, window)`; the REST limiter and its global limit are unchanged. Over the limit the call throws `HubException` and the connection stays open.
- **Connections** are capped per user after the hub has registered the connection with `IConnectionTracker`; an over-cap connection is aborted and then untracked by `OnDisconnectedAsync`. `AuctionHub` and `NotificationHub` share the tracker's per-user count, so the default of 10 allows about five tabs with both hubs open.
- **Groups**: `JoinAuctionAsync` rejects once a connection is at its group cap, validates the auction exists, and only then joins the group. An unknown auction throws `HubException` and uses no slot. The joined set lives in `Context.Items` and is freed by `LeaveAuctionAsync`.
- `MaximumReceiveMessageSize` is 8 KB (hub arguments are a GUID) and `MaximumParallelInvocationsPerClient` is pinned to 1, which also keeps the per-connection group set safe without locking.
- All limits live in the validated `HubThrottling` section (every value must be greater than zero).
- **Fails open** when Redis is unreachable: hub methods only read cached data, and with Redis down the SignalR backplane is down as well. REST bid placement remains fail-closed.

### Limitations

- The connection cap is approximate: a connection is added by the hub and counted afterwards by the filter, as separate steps, so simultaneous connects can briefly be over-admitted or over-rejected. Making `ConnectionTracker` atomic (ADR-008) fixes the key-expiry leak but does not by itself make the cap exact; that needs an atomic "add and return the count".
- The invocation limiter costs one Redis round trip per hub call, and a rejected call still reaches the server. It bounds work done per user, not raw message volume; the message-size limit and the reverse proxy remain the first defence against raw floods.
- `RequestStateSyncAsync` is limited but not tied to joined auctions, so a user can still request state for any auction ID within their call budget (the REST auction endpoint is public anyway).
- Limits are per user. An attacker with many accounts is outside this control; account creation controls and WAF rate limiting apply.

---

## ADR-008: Atomic Connection Tracking

### Context

Audit finding M-21 (issue #127): `ConnectionTracker` created a user's connection set with `SADD` and then gave it a TTL with a separate `EXPIRE`. A process crash between the two commands left the key behind with no expiry, so it would leak memory indefinitely. `UntrackAsync` had the same shape (`SREM`, `SCARD`, `EXPIRE`).

### Decision

- `TrackAsync` and `UntrackAsync` are each a single Lua script, which Redis runs atomically: track is `SADD` + `PEXPIRE`; untrack is `SREM`, then `PEXPIRE` only while other connections remain (Redis deletes the set when its last member is removed). A key can no longer exist without its TTL.
- One key per script, in the same plain-`EVAL` style as `RedisRateLimiter`, so it is also safe on Redis Cluster. `IConnectionTracker` and `GetConnectionsAsync` are unchanged.
- The mock-based unit tests, which asserted that two separate commands were issued, are replaced by Testcontainers Redis tests that assert behaviour: TTL set and refreshed, last connection deletes the key, concurrent tracks, and a regression probe that takes atomic `EXISTS` + `PTTL` snapshots from a second connection while keys are created and fails if it ever sees a key without a TTL. The probe fails against the previous implementation.

### Limitations

- A connection that dies without `OnDisconnectedAsync` running (for example a crashed container) leaves its ID in the set. The TTL is refreshed on every `TrackAsync`, so for an active user those IDs do not expire on their own, and enough of them would eventually count against the per-user connection cap from ADR-007. Per-connection expiry (a sorted set scored by deadline, under a new key name) would fix this and is not part of this change.
- The cap check still adds and counts as separate steps (see ADR-007).

---

## ADR-009: Versioned Cache Scopes

### Context

Audit finding M-8 (issue #114): `RemoveByPrefixAsync` found keys with `SCAN` and deleted them with one multi-key `DEL`.

- `SCAN` walks the whole keyspace, which also holds rate-limit counters, idempotency keys and connection sets, and it ran three times for every bid (`PlaceBid` invalidates the auction, the active listings and the bidder's history), and again on close, create and activate.
- On Redis Cluster it scanned one arbitrary node, and a multi-key `DEL` across slots is rejected with `CROSSSLOT`, so invalidation would not have worked even with a correct scan.
- Read-through caching was racy: a reader could load old data, a bid could commit and invalidate, and the reader could then write its old data back, to be served for up to the entry's TTL (5 minutes for auction details).

### Decision

Replace prefix invalidation with **versioned scopes** in `ICacheService`:

- Entries belong to a scope (`CacheScopes.Auction(id)`, `CacheScopes.ActiveListings`, `CacheScopes.UserBids(userId)`). `GetOrSetAsync` / `GetOrSetIfFoundAsync` read and write scoped entries; `InvalidateScopeAsync` invalidates a scope. `RemoveByPrefixAsync` and the unscoped `GetOrSetAsync` are removed so scanning cannot come back. Plain `GetAsync` / `SetAsync` / `RemoveAsync` remain for data that is never invalidated by scope (stored idempotency responses).
- A scope's version lives in `cachever:{scope}` and is a random GUID; an absent marker reads as `0`. Entries are stored as `{version}|{json}`. A read fetches the marker and the entry back to back (one round trip) and is a hit only if the versions match. Invalidation is a single atomic `SET` of a new random version with a one-hour TTL.
- The version is read before the factory runs and the result is stored under that version. If the scope is invalidated while the factory loads, the result is stored under a dead version and is never served. Callers must therefore invalidate after the change commits, which every command handler already does.
- Entry lifetimes are clamped to the marker's one-hour lifetime. Because versions are random and never repeat, a marker that expires and is recreated cannot make an old entry valid again.
- Everything fails open: if Redis is unreachable a read is a miss and nothing is written; a failed invalidation is logged and entries expire normally.
- Unknown auctions are not cached (`GetOrSetIfFoundAsync`), as before.

### Why not tag sets

Tracking each scope's live keys in a Redis set would have kept the code change smaller, but it needs pruning to stay bounded (the public listing accepts any page number, so an attacker can create unlimited entries), costs work proportional to the number of live entries on every invalidation, adds a second write per cache write, and leaves the stale re-cache race in place.

### Limitations

- Entries from before an invalidation are not deleted; they hold memory until their TTL expires (at most 5 minutes).
- Each cache read is two `GET`s instead of one (sent together, so no extra round trip), and each scope that has been invalidated keeps a small marker key for an hour.
- Entries written by the previous code have no version and are treated as misses, so a rolling deploy simply re-warms the cache.
- Page numbers are still unbounded, so a flood of distinct pages can still fill the cache until TTLs reclaim it. That is unchanged by this decision; it is no longer amplified by invalidation, which does not depend on how many entries exist.

---

## ADR-010: Aggregates Report Rule Violations as Results

### Context

Audit finding M-10 (issue #116): `Auction.Create` threw `ArgumentException` for a blank title or empty seller, while `Activate`, `PlaceBid`, `Close` and `Cancel` returned `Result`. Callers had to handle two error contracts, and `GlobalExceptionFilter` turns any `ArgumentException` into a 500.

Through the API this was not reachable, because `ValidationBehavior` runs before the handler and already rejects the same inputs. The gap was in the domain: it relied on a validator in another layer to keep its own rules, so any caller that bypasses MediatR (a worker, a future endpoint, an import) would have turned a business-rule violation into a 500.

### Decision

- **Aggregates return `Result` / `Result<T>` for every business-rule violation**, including their factory methods. `Auction.Create` now returns `Result<Auction>` with `Auction.TitleRequired` and `Auction.SellerRequired` (both `ErrorType.Validation`, so they map to a 400). No other rule or event changed, and nothing is raised on failure.
- **Value-object constructors still throw** (`Money`, `AuctionDuration`). They guard programmer errors and are only built from input that has already passed validation. `Money` is persisted as an EF Core complex property, so EF materialises it through its public constructor and changing that constructor is not a free refactor; `AuctionDuration` is never persisted, it only computes `EndTime`. If a use case ever needs to construct them from unvalidated input it should add `Result`-returning factories rather than catch exceptions.
- `CreateAuctionCommandHandler` returns the aggregate's error instead of letting it escape, and it now checks the `Result` of `Activate` instead of discarding it.
- An architecture test (`DomainRulesTests`) requires every public method declared on an `AggregateRoot` to return `Result` or `Result<T>`, so a second error contract cannot creep back in. It fails with the offending method's name.
- FluentValidation stays the first line of defence and the source of detailed, per-field messages for HTTP callers; the aggregate is the last line, not a replacement for it.

### Limitations

- `Money` and `AuctionDuration` can still throw if constructed from unvalidated input, as noted above.
- `Auction.Create` reads the system clock (`DateTime.UtcNow`) to choose between Active and Pending, while the other methods take `now`. That inconsistency is separate from error handling and is not addressed here.
- The domain does not enforce a positive starting price; only the validator does. Adding that rule to `Create` would now be a one-line `Result` failure, but it changes behaviour and is a separate decision.

---

## ADR-011: Worker-to-API Real-Time Notifications over a Redis Stream

### Context

`CloseAuctionCommandHandler` and the seller notification for cancelled auctions run in the background worker, which hosts no SignalR and used a no-op `IRealtimeNotificationService`. So the `AuctionClosed` push for an auction closed by `AuctionCloseWorker` never reached any client, and a seller whose auction was cancelled was never told. Only `PlaceBid`, which runs in the API, pushed for real.

### Decision

- **The worker publishes to a Redis Stream (`realtime:notifications`) and the API relays it to the hubs.** `RedisStreamRealtimeNotificationService` (Infrastructure) replaces the no-op in the worker; `RealtimeStreamRelay` (API, a `BackgroundService`) reads the stream and calls the SignalR-backed `IRealtimeNotificationService`. Redis is already shared by both processes, so there is no new infrastructure.
- **A consumer group (`api`) makes each entry go to exactly one API replica.** A plain Pub/Sub subscription was rejected: every replica would receive the message and re-send it through the SignalR backplane, so clients would get N copies with N replicas.
- **Delivery is at least once.** An entry is acknowledged only after it was handled; entries stuck with a crashed replica are taken over by another one (`XAUTOCLAIM` after 60 s idle). A client can therefore see a rare duplicate and should treat notifications as idempotent.
- **A bad entry never wedges the stream.** Malformed entries, unknown kinds, unsupported versions and handler failures are logged and acknowledged (dropped). Entries older than 10 minutes are dropped too: a push that late is noise.
- **The wire format is versioned** (`RealtimeFeed.CurrentVersion`, a JSON envelope with a typed payload per kind). The stream is capped at roughly 10,000 entries so an absent API cannot grow Redis without bound.
- **Publishing never throws**, like the SignalR implementation: the operation already succeeded, only the push is lost.
- All four notification kinds travel the same way (`BidPlaced`, `AuctionClosed`, `AuctionExtended`, `AuctionCancelled`).
- **The in-process handlers run after the SQS publish**, not before. `OutboxProcessor` retries the whole message when any step throws; handlers such as the seller's push are best-effort side effects, so running them first would repeat the push on every retry of a failing SQS publish.
- **The relay's tunables** (poll interval, claim idle time, maximum age, batch size) are bound from the `RealtimeRelay` configuration section and validated at startup. On graceful shutdown a replica deletes its own consumer from the group, unless it still owns unacknowledged entries (deleting it would drop them from the pending list).

### Limitations

- Redis is not durable by default: entries not yet read are lost if Redis loses its data. Acceptable for a UI push; anything that must not be lost belongs in the outbox.
- If no API replica is running, entries wait (up to the cap and the 10-minute age limit) and are then dropped.
- Polling: SE.Redis has no blocking `XREADGROUP`, so the relay polls every 500 ms when idle, which adds up to that much latency.
- A client that is offline when the push happens does not get it later; the UI still has to load current state on connect.

---

## ADR-012: Staging without a NAT Gateway

### Context

The ECS tasks ran in private subnets and reached the internet through one NAT Gateway: the images come from GHCR (outside AWS), and the tasks also call Secrets Manager, SQS, CloudWatch Logs and Cognito. The NAT Gateway was a fixed cost paid for as long as staging existed, whatever its traffic.

### Decision

- **Remove the NAT Gateway and its Elastic IP.** The API and worker tasks run in the public subnets with `assign_public_ip = true`, and their outbound traffic leaves through the existing Internet Gateway.
- **Inbound stays closed by the security groups, which do not change.** The API accepts port 8080 from the ALB's security group only; the worker has no ingress rule.
- **RDS and ElastiCache stay in the private subnets**, whose route table now has only the VPC's local route. Their security groups reference the API and worker groups, so they keep working with the tasks in other subnets.
- **VPC endpoints were rejected as a replacement.** They cannot reach GHCR, and the interface endpoints for the AWS services would cost more than the NAT Gateway.
- **The deploy role keeps its NAT and Elastic IP permissions** for now, and the destroy workflow still checks for leftovers of both.

### Cost

Approximate us-east-1 list prices:

| | Per month |
|---|---|
| NAT Gateway removed | − US$ 32.85, plus − US$ 0.045 per GB processed |
| NAT Gateway's Elastic IP removed | − US$ 3.65 |
| Public IPv4 for the two tasks added (a little more during deployments) | + US$ 7.30 |
| **Net saving** | **about US$ 29, plus the data-processing charge** |

### Limitations

- Each task has a public IP address, so the security group is the only thing between it and the internet: one over-permissive ingress rule would expose the task directly.
- The private subnets have no outbound access. A future resource there that needs the internet or an AWS API needs a NAT Gateway or VPC endpoints.
- This is a staging trade-off. For production, evaluate private subnets with a NAT Gateway or VPC endpoints again.

---

## ADR-013: HTTPS on Staging with ACM

### Context

Staging served plain HTTP. Cognito access tokens (in the header, and in the `access_token` query parameter of SignalR) and the `/dev/token` key crossed the internet in clear text, and a frontend served over HTTPS cannot call an HTTP API (mixed content). The project owner's domain, `pellizzonicode.com`, already has its DNS in a Route 53 hosted zone of the same AWS account.

### Decision

- **The API answers at `https://staging-api.pellizzonicode.com`.** One label below the apex, so a future `*.pellizzonicode.com` wildcard would cover it.
- **Terraform owns the certificate and the records, not the zone.** It requests an ACM certificate for that name, validates it through a DNS record and creates an alias A record to the ALB. Certificates already in the account are neither used nor managed. *Update (ADR-014): the certificate and its validation record moved to the bootstrap root and survive a teardown; the staging root only looks the certificate up and keeps the alias record.*
- **The ALB terminates TLS** on 443 with `ELBSecurityPolicy-TLS13-1-2-2021-06`. Port 80 only answers with a 301 to HTTPS.
- **The zone is referenced by id (`dns.zone_id`), with no data source.** The zone is not Terraform's, so a lookup would only add a permission to read it.
- **The deploy role may write records in that zone only.** *Update (ADR-014): inside the zone, only the `A` record of the API. The original `tls-dns` and `tls-certificate-delete` inline policies, which let the role request, tag and delete certificates, no longer exist. The role can only read the certificate.*
- **Staging no longer enables `/dev/token`.** Its key could mint an `Admin` token for anyone who held it, and Cognito is the identity provider: users sign in there, and an `Admin` is added to the group with AWS admin credentials (`docs/runbook.md` §7). The endpoint stays available in Development. The signing secret behind the local scheme was removed from staging as well (ADR-006, issue #237).

### Cost

About nothing extra: public ACM certificates are free, the hosted zone already exists and is already paid for, and alias queries to a load balancer are not charged.

### Limitations

- Traffic between the ALB and the API tasks is plain HTTP inside the VPC.
- The API does not read `X-Forwarded-Proto`, so absolute URLs it builds (the `Location` header of a `201`) start with `http://`; following one goes through the redirect.
- The hostname is repeated in `deploy-staging.yml`, which only prints it, and in the `dns` of both Terraform roots.
- *Resolved by ADR-014:* the deploy role could rewrite its own policies through `iam-roles` (issue #240), and the certificate was requested and deleted by the deploy role (issues #235, #243).
- Changing `dns.api_hostname` is a manual administrator procedure: the new name needs a new certificate, `prevent_destroy` makes the bootstrap plan fail until the old one is removed from the state, and the old one stays in ACM until it is deleted by hand (`docs/runbook.md`, "Changing the API hostname").

---

## ADR-014: The Deploy Role Cannot Change Its Own Permissions

### Context

The role GitHub Actions deploys staging with (`auction-kings-staging-github-deploy`) was created and updated by the same Terraform configuration it ran, and its `iam-roles` policy allowed IAM writes on every `role/auction-kings-staging-*`, which includes itself. Anyone who could run a workflow in the repository could therefore attach `AdministratorAccess` to the role, or create another role of that prefix, give it that policy and pass it to ECS or Lambda (issue #240). Denying only the role's own ARN would not stop the second path.

### Decision

- **A second Terraform root, `infra/terraform/staging-bootstrap`, applied only by an administrator from a workstation.** No workflow runs it, and its state key (`staging-bootstrap/terraform.tfstate`) is outside what the deploy role can read. It owns the deploy role and its policies, the permissions boundary of the workload roles and the API's ACM certificate with its DNS validation record. `prevent_destroy` guards the role and the certificate.
- **The three workload roles moved to the bootstrap root too, and the deploy role cannot create or change any role.** IAM has no condition key for the trust policy that `iam:CreateRole` receives, so a deploy allowed to create roles, even only with a permissions boundary, could create one that an outside principal assumes and read the staging secrets with it. Their trust names `ecs-tasks.amazonaws.com` or `lambda.amazonaws.com` only. The staging root builds their ARNs from their names.
- **`iam:PassRole` only for those three roles, each to its own service:** the two ECS roles to `ecs-tasks.amazonaws.com`, the Lambda role to `lambda.amazonaws.com`.
- **DNS writes are limited to the API's own record.** The hosted zone serves the whole domain, so `route53:ChangeResourceRecordSets` is allowed only for the `A` record of `dns.api_hostname` (create, upsert, delete), through the Route 53 condition keys for record name, type and action. The validation record of the certificate is written by the bootstrap root.
- **A permissions boundary on every workload role,** as a second layer. `auction-kings-staging-workload-boundary` allows the union of what the three roles need: the staging secrets, the bid-event queues, log writes, ECR pull and the one Cognito action of the post-confirmation Lambda. It has no IAM, STS or Organizations action, so a mistake in a role's policy cannot reach them.
- **Explicit denies, which override every allow:** `iam:CreateRole` and `iam:UpdateAssumeRolePolicy` on any role, any IAM write on the deploy role itself, any change to the boundary or to the role's own managed policy, and `iam:DeleteRolePermissionsBoundary` on any role.
- **The deploy role can read but not write secret resource policies** (`secretsmanager:PutResourcePolicy` is gone): Terraform writes none, and one would share a secret with an outside principal.
- **The certificate moved to the bootstrap root.** The staging root finds it with `data "aws_acm_certificate"` by the exact hostname and `ISSUED` status, so it cannot match another certificate of the account. The deploy role lost every ACM permission except reading, and the `tls-certificate-delete` policy is gone. A teardown keeps the certificate (public ACM certificates are free), so it no longer leaves unused certificates behind (issue #243) and the next provisioning is faster. A hostname change still does: `prevent_destroy` blocks it until an administrator removes the old certificate from the state, and deletes it by hand afterwards (`docs/runbook.md`, "Changing the API hostname").
- **The workflows no longer touch the role.** The "re-adopt" and "bootstrap" steps of `infra-staging.yml`, the "forget" step of `infra-staging-destroy.yml` and `scripts/staging-deploy-role.sh` are deleted: the role is not in the staging state, so a destroy cannot reach it. The DNS and certificate-lookup permissions are a customer-managed policy, which also frees room under the 10,240-character quota for inline policies (issue #241): the inline policies now take about 8,300 characters.

### Limitations

- A change to the deploy role, to a workload role or its permissions, to the boundary or to the certificate needs an administrator and a local `apply` of the bootstrap root (`docs/runbook.md`, "Staging bootstrap"). A new workload role also has to be added there and to the deploy role's `iam:PassRole` list. A new permission for a role goes both in its policy and in the boundary.
- The workload role names and the secret and queue names are repeated in both roots; they must agree. The Cognito action covers any user pool of the account, because the pool id is only known after the pool is created.
- The deploy role still runs the containers and the Lambda function that carry the workload roles, and reads the staging secrets directly, so whoever controls a workflow controls staging and its data. It does not control the rest of the account.
- The trust policy accepts every workflow of the repository (`repo:giopellizzoni/auction-kings:*`), not only the infra ones on `develop`. Narrowing it is a separate change.
- *Accepted for staging:* the deploy role keeps `lambda:AddPermission` and `sqs:SetQueueAttributes`, which Terraform uses and which can also open the post-confirmation function or the bid-event queues to an outside principal.
- The `dns` values are repeated in both roots' tfvars; the two must agree.

---

## ADR-015: Staging Containers on Fargate Spot

### Context

Staging runs two always-on containers (API and worker). On regular Fargate they are about US$ 18 a month; nobody depends on staging staying up, so a stopped task costs little.

### Decision

- **The API and the worker run on `FARGATE_SPOT`.** Both `aws_ecs_service` resources use `capacity_provider_strategy` (weight 1) instead of `launch_type`, and the cluster default is `FARGATE_SPOT`. Task definitions still say `requires_compatibilities = ["FARGATE"]`. Spot capacity is spare AWS capacity at up to 70% less.

### Limitations

- AWS can take a Spot task back at any time, with a 2-minute warning (the container receives `SIGTERM`). ECS then starts a replacement task on its own; for a short moment the API can have fewer tasks than `api_desired_count`, so the ALB may answer `503`, and the worker pauses until its replacement starts.
- Spot capacity can run out in a zone; a replacement may then wait until capacity returns.
- Switching an existing service between `launch_type` and `capacity_provider_strategy` makes Terraform replace the service (a few minutes of downtime). On an environment that is torn down, there is nothing to replace.

### Going back to regular Fargate

Change `capacity_provider` to `"FARGATE"` in `aws_ecs_cluster_capacity_providers.fargate` (`ecs.api.tf`), `aws_ecs_service.api` (`ecs.api.tf`) and `aws_ecs_service.worker` (`ecs.worker.tf`), then run the infrastructure workflow. Do not use this for production: a Spot interruption there is a loss of capacity without notice to users.
