using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiskChecker.Infrastructure.Persistence.Migrations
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
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phase",
                table: "SurfaceTestSamples",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProgressPercent",
                table: "SurfaceTestSamples",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SequenceIndex",
                table: "SurfaceTestSamples",
                type: "INTEGER",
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
