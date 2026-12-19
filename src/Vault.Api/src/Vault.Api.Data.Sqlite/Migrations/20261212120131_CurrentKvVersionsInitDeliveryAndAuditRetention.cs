using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vault.Api.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class CurrentKvVersionsInitDeliveryAndAuditRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InitSharePackages",
                columns: table => new
                {
                    RecipientId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RetrievalHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                    AcknowledgementHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Ciphertext = table.Column<byte[]>(type: "BLOB", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InitSharePackages", x => x.RecipientId);
                });

            migrationBuilder.CreateTable(
                name: "KvCurrentVersions",
                columns: table => new
                {
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KvCurrentVersions", x => x.Path);
                    table.ForeignKey(
                        name: "FK_KvCurrentVersions_KvSecretVersions_Path_Version",
                        columns: x => new { x.Path, x.Version },
                        principalTable: "KvSecretVersions",
                        principalColumns: new[] { "Path", "Version" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_Time",
                table: "AuditEvents",
                column: "Time");

            migrationBuilder.CreateIndex(
                name: "IX_KvCurrentVersions_Path_Version",
                table: "KvCurrentVersions",
                columns: new[] { "Path", "Version" });

            migrationBuilder.Sql("""
                INSERT INTO KvCurrentVersions (Path, Version)
                SELECT Path, MAX(Version) FROM KvSecretVersions GROUP BY Path
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InitSharePackages");

            migrationBuilder.DropTable(
                name: "KvCurrentVersions");

            migrationBuilder.DropIndex(
                name: "IX_AuditEvents_Time",
                table: "AuditEvents");
        }
    }
}
