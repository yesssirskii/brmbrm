using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BrmBrm.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDestinationRidesAndPayouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "destination_address",
                table: "rides",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "destination_latitude",
                table: "rides",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "destination_longitude",
                table: "rides",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "distance_km",
                table: "rides",
                type: "numeric(7,1)",
                precision: 7,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_per_km",
                table: "rides",
                type: "numeric(8,2)",
                precision: 8,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "type",
                table: "rides",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Joyride");

            migrationBuilder.AddColumn<string>(
                name: "charge_id",
                table: "payments",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "driver_amount",
                table: "payments",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "platform_fee_amount",
                table: "payments",
                type: "numeric(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "transfer_due_at",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transfer_failure_reason",
                table: "payments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transfer_id",
                table: "payments",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "transferred_at",
                table: "payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "payout_setup_reminder_sent_at",
                table: "joy_drivers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "payouts_enabled",
                table: "joy_drivers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "payouts_updated_at",
                table: "joy_drivers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "stripe_account_id",
                table: "joy_drivers",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_per_km",
                table: "cars",
                type: "numeric(8,2)",
                precision: 8,
                scale: 2,
                nullable: true);

            // Existing payments get the commission split too (15%, as in Payouts:CommissionPercent), so rides
            // booked before this migration still pay their driver when they complete.
            migrationBuilder.Sql("""
                UPDATE payments
                SET platform_fee_amount = ROUND(amount * 0.15, 2),
                    driver_amount = amount - ROUND(amount * 0.15, 2);
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_rides_destination",
                table: "rides",
                sql: "type <> 'Destination' OR (destination_latitude IS NOT NULL AND destination_longitude IS NOT NULL AND distance_km IS NOT NULL AND price_per_km IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_payments_transfer_due_at_transfer_id",
                table: "payments",
                columns: new[] { "transfer_due_at", "transfer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_joy_drivers_stripe_account_id",
                table: "joy_drivers",
                column: "stripe_account_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_cars_price_per_km_positive",
                table: "cars",
                sql: "price_per_km IS NULL OR price_per_km > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_rides_destination",
                table: "rides");

            migrationBuilder.DropIndex(
                name: "ix_payments_transfer_due_at_transfer_id",
                table: "payments");

            migrationBuilder.DropIndex(
                name: "ix_joy_drivers_stripe_account_id",
                table: "joy_drivers");

            migrationBuilder.DropCheckConstraint(
                name: "ck_cars_price_per_km_positive",
                table: "cars");

            migrationBuilder.DropColumn(
                name: "destination_address",
                table: "rides");

            migrationBuilder.DropColumn(
                name: "destination_latitude",
                table: "rides");

            migrationBuilder.DropColumn(
                name: "destination_longitude",
                table: "rides");

            migrationBuilder.DropColumn(
                name: "distance_km",
                table: "rides");

            migrationBuilder.DropColumn(
                name: "price_per_km",
                table: "rides");

            migrationBuilder.DropColumn(
                name: "type",
                table: "rides");

            migrationBuilder.DropColumn(
                name: "charge_id",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "driver_amount",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "platform_fee_amount",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "transfer_due_at",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "transfer_failure_reason",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "transfer_id",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "transferred_at",
                table: "payments");

            migrationBuilder.DropColumn(
                name: "payout_setup_reminder_sent_at",
                table: "joy_drivers");

            migrationBuilder.DropColumn(
                name: "payouts_enabled",
                table: "joy_drivers");

            migrationBuilder.DropColumn(
                name: "payouts_updated_at",
                table: "joy_drivers");

            migrationBuilder.DropColumn(
                name: "stripe_account_id",
                table: "joy_drivers");

            migrationBuilder.DropColumn(
                name: "price_per_km",
                table: "cars");
        }
    }
}
