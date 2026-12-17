using EventPilot.Application.Abstractions.Auth;
using EventPilot.Domain.Entities;
using FluentValidation;
using MediatR;

namespace EventPilot.Application.Workspaces;

public sealed record WorkspaceNameRequest(string Name);
public sealed record TransferOwnershipRequest(int UserId);
public sealed record WorkspaceDeletionResult(int EventsCancelled);

// Any signed-in user can create a workspace and becomes its Owner.
public sealed record CreateWorkspaceCommand(string Name) : IRequest<Guid>;
public sealed record RenameWorkspaceCommand(Guid WorkspaceId, string Name) : IRequest;
public sealed record DeleteWorkspaceCommand(Guid WorkspaceId) : IRequest<WorkspaceDeletionResult>;
public sealed record TransferOwnershipCommand(Guid WorkspaceId, int NewOwnerUserId) : IRequest;
public sealed record ListMyWorkspacesQuery : IRequest<IReadOnlyList<WorkspaceDto>>;
public sealed record GetWorkspaceQuery(Guid WorkspaceId) : IRequest<WorkspaceDto>;

public sealed class CreateWorkspaceCommandValidator : AbstractValidator<CreateWorkspaceCommand>
{
    public CreateWorkspaceCommandValidator() => RuleFor(x => x.Name).Must(x => !string.IsNullOrWhiteSpace(x))
        .WithMessage("Name is required.").MaximumLength(100);
}

public sealed class RenameWorkspaceCommandValidator : AbstractValidator<RenameWorkspaceCommand>
{
    public RenameWorkspaceCommandValidator() => RuleFor(x => x.Name).Must(x => !string.IsNullOrWhiteSpace(x))
        .WithMessage("Name is required.").MaximumLength(100);
}

public sealed class TransferOwnershipCommandValidator : AbstractValidator<TransferOwnershipCommand>
{
    public TransferOwnershipCommandValidator() => RuleFor(x => x.NewOwnerUserId).GreaterThan(0);
}

public sealed class CreateWorkspaceHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<CreateWorkspaceCommand, Guid>
{
    public Task<Guid> Handle(CreateWorkspaceCommand request, CancellationToken ct) =>
        workspaces.CreateAsync(request.Name.Trim(), currentUser.RequireUserId(), ct);
}

public sealed class RenameWorkspaceHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<RenameWorkspaceCommand>
{
    public async Task Handle(RenameWorkspaceCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Admin, ct);
        await workspaces.RenameAsync(request.WorkspaceId, request.Name.Trim(), ct);
    }
}

public sealed class DeleteWorkspaceHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<DeleteWorkspaceCommand, WorkspaceDeletionResult>
{
    public async Task<WorkspaceDeletionResult> Handle(DeleteWorkspaceCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Owner, ct);
        return new(await workspaces.DeleteAsync(request.WorkspaceId, ct));
    }
}

public sealed class TransferOwnershipHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<TransferOwnershipCommand>
{
    public async Task Handle(TransferOwnershipCommand request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Owner, ct);
        if (request.NewOwnerUserId == userId)
            throw new ValidationException("You already own this workspace.");
        await workspaces.TransferOwnershipAsync(request.WorkspaceId, userId, request.NewOwnerUserId, ct);
    }
}

public sealed class ListMyWorkspacesHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<ListMyWorkspacesQuery, IReadOnlyList<WorkspaceDto>>
{
    public Task<IReadOnlyList<WorkspaceDto>> Handle(ListMyWorkspacesQuery request, CancellationToken ct) =>
        workspaces.ListForUserAsync(currentUser.RequireUserId(), ct);
}

public sealed class GetWorkspaceHandler(IWorkspaceRepository workspaces, ICurrentUser currentUser)
    : IRequestHandler<GetWorkspaceQuery, WorkspaceDto>
{
    public async Task<WorkspaceDto> Handle(GetWorkspaceQuery request, CancellationToken ct)
    {
        var userId = currentUser.RequireUserId();
        await WorkspaceAccess.RequireAsync(workspaces, request.WorkspaceId, userId, WorkspaceRole.Viewer, ct);
        return await workspaces.GetAsync(request.WorkspaceId, userId, ct);
    }
}
