using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotChocolate.Demo.Billing.Migrations;

/// <inheritdoc />
public partial class AddScheduledMessageEndpointAddress : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "endpoint_address",
            table: "scheduled_messages",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "endpoint_address",
            table: "scheduled_messages");
    }
}
