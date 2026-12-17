using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiskChecker.Infrastructure.Persistence.Migrations.SqlServer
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
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "ProgressPercent",
                table: "SurfaceTestSamples",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SequenceIndex",
                table: "SurfaceTestSamples",
                type: "int",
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
