using EventPilot.Domain.Entities;
using EventPilot.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace EventPilot.Infrastructure.Persistence
{
    public class EventPilotDbContext : IdentityDbContext<ApplicationUser , IdentityRole<int> , int>
    {
        public EventPilotDbContext(DbContextOptions<EventPilotDbContext> options)
            : base(options) { }

        public DbSet<Event> Events => Set<Event>();
        public DbSet<Registration> Registrations => Set<Registration>();
        public DbSet<Workspace> Workspaces => Set<Workspace>();
        public DbSet<WorkspaceMember> WorkspaceMembers => Set<WorkspaceMember>();
        public DbSet<WorkspaceInvitation> WorkspaceInvitations => Set<WorkspaceInvitation>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // datetime2 does not preserve DateTime.Kind.
            var utc = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
                value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
                value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(x => x.GetProperties()))
                if (property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTime?))
                    property.SetValueConverter(utc);

            modelBuilder.Entity<Event>(e =>
            {
                e.Property(x => x.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
                e.Property(x => x.Title).HasMaxLength(100);
                e.Property(x => x.Description).HasMaxLength(1000).IsRequired();
                e.Property(x => x.Location).HasMaxLength(50);
                e.Property(x => x.Price).HasPrecision(18, 2);
                e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OrganizerUserId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => x.WorkspaceId);
                e.ToTable("Events", table =>
                {
                    table.HasCheckConstraint("CK_Events_Capacity", "[Capacity] > 0");
                    table.HasCheckConstraint("CK_Events_Price", "[Price] >= 0");
                    table.HasCheckConstraint("CK_Events_Dates", "[EndAt] > [StartAt]");
                    table.HasCheckConstraint("CK_Events_Status", "[Status] IN (0, 1, 2)");
                    table.HasCheckConstraint("CK_Events_Category", "[Category] BETWEEN 0 AND 17");
                });
            });
            // Deleted workspaces are filtered explicitly in queries rather than by a global filter, because
            // their ended events stay public history and their rows must remain reachable.
            modelBuilder.Entity<Workspace>(w =>
            {
                w.ToTable("Workspaces");
                w.Property(x => x.Name).HasMaxLength(100);
            });
            modelBuilder.Entity<WorkspaceMember>(m =>
            {
                m.ToTable("WorkspaceMembers", table =>
                    table.HasCheckConstraint("CK_WorkspaceMembers_Role", "[Role] BETWEEN 0 AND 3"));
                m.HasKey(x => new { x.WorkspaceId, x.UserId });
                m.HasOne(x => x.Workspace).WithMany(x => x.Members).HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
                m.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
                m.HasIndex(x => x.UserId);
                // Exactly one Owner per workspace; ownership transfer demotes before it promotes.
                m.HasIndex(x => x.WorkspaceId, "IX_WorkspaceMembers_SingleOwner").IsUnique().HasFilter("[Role] = 0");
            });
            modelBuilder.Entity<WorkspaceInvitation>(i =>
            {
                i.ToTable("WorkspaceInvitations", table =>
                    table.HasCheckConstraint("CK_WorkspaceInvitations_Role", "[Role] BETWEEN 1 AND 3"));
                i.Property(x => x.Email).HasMaxLength(256);
                i.Property(x => x.NormalizedEmail).HasMaxLength(256);
                i.Property(x => x.TokenHash).HasMaxLength(32).IsFixedLength();
                i.HasIndex(x => x.TokenHash).IsUnique();
                // At most one pending invitation per email and workspace.
                i.HasIndex(x => new { x.WorkspaceId, x.NormalizedEmail }, "IX_WorkspaceInvitations_Pending")
                    .IsUnique().HasFilter("[AcceptedAt] IS NULL AND [RevokedAt] IS NULL");
                i.HasOne(x => x.Workspace).WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
                i.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.InvitedByUserId).OnDelete(DeleteBehavior.Restrict);
                i.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AcceptedByUserId).OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<ApplicationUser>(u =>
            {
                u.Property(x => x.FirstName).HasMaxLength(100);
                u.Property(x => x.LastName).HasMaxLength(100);
                u.Property(x => x.PhoneNumber).HasMaxLength(30);

                u.Property(x => x.IsDeleted)
                    .IsRequired()
                    .HasDefaultValue(false);

                u.HasQueryFilter(x => !x.IsDeleted);

                u.HasIndex(x => x.NormalizedUserName)
                    .HasDatabaseName("UserNameIndex")
                    .IsUnique()
                    .HasFilter("[IsDeleted] = 0 AND [NormalizedUserName] IS NOT NULL");

                u.HasIndex(x => x.NormalizedEmail)
                    .HasDatabaseName("EmailIndex")
                    .IsUnique()
                    .HasFilter("[IsDeleted] = 0 AND [NormalizedEmail] IS NOT NULL");
            });

            modelBuilder.Entity<Event>()
                .Property(x => x.RowVersion)
                .IsRowVersion();

            modelBuilder.Entity<Event>()
            .HasQueryFilter(x => !x.IsDeleted);

            modelBuilder.Entity<Registration>(r =>
                {
                    r.ToTable("Registrations");
                    r.HasKey(x => x.Id);

                    r.Property(x => x.RegisteredAt).IsRequired();
                    r.Property(x => x.PaidAmount).HasPrecision(18, 2);

                    r.HasOne(x => x.Event)
                        .WithMany(e => e.Registrations)
                        .HasForeignKey(x => x.EventId)
                        .OnDelete(DeleteBehavior.Cascade);

                    r.HasOne<ApplicationUser>()
                        .WithMany()
                        .HasForeignKey(x => x.UserId)
                        .OnDelete(DeleteBehavior.Restrict);

                    r.HasIndex(x => new { x.EventId, x.UserId }).IsUnique();

                });
        }
    }
}
