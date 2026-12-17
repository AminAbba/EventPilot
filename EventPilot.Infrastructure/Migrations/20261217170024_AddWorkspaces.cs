using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EventPilot.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WorkspaceId",
                table: "Events",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "Workspaces",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Workspaces", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceInvitations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    NormalizedEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    TokenHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    InvitedByUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AcceptedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    AcceptedByUserId = table.Column<int>(type: "int", nullable: true),
                    RevokedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceInvitations", x => x.Id);
                    table.CheckConstraint("CK_WorkspaceInvitations_Role", "[Role] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_WorkspaceInvitations_AspNetUsers_AcceptedByUserId",
                        column: x => x.AcceptedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkspaceInvitations_AspNetUsers_InvitedByUserId",
                        column: x => x.InvitedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkspaceInvitations_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkspaceMembers",
                columns: table => new
                {
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    JoinedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkspaceMembers", x => new { x.WorkspaceId, x.UserId });
                    table.CheckConstraint("CK_WorkspaceMembers_Role", "[Role] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_WorkspaceMembers_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkspaceMembers_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Events_WorkspaceId",
                table: "Events",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceInvitations_AcceptedByUserId",
                table: "WorkspaceInvitations",
                column: "AcceptedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceInvitations_InvitedByUserId",
                table: "WorkspaceInvitations",
                column: "InvitedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceInvitations_Pending",
                table: "WorkspaceInvitations",
                columns: new[] { "WorkspaceId", "NormalizedEmail" },
                unique: true,
                filter: "[AcceptedAt] IS NULL AND [RevokedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceInvitations_TokenHash",
                table: "WorkspaceInvitations",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceMembers_SingleOwner",
                table: "WorkspaceMembers",
                column: "WorkspaceId",
                unique: true,
                filter: "[Role] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_WorkspaceMembers_UserId",
                table: "WorkspaceMembers",
                column: "UserId");

            // Every account that has ever organized an event (deleted events included) gets a personal
            // workspace as its Owner, and its events move there. A deleted owner's workspace is deleted too.
            // Then the global Organizer role is retired: workspace roles replace it. Accounts that lose the
            // role get new security stamps, so they log in again and receive tokens without it.
            migrationBuilder.Sql("""
                DECLARE @Now datetime2 = SYSUTCDATETIME();
                DECLARE @Owners TABLE ([UserId] int PRIMARY KEY, [WorkspaceId] uniqueidentifier NOT NULL);
                INSERT INTO @Owners ([UserId], [WorkspaceId])
                SELECT o.[OrganizerUserId], NEWID() FROM (SELECT DISTINCT [OrganizerUserId] FROM [Events]) o;

                INSERT INTO [Workspaces] ([Id], [Name], [CreatedAt], [IsDeleted], [DeletedAt])
                SELECT o.[WorkspaceId],
                       LEFT(COALESCE(NULLIF(LTRIM(RTRIM(u.[FirstName])), N''), N'My') + N'''s workspace', 100),
                       @Now, u.[IsDeleted], CASE WHEN u.[IsDeleted] = 1 THEN COALESCE(u.[DeletedAt], @Now) END
                FROM @Owners o JOIN [AspNetUsers] u ON u.[Id] = o.[UserId];

                INSERT INTO [WorkspaceMembers] ([WorkspaceId], [UserId], [Role], [JoinedAt])
                SELECT o.[WorkspaceId], o.[UserId], 0, @Now FROM @Owners o;

                UPDATE e SET [WorkspaceId] = o.[WorkspaceId]
                FROM [Events] e JOIN @Owners o ON o.[UserId] = e.[OrganizerUserId];

                DECLARE @OrganizerRoleId int = (SELECT [Id] FROM [AspNetRoles] WHERE [NormalizedName] = N'ORGANIZER');
                IF @OrganizerRoleId IS NOT NULL
                BEGIN
                    UPDATE u SET [SecurityStamp] = CONVERT(nvarchar(36), NEWID()),
                                 [ConcurrencyStamp] = CONVERT(nvarchar(36), NEWID())
                    FROM [AspNetUsers] u
                    WHERE EXISTS (SELECT 1 FROM [AspNetUserRoles] ur WHERE ur.[UserId] = u.[Id] AND ur.[RoleId] = @OrganizerRoleId);
                    DELETE FROM [AspNetUserRoles] WHERE [RoleId] = @OrganizerRoleId;
                    DELETE FROM [AspNetRoleClaims] WHERE [RoleId] = @OrganizerRoleId;
                    DELETE FROM [AspNetRoles] WHERE [Id] = @OrganizerRoleId;
                END
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_Events_Workspaces_WorkspaceId",
                table: "Events",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The Organizer role and its memberships were removed, and events were moved into workspaces.
            throw new NotSupportedException("Workspaces cannot be safely reversed automatically. Use a reviewed data migration or restore a backup.");
        }
    }
}
