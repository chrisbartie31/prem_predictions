using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PremLeague.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LineupAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Lineups",
                table: "PushSubscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: true); // people already subscribed get line-ups too
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Lineups",
                table: "PushSubscriptions");
        }
    }
}
