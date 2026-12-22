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

            // Riders who deleted their account before their destinations were cleared with it (see AccountService).
            migrationBuilder.Sql("""
                UPDATE rides SET destination_address = NULL, destination_latitude = NULL, destination_longitude = NULL
                WHERE rider_id IN (SELECT id FROM users WHERE deleted_at IS NOT NULL);

                DELETE FROM notifications
                WHERE type IN ('RideRequested', 'MeetingPointUpdated')
                  AND ride_id IN (SELECT r.id FROM rides r JOIN users u ON u.id = r.rider_id WHERE u.deleted_at IS NOT NULL);
                """);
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
