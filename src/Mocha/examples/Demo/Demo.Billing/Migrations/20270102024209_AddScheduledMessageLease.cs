using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotChocolate.Demo.Billing.Migrations;

/// <inheritdoc />
public partial class _20270102024209_AddScheduledMessageLease : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_scheduled_messages_scheduled_time",
            table: "scheduled_messages");

        migrationBuilder.AddColumn<DateTime>(
            name: "leased_until",
            table: "scheduled_messages",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_scheduled_messages_scheduled_time",
            table: "scheduled_messages",
            column: "scheduled_time");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_scheduled_messages_scheduled_time",
            table: "scheduled_messages");

        migrationBuilder.DropColumn(
            name: "leased_until",
            table: "scheduled_messages");

        migrationBuilder.CreateIndex(
            name: "ix_scheduled_messages_scheduled_time",
            table: "scheduled_messages",
            column: "scheduled_time",
            filter: "\"times_sent\" < \"max_attempts\"");
    }
}
