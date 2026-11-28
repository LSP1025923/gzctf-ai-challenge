using GZCTF.Models;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GZCTF.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261113101128_AddAiRiskMonitoring")]
public partial class AddAiRiskMonitoring : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AiRiskEvents",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy",
                        NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                CollectorId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                ExternalEventId = table.Column<Guid>(type: "uuid", nullable: false),
                Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                MatchedDomain = table.Column<string>(type: "character varying(253)", maxLength: 253,
                    nullable: false),
                Protocol = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                DestinationPort = table.Column<int>(type: "integer", nullable: false),
                BytesSent = table.Column<long>(type: "bigint", nullable: false),
                BytesReceived = table.Column<long>(type: "bigint", nullable: false),
                ObservedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ReceivedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                AttributionAmbiguous = table.Column<bool>(type: "boolean", nullable: false),
                Score = table.Column<int>(type: "integer", nullable: false),
                Level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Reasons = table.Column<string>(type: "text", nullable: false),
                ReviewNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                ReviewedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Version = table.Column<int>(type: "integer", nullable: false),
                GameId = table.Column<int>(type: "integer", nullable: false),
                ParticipationId = table.Column<int>(type: "integer", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: true),
                ChallengeId = table.Column<int>(type: "integer", nullable: true),
                SubmissionId = table.Column<int>(type: "integer", nullable: true),
                ReviewerId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiRiskEvents", x => x.Id);
                table.CheckConstraint("CK_AiRiskEvents_Bytes", "\"BytesSent\" >= 0 AND \"BytesReceived\" >= 0");
                table.CheckConstraint("CK_AiRiskEvents_DestinationPort", "\"DestinationPort\" BETWEEN 1 AND 65535");
                table.CheckConstraint("CK_AiRiskEvents_Score", "\"Score\" BETWEEN 0 AND 100");
                table.CheckConstraint("CK_AiRiskEvents_Version", "\"Version\" >= 1");
                table.ForeignKey(
                    name: "FK_AiRiskEvents_AspNetUsers_ReviewerId",
                    column: x => x.ReviewerId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_AiRiskEvents_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_AiRiskEvents_GameChallenges_ChallengeId",
                    column: x => x.ChallengeId,
                    principalTable: "GameChallenges",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "FK_AiRiskEvents_Games_GameId",
                    column: x => x.GameId,
                    principalTable: "Games",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AiRiskEvents_Participations_ParticipationId",
                    column: x => x.ParticipationId,
                    principalTable: "Participations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AiRiskEvents_Submissions_SubmissionId",
                    column: x => x.SubmissionId,
                    principalTable: "Submissions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex("IX_AiRiskEvents_ChallengeId", "AiRiskEvents", "ChallengeId");
        migrationBuilder.CreateIndex(
            "IX_AiRiskEvents_CollectorId_ExternalEventId",
            "AiRiskEvents",
            ["CollectorId", "ExternalEventId"],
            unique: true);
        migrationBuilder.CreateIndex(
            "IX_AiRiskEvents_GameId_Status_ObservedAtUtc",
            "AiRiskEvents",
            ["GameId", "Status", "ObservedAtUtc"]);
        migrationBuilder.CreateIndex(
            "IX_AiRiskEvents_ParticipationId_ObservedAtUtc",
            "AiRiskEvents",
            ["ParticipationId", "ObservedAtUtc"]);
        migrationBuilder.CreateIndex("IX_AiRiskEvents_ReviewerId", "AiRiskEvents", "ReviewerId");
        migrationBuilder.CreateIndex("IX_AiRiskEvents_SubmissionId", "AiRiskEvents", "SubmissionId");
        migrationBuilder.CreateIndex("IX_AiRiskEvents_UserId", "AiRiskEvents", "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "AiRiskEvents");
}
