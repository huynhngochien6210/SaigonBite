
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SaigonBite.Migrations
{
    public partial class ConfigureOrderDistancePrecision : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.columns
                    WHERE object_id = OBJECT_ID(N'dbo.Orders')
                    AND name = N'DistanceKm'
                )
                BEGIN
                    THROW 50001, 'DistanceKm column is missing.', 1;
                END;

                IF EXISTS (
                    SELECT 1
                    FROM sys.columns
                    WHERE object_id = OBJECT_ID(N'dbo.Orders')
                    AND name = N'DistanceKm'
                    AND (
                        precision <> 4
                        OR scale <> 2
                        OR is_nullable = 1
                        OR system_type_id <> TYPE_ID(N'decimal')
                    )
                )
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM [dbo].[Orders]
                        WHERE [DistanceKm] IS NULL
                        OR TRY_CONVERT(decimal(4,2), [DistanceKm]) IS NULL
                        OR [DistanceKm] <> TRY_CONVERT(decimal(4,2), [DistanceKm])
                    )
                    BEGIN
                        THROW 50002, 'DistanceKm contains incompatible values.', 1;
                    END;

                    ALTER TABLE [dbo].[Orders]
                    ALTER COLUMN [DistanceKm] decimal(4,2) NOT NULL;
                END
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException(
                "Automatic rollback is disabled for this reconciliation migration.");
        }
    }
}
