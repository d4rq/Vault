using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vault.Api.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class BearerSessionsAndAppRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppRoles",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    SubjectType = table.Column<string>(type: "TEXT", nullable: false),
                    RoleId = table.Column<string>(type: "TEXT", nullable: false),
                    TokenTtlSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppRoles", x => x.Name);
                    table.ForeignKey(
                        name: "FK_AppRoles_Subjects_SubjectType_Name",
                        columns: x => new { x.SubjectType, x.Name },
                        principalTable: "Subjects",
                        principalColumns: new[] { "Type", "Name" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Sessions",
                columns: table => new
                {
                    TokenHash = table.Column<string>(type: "TEXT", nullable: false),
                    SubjectType = table.Column<string>(type: "TEXT", nullable: false),
                    SubjectName = table.Column<string>(type: "TEXT", nullable: false),
                    Method = table.Column<int>(type: "INTEGER", nullable: false),
                    ExpiresAtTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedAtTicks = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sessions", x => x.TokenHash);
                    table.ForeignKey(
                        name: "FK_Sessions_Subjects_SubjectType_SubjectName",
                        columns: x => new { x.SubjectType, x.SubjectName },
                        principalTable: "Subjects",
                        principalColumns: new[] { "Type", "Name" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AppRoleSecretIds",
                columns: table => new
                {
                    Accessor = table.Column<Guid>(type: "TEXT", nullable: false),
                    RoleName = table.Column<string>(type: "TEXT", nullable: false),
                    Hash = table.Column<string>(type: "TEXT", nullable: false),
                    ExpiresAtTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    RemainingUses = table.Column<int>(type: "INTEGER", nullable: false),
                    RevokedAtTicks = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppRoleSecretIds", x => x.Accessor);
                    table.ForeignKey(
                        name: "FK_AppRoleSecretIds_AppRoles_RoleName",
                        column: x => x.RoleName,
                        principalTable: "AppRoles",
                        principalColumn: "Name",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppRoles_RoleId",
                table: "AppRoles",
                column: "RoleId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppRoles_SubjectType_Name",
                table: "AppRoles",
                columns: new[] { "SubjectType", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_AppRoleSecretIds_Hash",
                table: "AppRoleSecretIds",
                column: "Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AppRoleSecretIds_RoleName",
                table: "AppRoleSecretIds",
                column: "RoleName");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_SubjectType_SubjectName",
                table: "Sessions",
                columns: new[] { "SubjectType", "SubjectName" });
            // Legacy hashes are SHA-256 of the hexadecimal portion of user.<credential>.
            migrationBuilder.Sql("""
                INSERT INTO "Sessions" ("TokenHash", "SubjectType", "SubjectName", "Method")
                SELECT "TokenHash", "Type", "Name", 0 FROM "Subjects"
                WHERE "Type" = 'user' AND "TokenHash" IS NOT NULL;
                """);

            migrationBuilder.DropIndex(name: "IX_Subjects_TokenHash", table: "Subjects");
            // Drop the column in place so the old ACL foreign keys and rows stay intact.
            migrationBuilder.Sql("""ALTER TABLE "Subjects" DROP COLUMN "TokenHash";""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Restore a pre-migration snapshot to downgrade session storage.");
    }
}
