using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiskChecker.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class SurfaceChartMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ElapsedTicks",
                table: "SurfaceTestSamples",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "SurfaceTestSamples",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProgressPercent",
                table: "SurfaceTestSamples",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SequenceIndex",
                table: "SurfaceTestSamples",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ElapsedTicks",
                table: "SurfaceTestSamples");

            migrationBuilder.DropColumn(
                name: "Phase",
                table: "SurfaceTestSamples");

            migrationBuilder.DropColumn(
                name: "ProgressPercent",
                table: "SurfaceTestSamples");

            migrationBuilder.DropColumn(
                name: "SequenceIndex",
                table: "SurfaceTestSamples");
        }
    }
}
