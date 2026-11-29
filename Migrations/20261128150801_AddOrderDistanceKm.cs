
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SaigonBite.Migrations
{
    public partial class AddOrderDistanceKm : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF COL_LENGTH('dbo.Orders', 'DistanceKm') IS NULL
                BEGIN
                    ALTER TABLE [dbo].[Orders]
                    ADD [DistanceKm] decimal(18,2)
                    NOT NULL DEFAULT 0;
                END
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException(
                "Automatic rollback is disabled to preserve existing DistanceKm data.");
        }
    }
}
