# EventPilot API Documentation

EventPilot is a .NET 10 API for event discovery, event management, and seat registration.
The MVP uses Clean Architecture, MediatR, FluentValidation, SQL Server/EF Core,
ASP.NET Core Identity and JWT, xUnit, Serilog, OpenTelemetry, and optional Redis caching.

The API serves JSON only. The user interface is a separate React + TypeScript app that
calls the API cross-origin with Bearer tokens. Configure it with `Frontend:BaseUrl`
(where password-reset emails link, `<base>/reset-password`) and `Cors:AllowedOrigins`
(exact browser origins allowed to call the API; Development allows the Vite dev server
at `http://localhost:5173`). See the README's Frontend section for details.

The [complete project handbook](docs/PROJECT-HANDBOOK.md) covers architecture, entities,
business rules, all API endpoints, configuration, concurrency, caching, monitoring,
testing, and manual releases.

## Workspaces and roles

Event management is organized in **workspaces**: an organization's private space, like a
company account. A workspace has a team of members, each with one workspace role, and it
owns its events. Every account still has the single Identity role **User**, which covers
browsing, registering for events and managing your own profile. Attendees never need a
workspace. The former global Organizer role and its self-service enrollment endpoint were
retired: workspace roles replace them.

| Workspace role | Permissions |
|---|---|
| Owner (0) | Everything below, plus deleting the workspace and transferring ownership. Exactly one per workspace |
| Admin (1) | Rename the workspace, invite members, change roles and remove members (never the Owner), plus everything below |
| Organizer (2) | Create, edit and delete **any** event of the workspace, plus everything below |
| Viewer (3) | Read the workspace, its members, all its events (drafts included) and their attendee lists |

A user can belong to several workspaces, with one role in each. Any signed-in user can
create a workspace (`POST /api/workspaces`) and becomes its Owner.

### How requests are authorized

The workspace is part of the URL, for example `/api/workspaces/{workspaceId}/events`.
On every request the API reads the caller's membership from SQL Server; it is not in the
JWT, so a role change, removal or new membership applies to the next request without a
new login.

- Missing or invalid authentication returns 401.
- A caller who is not a member of the workspace (or whose workspace was deleted) gets 404,
  so a workspace's existence is not revealed to outsiders.
- A member whose role is too low gets 403.
- An event is reachable for management only through its own workspace; another
  workspace's ID returns 404.

Public discovery (`GET /api/events`) and published event details stay global and anonymous.
Drafts and cancelled events are visible in details only to members of the event's workspace.
Event creation records the creating account in `Event.OrganizerUserId` for history, but
management rights come only from the workspace role.

### Members and ownership

- `GET /api/workspaces/{id}/members` lists members (any member).
- `PATCH /api/workspaces/{id}/members/{userId}` with `{ "role": 1|2|3 }` changes a role
  (Owner/Admin). The Owner's role cannot be changed this way, and nobody can be made Owner.
- `DELETE /api/workspaces/{id}/members/{userId}` removes a member (Owner/Admin, never the
  Owner). Any member except the Owner can remove themself to leave the workspace.
- `POST /api/workspaces/{id}/ownership` with `{ "userId": n }` (Owner only) makes an existing
  member the Owner; the previous Owner becomes an Admin. The Owner cannot leave without this.
- `DELETE /api/workspaces/{id}` (Owner only) soft-deletes the workspace, revokes its pending
  invitations, and cancels its events that have not ended together with their registrations.

### Invitations

1. An Owner or Admin calls `POST /api/workspaces/{id}/invitations` with
   `{ "email": "...", "role": 1|2|3 }`. A new invitation replaces a pending one for the same
   address; inviting an existing member returns 409.
2. The invitee receives an email linking to the React app:
   `<Frontend:BaseUrl>/invitations/accept?token=...`. The token is single-use, expires after
   7 days, and only its SHA-256 hash is stored.
3. The invitee signs up first if they have no account, logs in **with the invited address**,
   and the frontend posts `{ "token": "..." }` to `POST /api/invitations/accept`. Another
   account gets 403; a used, revoked, expired or unknown token gets 400.

Owners and Admins can list pending invitations (`GET .../invitations`, expired ones flagged),
revoke them (`DELETE .../invitations/{invitationId}`) and resend them
(`POST .../invitations/{invitationId}/resend`), which issues a new link with a fresh expiry and
invalidates the old link. If the email cannot be delivered, the invitation is still created and
the response reports `emailSent: false`.

### Signup

Both `POST /api/auth/register` and the compatibility route `POST /api/users` assign User on
the server. Signup request fields such as `role`, `roles`, or `isOrganizer` grant nothing.
Account creation and default membership are committed together.

### JWT freshness

JWTs include Identity role claims (only User today). Each authenticated request checks the
token's security stamp and that its role claims match current SQL membership, so a removed
role cannot remain usable through an old JWT. Authentication and roles are not cached.

### Account deletion

`DELETE /api/users/me` with body `{ "password": "..." }` soft-deletes the caller's account
and revokes every session. Their confirmed seats in events that have not started are freed.
Workspaces they own **alone** are deleted, and those workspaces' events that have not ended are
cancelled with their registrations and disappear from discovery. Attendees still see them,
cancelled, in their own history. Their memberships of other workspaces are removed; events they
created in other workspaces stay with those workspaces. While they own a workspace that has
other members, deletion returns 409 until they transfer ownership. Past attendance and ended
events are kept as history. The email address can be used for a new signup afterwards.

### Existing data and deployment

Apply the `AddWorkspaces` migration before serving this version. It:

1. Creates a personal workspace ("<first name>'s workspace") for every account that has ever
   organized an event, soft-deleted events included, with that account as Owner.
2. Moves each of those accounts' events into their workspace.
3. Marks the workspace deleted when its owner's account is already deleted.
4. Removes the Organizer role and its memberships, and rotates the security stamps of the
   accounts that had it, so they log in again and receive tokens without it.

Its Down migration refuses to run, like `AddUserAndOrganizerRoles` before it: use a reviewed
data migration or a backup restore to roll back. Demo seeding gives each of the ten demo
organizers a workspace; organizer01's workspace also has organizer02 as Admin, organizer03
as Organizer and attendee01 as Viewer.

```powershell
.\.tools\dotnet-ef database update --project EventPilot.Infrastructure --startup-project EventPilot.Web
```

### Implementation map

| Component | Responsibility |
|---|---|
| `Domain/Entities/Workspace.cs` | Workspace, member, invitation and role model |
| `Application/Workspaces/WorkspaceAccess.cs` | Permission rules (404 for non-members, 403 for low roles) |
| `Application/Workspaces/*Commands.cs` | Workspace, member and invitation commands, queries and validators |
| `Infrastructure/Persistance/Repositories/WorkspaceRepository.cs` | Membership reads and serialized workspace writes |
| `Infrastructure/Identity/IdentityService.cs` | Signup, session revocation and account deletion |
| `Web/Controllers/WorkspacesController.cs`, `WorkspaceEventsController.cs`, `InvitationsController.cs` | Workspace API |
| `Web/Auth/JwtAccountValidation.cs` | Account, stamp, and current-role validation |
| `Infrastructure/Migrations/*_AddWorkspaces.cs` | Personal workspaces for existing organizers; Organizer role retired |
| `Tests/WorkspaceWorkflowTests.cs`, `Tests/WorkspaceAccessTests.cs` | Workspace, role, invitation, deletion and migration tests |

Paths in the map are relative to their corresponding EventPilot projects. See the
[handbook](docs/PROJECT-HANDBOOK.md) for the complete API and operational contract.
