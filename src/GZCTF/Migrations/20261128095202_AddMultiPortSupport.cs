using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GZCTF.Migrations
{
    /// <inheritdoc />
    public partial class AddMultiPortSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExposePorts",
                table: "GameChallenges",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExposePorts",
                table: "ExerciseChallenges",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PortMappings",
                table: "Containers",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExposePorts",
                table: "GameChallenges");

            migrationBuilder.DropColumn(
                name: "ExposePorts",
                table: "ExerciseChallenges");

            migrationBuilder.DropColumn(
                name: "PortMappings",
                table: "Containers");
        }
    }
}
