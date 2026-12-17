# EventPilot

Event discovery, event management, and seat registration API built with .NET 10,
Clean Architecture, MediatR, EF Core/SQL Server, Identity JWT, and xUnit.

The MVP focuses on API correctness and Swagger workflows. It includes optimistic
capacity concurrency, ownership checks, registration history, structured Serilog
logs, OpenTelemetry traces/metrics, health checks, and optional Redis event caching.
EventPilot.Web is a pure JSON API. The user interface is a separate React + TypeScript
frontend that calls the API cross-origin. Payments are outside the current scope.

## Documentation

- [Documentation, workspaces and roles](documentation.md): access rules, workspace roles and invitations.
- [Complete project handbook](docs/PROJECT-HANDBOOK.md): architecture, business rules,
  API contracts, setup, security, caching, observability, testing, and manual release guidance.

## Quick start

Install the .NET 10 SDK and SQL Server. From the repository root:

```powershell
dotnet restore EventPilot.slnx
$eventPilotKey = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet user-secrets set "Jwt:Key" "$eventPilotKey" --project EventPilot.Web
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=.;Database=EventPilotDb;Integrated Security=true;TrustServerCertificate=true" --project EventPilot.Web
dotnet tool install dotnet-ef --tool-path .tools --version 10.0.16
.\.tools\dotnet-ef database update --project EventPilot.Infrastructure --startup-project EventPilot.Web
dotnet dev-certs https --trust
dotnet run --project EventPilot.Web --launch-profile https
```

If `.tools` already contains dotnet-ef, omit installation. Open
`https://localhost:7287/swagger`, register, log in, and paste the returned access
token into Authorize. Readiness is at `/health/ready` and liveness at `/health/live`.

New accounts have the User role, which is enough to discover events and register.
To create and manage events, call `POST /api/workspaces` with `{ "name": "My team" }`: you
become the workspace's Owner. Manage its events under `/api/workspaces/{workspaceId}/events`
and invite teammates as Admin, Organizer or Viewer with
`POST /api/workspaces/{workspaceId}/invitations`. Workspace roles are checked on every request,
so no new login is needed after a role change. The `AddWorkspaces` migration gives every
existing event owner a personal workspace containing their events and retires the old
Organizer role; affected accounts must log in again.

Keep secrets outside source control. Signing/SMTP credentials previously committed
to repository history must remain rotated; removing a value from appsettings does
not remove its history. Live SMTP verification is deferred. The API can run without
Redis or an OTLP collector; enable them as described in the handbook.

## Frontend

The React + TypeScript app lives outside this solution. Two settings connect the API to it:

| Setting | Purpose | Development default |
|---|---|---|
| `Frontend:BaseUrl` | Required. Base URL of the React app; password-reset emails link to `<base>/reset-password?email=...&token=...` | `http://localhost:5173/` |
| `Cors:AllowedOrigins` | Browser origins allowed to call the API, e.g. `["https://app.example.com"]`. Exact origins only: wildcards, paths and credentials are rejected at startup. Empty means no cross-origin access | `["http://localhost:5173"]` (Vite) |

Outside Development, set both explicitly, for example with `Frontend__BaseUrl` and
`Cors__AllowedOrigins__0`. The API authenticates with Bearer tokens only, so the CORS
policy does not allow credentials (cookies).

## Build and test

```powershell
dotnet build EventPilot.slnx --no-restore
dotnet test EventPilot.Tests/EventPilot.Tests.csproj --no-restore
# Fast feedback without SQL Server: business rules, validators, guards, error mapping.
dotnet test EventPilot.Tests/EventPilot.Tests.csproj --no-restore --filter Category=Unit
```

SQL tests migrate one disposable database per run and reset it between tests with Respawn. Override the SQL connection with
`EVENTPILOT_TEST_SQL`. Set `EVENTPILOT_TEST_REDIS` to include the real Redis test;
otherwise that test is explicitly skipped. Provision the test services manually.

## Optional local services

On a machine with Docker:

```powershell
docker compose -f ops/compose.yml up -d
$env:Cache__Enabled = "true"
$env:ConnectionStrings__Redis = "localhost:6379"
$env:Telemetry__OtlpEndpoint = "http://localhost:4317"
```

Redis and the local telemetry dashboard bind only to loopback. The dashboard UI
is available at `http://localhost:18888`. These containers are development helpers,
not a production deployment.

## Demo data

```powershell
dotnet run --project EventPilot.Web --launch-profile http -- --seed
```

Development-only seeding applies migrations and populates an empty database with
100 users, 250 upcoming published events, and demo registrations. It skips an
already-populated database and exits without starting the server.

Each demo organizer owns a workspace with its events; organizer01's workspace also has
organizer02 (Admin), organizer03 (Organizer) and attendee01 (Viewer) as members.
Demo accounts: `organizer01@example.com`–`organizer10@example.com` and
`attendee01@example.com`–`attendee90@example.com`. Demo password: `EventPilot2026!`.
Do not use demo accounts or seeding in production.

## Releases

Build, test, publish, and deploy manually using the handbook's release procedure.
Continuous integration runs in GitHub Actions (`.github/workflows/ci.yml`) on every push to
`master` and every pull request: a Release build with warnings as errors, the unit tests, then
the integration tests against SQL Server and Redis service containers. Test results are uploaded
as a `test-results` artifact. CI does not deploy; releases remain manual.
