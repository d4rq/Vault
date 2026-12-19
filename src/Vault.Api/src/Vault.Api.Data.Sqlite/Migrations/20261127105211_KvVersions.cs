using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vault.Api.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class KvVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KvSecretVersions",
                columns: table => new
                {
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    Ciphertext = table.Column<byte[]>(type: "BLOB", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DeletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    DestroyedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KvSecretVersions", x => new { x.Path, x.Version });
                    table.CheckConstraint("CK_KvSecretVersions_Ciphertext", "(DestroyedAt IS NULL AND Ciphertext IS NOT NULL) OR (DestroyedAt IS NOT NULL AND Ciphertext IS NULL)");
                    table.CheckConstraint("CK_KvSecretVersions_Version", "Version > 0");
                });

            migrationBuilder.Sql("""
                INSERT INTO KvSecretVersions (Path, Version, Ciphertext, DeletedAt)
                SELECT Path, 1, Ciphertext, DeletedAt FROM KvSecrets;
                """);
            migrationBuilder.DropTable(name: "KvSecrets");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Older binaries cannot authenticate ciphertext for versions beyond v1 or preserve destruction markers.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE KvVersionsDowngradeGuard (Unsupported INTEGER CHECK (Unsupported = 0));
                INSERT INTO KvVersionsDowngradeGuard SELECT 1 FROM KvSecretVersions
                    WHERE Version > 1 OR DestroyedAt IS NOT NULL LIMIT 1;
                DROP TABLE KvVersionsDowngradeGuard;
                """);

            migrationBuilder.CreateTable(
                name: "KvSecrets",
                columns: table => new
                {
                    Path = table.Column<string>(type: "TEXT", nullable: false),
                    Ciphertext = table.Column<byte[]>(type: "BLOB", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KvSecrets", x => x.Path);
                });

            migrationBuilder.Sql("""
                INSERT INTO KvSecrets (Path, Ciphertext, DeletedAt)
                SELECT Path, Ciphertext, DeletedAt FROM KvSecretVersions;
                """);
            migrationBuilder.DropTable(name: "KvSecretVersions");
        }
    }
}
