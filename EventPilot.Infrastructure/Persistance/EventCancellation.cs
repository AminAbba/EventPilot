using EventPilot.Domain.Entities;
using EventPilot.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EventPilot.Infrastructure.Persistence;

internal static class EventCancellation
{
    // Cancels the workspaces' events that have not ended (draft, published or ongoing) together with their
    // active registrations. Ended events stay as history. Call inside the caller's transaction.
    public static async Task<int> CancelUnendedEventsAsync(EventPilotDbContext db, IReadOnlyCollection<Guid> workspaceIds,
        DateTime now, CancellationToken ct)
    {
        if (workspaceIds.Count == 0) return 0;
        var ids = await db.Events
            .Where(x => workspaceIds.Contains(x.WorkspaceId) && x.Status != EventStatus.Cancelled && x.EndAt > now)
            .Select(x => x.Id).ToListAsync(ct);
        var cancelled = 0;
        // A stable order keeps concurrent cancellations from deadlocking each other.
        foreach (var eventId in ids.Order())
            if (await CancelEventAsync(db, eventId, ct)) cancelled++;
        return cancelled;
    }

    // Like every seat change, writes the event row first; the write also advances the rowversion,
    // so versioned cache entries for the event stop being served.
    public static async Task<bool> CancelEventAsync(EventPilotDbContext db, Guid eventId, CancellationToken ct)
    {
        var locked = await db.Events.Where(x => x.Id == eventId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, EventStatus.Cancelled), ct);
        if (locked != 1) return false; // Deleted concurrently; deleting an event already cancels its registrations.
        await db.Registrations.Where(x => x.EventId == eventId && x.Status != RegistrationStatus.Cancelled)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RegistrationStatus.Cancelled), ct);
        return true;
    }
}
