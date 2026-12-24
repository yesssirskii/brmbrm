using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BrmBrm.Data.Migrations
{
    /// <inheritdoc />
    public partial class AllowClearedDestinations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_rides_destination",
                table: "rides");

            migrationBuilder.AddCheckConstraint(
                name: "ck_rides_destination",
                table: "rides",
                sql: "type <> 'Destination' OR (distance_km IS NOT NULL AND price_per_km IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_rides_destination",
                table: "rides");

            migrationBuilder.AddCheckConstraint(
                name: "ck_rides_destination",
                table: "rides",
                sql: "type <> 'Destination' OR (destination_latitude IS NOT NULL AND destination_longitude IS NOT NULL AND distance_km IS NOT NULL AND price_per_km IS NOT NULL)");
        }
    }
}
