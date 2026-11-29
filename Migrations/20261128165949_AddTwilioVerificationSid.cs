using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SaigonBite.Migrations
{
    /// <inheritdoc />
    public partial class AddTwilioVerificationSid : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "TwilioVerificationSid",
                table: "VerificationCodes",
                type: "nvarchar(34)",
                maxLength: 34,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TwilioVerificationSid",
                table: "PasswordResets",
                type: "nvarchar(34)",
                maxLength: 34,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TwilioVerificationSid",
                table: "VerificationCodes");

            migrationBuilder.DropColumn(
                name: "TwilioVerificationSid",
                table: "PasswordResets");
        }
    }
}
