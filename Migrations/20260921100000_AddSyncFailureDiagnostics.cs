using MailArchiver.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MailArchiver.Migrations;

[DbContext(typeof(MailArchiverDbContext))]
[Migration("20260921100000_AddSyncFailureDiagnostics")]
public sealed class AddSyncFailureDiagnostics : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Trigger", schema: "mail_archiver", table: "SyncFailureRecords",
            type: "text", nullable: false, defaultValue: "Unknown");
        migrationBuilder.AddColumn<string>(
            name: "DiagnosticDetail", schema: "mail_archiver", table: "SyncFailureRecords",
            type: "text", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Trigger", schema: "mail_archiver", table: "SyncFailureRecords");
        migrationBuilder.DropColumn(name: "DiagnosticDetail", schema: "mail_archiver", table: "SyncFailureRecords");
    }
}
