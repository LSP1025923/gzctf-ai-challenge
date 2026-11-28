using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GZCTF.Migrations
{
    /// <inheritdoc />
    public partial class AddScriptedClientEvidenceType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceType",
                table: "AiRiskEvents");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceType",
                table: "AiRiskEvents",
                sql: "\"EvidenceType\" IN ('NetworkDomain', 'AgentHeader', 'Honeypot', 'CanaryFlag', 'TlsFingerprint', 'ClientFingerprint', 'SshFingerprint', 'ReconProbe', 'ProbeFetch', 'ScriptedClient')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceType",
                table: "AiRiskEvents");

            migrationBuilder.Sql(
                "DELETE FROM \"AiRiskEvents\" WHERE \"EvidenceType\" NOT IN ('NetworkDomain', 'AgentHeader', 'Honeypot', 'CanaryFlag', 'TlsFingerprint', 'ClientFingerprint', 'SshFingerprint', 'ReconProbe', 'ProbeFetch')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AiRiskEvents_EvidenceType",
                table: "AiRiskEvents",
                sql: "\"EvidenceType\" IN ('NetworkDomain', 'AgentHeader', 'Honeypot', 'CanaryFlag', 'TlsFingerprint', 'ClientFingerprint', 'SshFingerprint', 'ReconProbe', 'ProbeFetch')");
        }
    }
}
