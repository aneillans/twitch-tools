using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TwitchTools.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAltstreamIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AltstreamBotToken",
                table: "Streamers",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AltstreamChannel",
                table: "Streamers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AltstreamStreamKey",
                table: "Streamers",
                type: "character varying(1024)",
                maxLength: 1024,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CrossPostToAltstreamTemplate",
                table: "Streamers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Streamers_AltstreamChannel",
                table: "Streamers",
                column: "AltstreamChannel",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Streamers_AltstreamChannel",
                table: "Streamers");

            migrationBuilder.DropColumn(
                name: "AltstreamBotToken",
                table: "Streamers");

            migrationBuilder.DropColumn(
                name: "AltstreamChannel",
                table: "Streamers");

            migrationBuilder.DropColumn(
                name: "AltstreamStreamKey",
                table: "Streamers");

            migrationBuilder.DropColumn(
                name: "CrossPostToAltstreamTemplate",
                table: "Streamers");
        }
    }
}
