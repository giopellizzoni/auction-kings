# CLAUDE.md

## Project Overview

AuctionKings is a real-time auction platform — ASP.NET Core 10, Clean Architecture, DDD, SignalR, PostgreSQL + Redis.

## Common Commands

```bash
# First time on a checkout: generate docker/secrets/*.txt + .env.local (idempotent)
./scripts/setup-local-env.sh        # Windows without Git Bash: .\scripts\setup-local-env.ps1

# Infrastructure (run first)
cd docker && docker-compose -f docker-compose.infra.yml up -d

# Build
dotnet restore && dotnet build

# Run — API: http://localhost:5081, API reference (Scalar, Development only): http://localhost:5081/scalar,
# OpenAPI document: /openapi/v1.json. There is no Swagger UI.
# The API applies pending EF Core migrations on startup when Database:MigrateOnStartup is true
# (appsettings.Development.json → dotnet run and docker compose; staging sets Database__MigrateOnStartup=true
# in ecs.api.tf; off anywhere else unless configured).
dotnet run --project src/services/AuctionKings.API/AuctionKings.API.csproj
# Manual migration (an environment without MigrateOnStartup): see docs/runbook.md section 0.

# Background Workers (separate process)
dotnet run --project src/workers/AuctionKings.BackgroundWorkers/AuctionKings.BackgroundWorkers.csproj

# Tests
dotnet test                          # all
dotnet test test/AuctionKings.UnitTests/
dotnet test test/AuctionKings.IntegrationTests/
dotnet test test/AuctionKings.ArchitectureTests/
dotnet test /p:CollectCoverage=true /p:CoverletOutputFormat=opencover
```

## Architecture

Clean Architecture: `API → Application → Domain ← Infrastructure`

- `src/services/AuctionKings.API` — controllers, SignalR hubs, filters, middleware
- `src/services/AuctionKings.Application` — CQRS commands/queries/handlers
- `src/services/AuctionKings.Domain` — aggregates, entities, value objects, domain events
- `src/services/AuctionKings.Infrastructure` — repositories, EF Core, external integrations
- `src/common/AuctionKings.Shared` — `Entity`, `AggregateRoot` base classes
- `src/workers/AuctionKings.BackgroundWorkers` — OutboxProcessor (polls every 1s, batch of 20 — `Outbox:PollingIntervalSeconds` / `Outbox:BatchSize`), AuctionActivationWorker (polls every 10s; activates due Pending auctions and cancels ones that ended before activation), AuctionCloseWorker (polls every 10s), CleanupExpiredDataWorker (hourly purge). Its options are validated at startup (`WorkerOptionsValidation`), including the required `AWS:SQS:BidQueueUrl` (env var `AWS__SQS__BidQueueUrl`). On start the worker waits until the database schema is up to date (`DatabaseSchemaGate`, registered before the other four) and never migrates: that is the API's job.
- `test/` — UnitTests, IntegrationTests, ArchitectureTests, LoadTests

