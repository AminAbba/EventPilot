using EventPilot.Application.Common.Exceptions;
using EventPilot.Application.Events;
using EventPilot.Application.Events.Dtos;
using EventPilot.Application.Registrations.Common.Exceptions;
using EventPilot.Domain.Entities;
using FluentValidation;
using Xunit;

namespace EventPilot.Tests;

// Pure business rules behind PUT /api/workspaces/{workspaceId}/events/{eventId}: no database, runs in milliseconds.
[Trait("Category", "Unit")]
public sealed class EventManagementRulesTests
{
    private const WorkspaceRole Owner = WorkspaceRole.Owner;

    [Theory]
    [InlineData(EventStatus.Draft, EventStatus.Draft)]
    [InlineData(EventStatus.Draft, EventStatus.Published)]
    [InlineData(EventStatus.Draft, EventStatus.Cancelled)]
    [InlineData(EventStatus.Published, EventStatus.Published)]
    [InlineData(EventStatus.Published, EventStatus.Cancelled)]
    [InlineData(EventStatus.Cancelled, EventStatus.Cancelled)]
    public void Allowed_status_transitions_apply_the_update(EventStatus current, EventStatus next)
    {
        var ev = Existing(current);
        EventManagementRules.ApplyUpdate(ev, Update(ev, next), confirmedCount: 0, Owner);
        Assert.Equal(next, ev.Status);
        Assert.Equal("New title", ev.Title);
    }

    [Theory]
    [InlineData(EventStatus.Published, EventStatus.Draft)]
    [InlineData(EventStatus.Cancelled, EventStatus.Draft)]
    [InlineData(EventStatus.Cancelled, EventStatus.Published)]
    public void Forbidden_status_transitions_leave_the_event_untouched(EventStatus current, EventStatus next)
    {
        var ev = Existing(current);
        Assert.Throws<BusinessRuleException>(() => EventManagementRules.ApplyUpdate(ev, Update(ev, next), 0, Owner));
        AssertUnchanged(ev, current);
    }

    [Fact]
    public void Omitted_status_and_category_keep_current_values_and_text_is_trimmed()
    {
        var ev = Existing(EventStatus.Published);
        EventManagementRules.ApplyUpdate(ev, Update(ev), 0, Owner);
        Assert.Equal(EventStatus.Published, ev.Status);
        Assert.Equal(EventCategory.Business, ev.Category);
        Assert.Equal("New title", ev.Title);
        Assert.Equal("New description", ev.Description);
        Assert.Equal("Berlin", ev.Location);
        Assert.Equal(20, ev.Capacity);
        Assert.Equal(15m, ev.Price);
    }

    [Fact]
    public void Supplied_category_replaces_the_current_one()
    {
        var ev = Existing(EventStatus.Draft);
        var dto = Update(ev);
        dto.Category = EventCategory.Sports;
        EventManagementRules.ApplyUpdate(ev, dto, 0, Owner);
        Assert.Equal(EventCategory.Sports, ev.Category);
    }

    [Fact]
    public void Ongoing_published_event_can_still_be_edited_without_rescheduling()
    {
        var ev = Existing(EventStatus.Published, startAt: DateTime.UtcNow.AddHours(-1));
        EventManagementRules.ApplyUpdate(ev, Update(ev), 0, Owner);
        Assert.Equal("New description", ev.Description);
    }

    [Theory]
    [InlineData(EventStatus.Draft)]     // Publishing a draft that starts in the past.
    [InlineData(EventStatus.Published)] // Moving a published event into the past.
    public void Publishing_or_rescheduling_requires_a_future_start(EventStatus current)
    {
        var ev = Existing(current);
        var dto = Update(ev, EventStatus.Published);
        dto.StartAt = DateTime.UtcNow.AddHours(-2);
        dto.EndAt = DateTime.UtcNow.AddHours(1);
        Assert.Throws<BusinessRuleException>(() => EventManagementRules.ApplyUpdate(ev, dto, 0, Owner));
        AssertUnchanged(ev, current);
    }

    [Theory]
    [InlineData(5, 5, true)]
    [InlineData(4, 5, false)]
    public void Capacity_cannot_drop_below_confirmed_registrations(int capacity, int confirmed, bool allowed)
    {
        var ev = Existing(EventStatus.Published);
        var dto = Update(ev);
        dto.Capacity = capacity;
        if (allowed)
        {
            EventManagementRules.ApplyUpdate(ev, dto, confirmed, Owner);
            Assert.Equal(capacity, ev.Capacity);
        }
        else
        {
            Assert.Throws<BusinessRuleException>(() => EventManagementRules.ApplyUpdate(ev, dto, confirmed, Owner));
            AssertUnchanged(ev, EventStatus.Published);
        }
    }

    [Fact]
    public void Stale_row_version_is_rejected_before_any_change()
    {
        var ev = Existing(EventStatus.Draft);
        var dto = Update(ev, EventStatus.Published);
        dto.RowVersion = [9, 9, 9, 9, 9, 9, 9, 9];
        Assert.Throws<BusinessRuleException>(() => EventManagementRules.ApplyUpdate(ev, dto, 0, Owner));
        AssertUnchanged(ev, EventStatus.Draft);
    }

    [Fact]
    public void Invalid_payload_is_rejected_by_validation_before_any_change()
    {
        var ev = Existing(EventStatus.Draft);
        var dto = Update(ev);
        dto.Capacity = 0;
        Assert.Throws<ValidationException>(() => EventManagementRules.ApplyUpdate(ev, dto, 0, Owner));
        AssertUnchanged(ev, EventStatus.Draft);
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner)]
    [InlineData(WorkspaceRole.Admin)]
    [InlineData(WorkspaceRole.Organizer)]
    public void Owners_admins_and_organizers_can_edit_any_workspace_event(WorkspaceRole role)
    {
        var ev = Existing(EventStatus.Draft);
        EventManagementRules.ApplyUpdate(ev, Update(ev), 0, role);
        Assert.Equal("New title", ev.Title);
    }

    [Fact]
    public void Viewer_is_forbidden()
    {
        var ev = Existing(EventStatus.Draft);
        Assert.Throws<ForbiddenException>(() => EventManagementRules.ApplyUpdate(ev, Update(ev), 0, WorkspaceRole.Viewer));
        AssertUnchanged(ev, EventStatus.Draft);
    }

    private static Event Existing(EventStatus status, DateTime? startAt = null)
    {
        var start = startAt ?? DateTime.UtcNow.AddDays(5);
        return new Event
        {
            Id = Guid.NewGuid(), OrganizerUserId = 1, Title = "Old", Description = "Old", Location = "Old",
            Capacity = 10, Price = 0, Status = status, Category = EventCategory.Business,
            StartAt = start, EndAt = start.AddHours(2), RowVersion = [1, 2, 3, 4, 5, 6, 7, 8]
        };
    }

    private static UpdateEventDto Update(Event ev, EventStatus? status = null) => new()
    {
        Title = "  New title  ", Description = " New description ", Location = " Berlin ",
        Capacity = 20, Price = 15, StartAt = ev.StartAt, EndAt = ev.EndAt,
        Status = status, RowVersion = [.. ev.RowVersion]
    };

    private static void AssertUnchanged(Event ev, EventStatus status)
    {
        Assert.Equal(status, ev.Status);
        Assert.Equal("Old", ev.Title);
        Assert.Equal(10, ev.Capacity);
    }
}
