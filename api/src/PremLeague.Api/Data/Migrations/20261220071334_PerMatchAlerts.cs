using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PremLeague.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PerMatchAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Leagues",
                table: "PushSubscriptions",
                type: "character varying(220)",
                maxLength: 220,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Matches",
                table: "PushSubscriptions",
                type: "character varying(1200)",
                maxLength: 1200,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Leagues",
                table: "PushSubscriptions");

            migrationBuilder.DropColumn(
                name: "Matches",
                table: "PushSubscriptions");
        }
    }
}
