using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GZCTF.Migrations
{
    /// <inheritdoc />
    public partial class GeneralizeAiRiskEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "MatchedDomain",
                table: "AiRiskEvents",
                newName: "Indicator");

            migrationBuilder.AlterColumn<string>(
                name: "Protocol",
                table: "AiRiskEvents",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AlterColumn<int>(
                name: "DestinationPort",
                table: "AiRiskEvents",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AlterColumn<long>(
                name: "BytesSent",
                table: "AiRiskEvents",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AlterColumn<long>(
                name: "BytesReceived",
                table: "AiRiskEvents",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.AddColumn<string>(
                name: "EvidenceType",
                table: "AiRiskEvents",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "NetworkDomain");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceShape",
                table: "AiRiskEvents",
                sql: "(\"EvidenceType\" = 'NetworkDomain' AND \"Protocol\" IS NOT NULL AND \"DestinationPort\" IS NOT NULL AND \"BytesSent\" IS NOT NULL AND \"BytesReceived\" IS NOT NULL) OR (\"EvidenceType\" <> 'NetworkDomain' AND \"Protocol\" IS NULL AND \"DestinationPort\" IS NULL AND \"BytesSent\" IS NULL AND \"BytesReceived\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceType",
                table: "AiRiskEvents",
                sql: "\"EvidenceType\" IN ('NetworkDomain', 'AgentHeader', 'Honeypot', 'CanaryFlag')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceShape",
                table: "AiRiskEvents");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceType",
                table: "AiRiskEvents");

            migrationBuilder.Sql(
                "DELETE FROM \"AiRiskEvents\" WHERE \"EvidenceType\" <> 'NetworkDomain'");

            migrationBuilder.DropColumn(
                name: "EvidenceType",
                table: "AiRiskEvents");

            migrationBuilder.RenameColumn(
                name: "Indicator",
                table: "AiRiskEvents",
                newName: "MatchedDomain");

            migrationBuilder.AlterColumn<string>(
                name: "Protocol",
                table: "AiRiskEvents",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldNullable: true);

            migrationBuilder.AlterColumn<int>(
                name: "DestinationPort",
                table: "AiRiskEvents",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "BytesSent",
                table: "AiRiskEvents",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "BytesReceived",
                table: "AiRiskEvents",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);
        }
    }
}
