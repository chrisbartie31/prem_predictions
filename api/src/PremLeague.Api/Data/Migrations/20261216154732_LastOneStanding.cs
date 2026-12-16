using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PremLeague.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LastOneStanding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LastOneStandingPicks",
                columns: table => new
                {
                    LeagueId = table.Column<int>(type: "integer", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Gameweek = table.Column<int>(type: "integer", nullable: false),
                    Team = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LastOneStandingPicks", x => new { x.LeagueId, x.UserId, x.Gameweek });
                    table.ForeignKey(
                        name: "FK_LastOneStandingPicks_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LastOneStandingPicks_Leagues_LeagueId",
                        column: x => x.LeagueId,
                        principalTable: "Leagues",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LastOneStandingPicks_UserId",
                table: "LastOneStandingPicks",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LastOneStandingPicks");
        }
    }
}