**Key patterns:** CQRS, Outbox Pattern (with SKIP LOCKED batch processing), two SignalR hubs (`AuctionHub`, `NotificationHub`), Redis backplane, optimistic concurrency via an app-level `Auction.Version` int column (**not** PostgreSQL `xmin` — Npgsql 10 doesn't reliably read `xid` system columns back via `RETURNING`, see the comment in `AuctionConfiguration.cs`), idempotency via `X-Request-Id` GUID header (required only on actions marked `[Idempotent]` — currently `BidsController.PlaceBid` — enforced by the globally registered `IdempotencyFilter`), CORS via an explicit origin allowlist (`Cors:AllowedOrigins`, see `API/Cors/` and ADR-004), Mapster DTOs, FluentValidation pipeline behaviors.

**SignalR note:** `SignalRNotificationService` lives in the API layer (not Infrastructure) to avoid circular dependency. The worker hosts no SignalR: it publishes notifications to a Redis Stream (`RedisStreamRealtimeNotificationService`) and the API's `RealtimeStreamRelay` pushes them to the hubs (ADR-011).

**Infrastructure:** PostgreSQL 16 (port 5432), Redis 7 (port 6379), LocalStack 4.14 (port 4566), Moto 5.2.5 (port 5555), Prometheus (port 9090), Grafana (port 3000, user `admin`, generated password in `docker/secrets/grafana_admin_password.txt`). Secrets in `/docker/secrets/` (not committed) — `postgres_password.txt`, `redis_password.txt` and `grafana_admin_password.txt` must be created locally; run `./scripts/setup-local-env.sh` once per checkout to generate them and wire up `.env.local` (root) and `docker/.env.local` automatically. DB: `AuctionKingsDB`, user: `dev`.

**Full Docker stack (`docker compose up`, not just the infra file):** the `api`/`worker` containers need `POSTGRES_PASSWORD`, `REDIS_PASSWORD` (same values as the files above), and `JWT_SECRET` as plain env vars. `docker compose` does not auto-load `.env.local` — run `docker compose --env-file .env.local up -d`, or the app fails on startup (`'Jwt:Secret' is not configured` / Redis `NOAUTH`). See `docker/.env` for the template and README.md → Configuration for details. `MEDIATR_LICENSE` (optional) is the MediatR license key; the real key goes only in the git-ignored `.env.local` files, never in the repo or in Terraform.

**Health endpoints:** `/health/live` (liveness — runs no checks, so a DB/Redis outage never fails it; the ECS and compose container health checks use it), `/health/ready` (DB + Redis + Outbox), `/health/db` (database only).

**Authentication:** Amazon Cognito is the identity provider (sign-up, sign-in and passwords live there; no user table or password code in the API). The API validates Cognito RS256 **access** tokens (`Cognito:Region`/`UserPoolId`/`ClientIds`, optional `MetadataAddress` for the emulator), maps `cognito:groups` to roles (groups `Bidder`, `Admin`; policies are role-exact) and uses `sub` as the user id. Locally Moto emulates Cognito: `moto-init` seeds a pool with fixed ids (HASH id strategy) that `appsettings.Development.json` pins, plus `seller@test.com`/`buyer@test.com` (Bidder) and `admin@test.com` (Admin), password `Test1234!`. Staging's pool is in `infra/terraform/staging/cognito*.tf`; a post-confirmation Lambda (`lambda.cognito-post-confirmation.tf`, code in `infra/lambda/cognito-post-confirmation/`) adds every confirmed account to `Bidder`. Moto runs no triggers, so locally `scripts/cognito-local-signup.sh <email> <password>` signs up, confirms, joins `Bidder` and prints an access token. The local HS256 scheme (dev tokens, tests) exists only when `Jwt:Enabled` is true, which is Development only (a startup error elsewhere): staging has no `Jwt__*` setting and no signing secret (ADR-006). `AuthenticationSetup` routes each bearer token by issuer: Cognito's to the Cognito scheme, anything else to the local scheme when it exists, otherwise to Cognito too. Walkthrough: README → "Authenticating with Cognito".

**Dev token endpoint:** `POST /dev/token` mints a JWT for any user and role when `Features:EnableDevTokenEndpoint` is true — Development only; staging does not enable it and signs users in through Cognito (ADR-013). Outside Development the endpoint also requires `Features:DevTokenKey` (≥ 32 bytes, sent as `X-Dev-Token-Key`) — `DevTokenOptionsValidator` stops startup otherwise. Refusals are 404.

## Build Configuration

- NuGet versions: centralized in `Directory.Packages.props` — do NOT add versions in individual `.csproj` files
- `Directory.Build.props` — `net10.0`, C# 14, nullable enabled, analyzers enforced
- Code style and analyzer severities: `.editorconfig`. The Dockerfiles must copy it next to `Directory.Build.props`: without it the image build fails on warnings the editorconfig silences (that broke the image publish after `TreatWarningsAsErrors` was enabled).
- MediatR 13+ needs a license key (free Community edition, registered by the owner). The app reads `MediatR__License`; blank means unconfigured.
- `TreatWarningsAsErrors` is enabled in `Directory.Build.props` — any compiler/analyzer warning fails the build. Fix the code; suppress only specific, justified diagnostics with a comment. NuGet advisory warnings (NU1901–NU1904) are kept as warnings via `WarningsNotAsErrors`.

## AWS Services

### Staging (provisioned in `infra/terraform/staging/`)

| Service             | Purpose                                                                   |
| ------------------- | ------------------------------------------------------------------------- |
| VPC                 | Isolated network with public/private subnets                              |
| ALB                 | Public entry point: HTTPS :443; HTTP :80 only redirects to it             |
| ACM + Route 53      | Certificate and DNS records of `staging-api.pellizzonicode.com` (ADR-013); the hosted zone itself is not managed |
| ECS Fargate         | API + Background Workers (0.25 vCPU / 512 MB each)                        |
| GHCR (GitHub)       | Docker image registry for API and Worker (not ECR; pushed by `docker-publish.yml`) |
| RDS PostgreSQL 16   | Primary database — `db.t4g.micro`, private subnet, encrypted              |
| ElastiCache Redis 7 | Cache, rate limiting, SignalR backplane — `cache.t4g.micro`, TLS + AUTH   |
| SQS                 | `bid-events` queue + DLQ                                                  |
| Cognito             | User pool + public app client + `Bidder`/`Admin` groups; the identity provider |
| Lambda              | Cognito post-confirmation trigger: new accounts join `Bidder` (Python 3.13)   |
| Secrets Manager     | DB password, Redis AUTH token, MediatR license (created empty; value set out of band, see `docs/runbook.md` §7) |
| CloudWatch Logs     | Container logs under `/ecs/auction-kings-staging-*`                       |
| IAM (OIDC)          | GitHub Actions deploy role (in `infra/terraform/staging-bootstrap`, applied by an admin only, ADR-014) + workload roles under a permissions boundary (same root; the deploy role can pass them, never create or change a role) — no long-lived keys |

### Production Roadmap (v2.0 — not yet built)

| Service                  | Purpose                                                   |
| ------------------------ | --------------------------------------------------------- |
| CloudFront               | CDN in front of ALB; serves Blazor WASM frontend          |
| DynamoDB                 | Immutable domain event store + snapshots (event sourcing) |
| SNS / EventBridge        | Fan-out messaging for auction events                      |
| X-Ray                    | Distributed tracing across ECS services                   |
| Multi-AZ RDS             | High-availability PostgreSQL                              |
| ElastiCache cluster mode | Scaled Redis                                              |

**Notes:** No API Gateway — ALB routes directly to ECS (required for WebSocket/SignalR). RDS and ElastiCache are in private subnets with no route to the internet. There is no NAT Gateway (ADR-012): the ECS tasks run in the public subnets with a public IP for outbound traffic, but their security groups allow no inbound traffic except API port 8080 from the ALB. SignalR scaling uses the Redis backplane across API replicas.

## CI/CD

GitHub Actions workflows in `.github/workflows/`:

- `ci.yml` — build + tests on PR/push, plus a Docker image build (nothing pushed)
- `docker-publish.yml` — build and push API/Worker images (`ghcr.io/<owner>/<repo>-api|worker`)
- `infra-staging.yml` — Terraform plan/apply for staging (reads the committed, secret-free `terraform.staging.tfvars`)
- `infra-staging-destroy.yml` — full staging teardown (type `destroy-staging` to confirm); keeps the bootstrap root (IAM roles, boundary, API certificate) and the state backend, see `docs/runbook.md` §7
- `deploy-staging.yml` — deploy to ECS Fargate staging (GitHub OIDC, no long-lived keys)

No workflow applies `infra/terraform/staging-bootstrap`: an administrator does, once and on permission changes (`docs/runbook.md` §7, "Staging bootstrap").

Only `ci.yml` runs automatically. Publish, infra and deploy are manual (`workflow_dispatch`), run in that order (publish → infra → deploy); nothing reaches GHCR or AWS on merge. Dependabot (`.github/dependabot.yml`) opens weekly update PRs and ignores .NET 11 majors; secret scanning and push protection are enabled on the repository.

## Documentation

- `docs/architecture.md` — full architecture spec, v2.0 roadmap, AWS deployment
- `docs/decisions.md` — ADRs with context and trade-offs
- `docs/cognito-integration.md` — Cognito design notes (implemented; README has the how-to)
- `docs/runbook.md` — operational commands, health checks, troubleshooting

## Windows

Every bash script in `scripts/` that developers run has a PowerShell twin (`setup-local-env.ps1`, `cognito-local-signup.ps1`; Windows PowerShell 5.1 and 7+) that writes byte-identical formats (UTF-8 without BOM, LF). Keep the pairs in sync. `.gitattributes` forces LF on `*.sh`: with `core.autocrlf=true` they would otherwise be checked out with CRLF and fail inside the containers that run them (`moto-init.sh`, LocalStack `ready.d`).

## Custom Instructions

- Do not suppress warnings; format code per `.editorconfig`
- Always search for **agents** and **skills** to help implement tasks
