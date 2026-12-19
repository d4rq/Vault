using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Vault.Api.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class CredentialCleanupIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Sessions_ExpiresAtTicks",
                table: "Sessions",
                column: "ExpiresAtTicks");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_RevokedAtTicks",
                table: "Sessions",
                column: "RevokedAtTicks");

            migrationBuilder.CreateIndex(
                name: "IX_AppRoleSecretIds_ExpiresAtTicks",
                table: "AppRoleSecretIds",
                column: "ExpiresAtTicks");

            migrationBuilder.CreateIndex(
                name: "IX_AppRoleSecretIds_RevokedAtTicks",
                table: "AppRoleSecretIds",
                column: "RevokedAtTicks");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Sessions_ExpiresAtTicks",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_Sessions_RevokedAtTicks",
                table: "Sessions");

            migrationBuilder.DropIndex(
                name: "IX_AppRoleSecretIds_ExpiresAtTicks",
                table: "AppRoleSecretIds");

            migrationBuilder.DropIndex(
                name: "IX_AppRoleSecretIds_RevokedAtTicks",
                table: "AppRoleSecretIds");
        }
    }
}
