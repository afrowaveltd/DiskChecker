using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace DiskChecker.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class InitialPostgreSql : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DiskCards",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ModelName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Manufacturer = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ModelFamily = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SerialNumber = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    DevicePath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    DiskType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    InterfaceType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Capacity = table.Column<long>(type: "bigint", nullable: false),
                    FirmwareVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ConnectionType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastTestedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    OverallGrade = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    OverallScore = table.Column<double>(type: "double precision", nullable: false),
                    TestCount = table.Column<int>(type: "integer", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    ArchiveReason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    PowerOnHours = table.Column<int>(type: "integer", nullable: true),
                    PowerCycleCount = table.Column<int>(type: "integer", nullable: true),
                    IsLocked = table.Column<bool>(type: "boolean", nullable: false),
                    LockReason = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiskCards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DriveRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Path = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ModelFamily = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DeviceModel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    FirmwareVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    FileSystem = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TotalSize = table.Column<long>(type: "bigint", nullable: false),
                    FreeSpace = table.Column<long>(type: "bigint", nullable: false),
                    FirstSeen = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeen = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TotalTests = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriveRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EmailSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Host = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Port = table.Column<int>(type: "integer", nullable: false),
                    UseSsl = table.Column<bool>(type: "boolean", nullable: false),
                    AllowInsecureSmtp = table.Column<bool>(type: "boolean", nullable: false),
                    UserName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Password = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    FromName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FromAddress = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SmtpServer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SmtpPort = table.Column<int>(type: "integer", nullable: false),
                    EnableSsl = table.Column<bool>(type: "boolean", nullable: false),
                    IncludeCertificateAttachment = table.Column<bool>(type: "boolean", nullable: false),
                    AttachCertificate = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReplicationQueue",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TestId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ErrorMessage = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplicationQueue", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DiskArchives",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiskCardId = table.Column<int>(type: "integer", nullable: false),
                    ArchivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Reason = table.Column<int>(type: "integer", nullable: false),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ArchivedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Summary = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    FinalGrade = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    FinalScore = table.Column<double>(type: "double precision", nullable: false),
                    TotalTests = table.Column<int>(type: "integer", nullable: false),
                    CanRestore = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiskArchives", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiskArchives_DiskCards_DiskCardId",
                        column: x => x.DiskCardId,
                        principalTable: "DiskCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiskCardId = table.Column<int>(type: "integer", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    TestType = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Duration = table.Column<TimeSpan>(type: "interval", nullable: false),
                    SmartBeforeJson = table.Column<string>(type: "text", nullable: true),
                    SmartAfterJson = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IsDestructive = table.Column<bool>(type: "boolean", nullable: false),
                    WasLocked = table.Column<bool>(type: "boolean", nullable: false),
                    BytesWritten = table.Column<long>(type: "bigint", nullable: false),
                    AverageWriteSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    MaxWriteSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    MinWriteSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    WriteSpeedStdDev = table.Column<double>(type: "double precision", nullable: false),
                    WriteDuration = table.Column<TimeSpan>(type: "interval", nullable: false),
                    WriteErrors = table.Column<int>(type: "integer", nullable: false),
                    BytesRead = table.Column<long>(type: "bigint", nullable: false),
                    AverageReadSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    MaxReadSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    MinReadSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    ReadSpeedStdDev = table.Column<double>(type: "double precision", nullable: false),
                    ReadDuration = table.Column<TimeSpan>(type: "interval", nullable: false),
                    ReadErrors = table.Column<int>(type: "integer", nullable: false),
                    VerificationErrors = table.Column<int>(type: "integer", nullable: false),
                    StartTemperature = table.Column<int>(type: "integer", nullable: true),
                    MaxTemperature = table.Column<int>(type: "integer", nullable: true),
                    AverageTemperature = table.Column<double>(type: "double precision", nullable: true),
                    StalledSampleCount = table.Column<int>(type: "integer", nullable: false),
                    PartitionCreated = table.Column<bool>(type: "boolean", nullable: false),
                    PartitionScheme = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    WasFormatted = table.Column<bool>(type: "boolean", nullable: false),
                    FileSystem = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    VolumeLabel = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Result = table.Column<int>(type: "integer", nullable: false),
                    Grade = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    Score = table.Column<double>(type: "double precision", nullable: false),
                    HealthAssessment = table.Column<int>(type: "integer", nullable: false),
                    ChartImagePath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    CertificateId = table.Column<int>(type: "integer", nullable: true),
                    SeekResultsJson = table.Column<string>(type: "text", nullable: true),
                    Sanitize1ResultJson = table.Column<string>(type: "text", nullable: true),
                    Sanitize2ResultJson = table.Column<string>(type: "text", nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    AnomaliesJson = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestSessions_DiskCards_DiskCardId",
                        column: x => x.DiskCardId,
                        principalTable: "DiskCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DriveId = table.Column<Guid>(type: "uuid", nullable: false),
                    TestDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TestType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    AverageSpeed = table.Column<double>(type: "double precision", nullable: false),
                    PeakSpeed = table.Column<double>(type: "double precision", nullable: false),
                    MinSpeed = table.Column<double>(type: "double precision", nullable: false),
                    TotalBytesWritten = table.Column<long>(type: "bigint", nullable: false),
                    TotalBytesRead = table.Column<long>(type: "bigint", nullable: false),
                    TotalBytesTested = table.Column<long>(type: "bigint", nullable: false),
                    ErrorCount = table.Column<int>(type: "integer", nullable: false),
                    Errors = table.Column<int>(type: "integer", nullable: false),
                    IsCompleted = table.Column<bool>(type: "boolean", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false),
                    HealthScore = table.Column<double>(type: "double precision", nullable: false),
                    Grade = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    CertificatePath = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SurfaceProfile = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SurfaceOperation = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SurfaceTechnology = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SecureErasePerformed = table.Column<bool>(type: "boolean", nullable: false),
                    BytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    TestResults = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestRecord", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestRecord_DriveRecord_DriveId",
                        column: x => x.DriveId,
                        principalTable: "DriveRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DiskCertificates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CertificateNumber = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    DiskCardId = table.Column<int>(type: "integer", nullable: false),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false),
                    GeneratedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    GeneratedBy = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DiskModel = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    SerialNumber = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Capacity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DiskType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Firmware = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Interface = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TestType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Grade = table.Column<string>(type: "character varying(1)", maxLength: 1, nullable: false),
                    Score = table.Column<double>(type: "double precision", nullable: false),
                    HealthStatus = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TestDuration = table.Column<TimeSpan>(type: "interval", nullable: false),
                    AvgWriteSpeed = table.Column<double>(type: "double precision", nullable: false),
                    MaxWriteSpeed = table.Column<double>(type: "double precision", nullable: false),
                    AvgReadSpeed = table.Column<double>(type: "double precision", nullable: false),
                    MaxReadSpeed = table.Column<double>(type: "double precision", nullable: false),
                    TemperatureRange = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ErrorCount = table.Column<int>(type: "integer", nullable: false),
                    SmartPassed = table.Column<bool>(type: "boolean", nullable: false),
                    PowerOnHours = table.Column<int>(type: "integer", nullable: false),
                    PowerCycles = table.Column<int>(type: "integer", nullable: false),
                    ReallocatedSectors = table.Column<int>(type: "integer", nullable: false),
                    PendingSectors = table.Column<int>(type: "integer", nullable: false),
                    SanitizationPerformed = table.Column<bool>(type: "boolean", nullable: false),
                    SanitizationMethod = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DataVerified = table.Column<bool>(type: "boolean", nullable: false),
                    PartitionScheme = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    FileSystem = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    VolumeLabel = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ValidUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PdfGenerated = table.Column<bool>(type: "boolean", nullable: false),
                    PdfPath = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    TechnicianAssessment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    TechnicianAssessmentUpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SeekAvgLatencyMs = table.Column<double>(type: "double precision", nullable: true),
                    SeekMinLatencyMs = table.Column<double>(type: "double precision", nullable: true),
                    SeekMaxLatencyMs = table.Column<double>(type: "double precision", nullable: true),
                    SeekStdDevLatencyMs = table.Column<double>(type: "double precision", nullable: true),
                    SeekP95LatencyMs = table.Column<double>(type: "double precision", nullable: true),
                    SeekTestSummary = table.Column<string>(type: "text", nullable: true),
                    Sanitize1AvgWriteMBps = table.Column<double>(type: "double precision", nullable: true),
                    Sanitize2AvgWriteMBps = table.Column<double>(type: "double precision", nullable: true),
                    WriteSpeedChangePercent = table.Column<double>(type: "double precision", nullable: true),
                    Sanitize1AvgReadMBps = table.Column<double>(type: "double precision", nullable: true),
                    Sanitize2AvgReadMBps = table.Column<double>(type: "double precision", nullable: true),
                    ReadSpeedChangePercent = table.Column<double>(type: "double precision", nullable: true),
                    Sanitize1Errors = table.Column<int>(type: "integer", nullable: true),
                    Sanitize2Errors = table.Column<int>(type: "integer", nullable: true),
                    SmartDeltaSummary = table.Column<string>(type: "text", nullable: true),
                    Recommended = table.Column<bool>(type: "boolean", nullable: false),
                    RecommendationNotes = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiskCertificates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DiskCertificates_DiskCards_DiskCardId",
                        column: x => x.DiskCardId,
                        principalTable: "DiskCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DiskCertificates_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SeekSamples",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false),
                    TestType = table.Column<int>(type: "integer", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    SourceLba = table.Column<long>(type: "bigint", nullable: false),
                    DestinationLba = table.Column<long>(type: "bigint", nullable: false),
                    SeekDistance = table.Column<long>(type: "bigint", nullable: false),
                    LatencyMs = table.Column<double>(type: "double precision", nullable: false),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    HasError = table.Column<bool>(type: "boolean", nullable: false),
                    ErrorMessage = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeekSamples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SeekSamples_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SmartAttributeChange",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AttributeId = table.Column<int>(type: "integer", nullable: false),
                    AttributeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ValueBefore = table.Column<long>(type: "bigint", nullable: false),
                    ValueAfter = table.Column<long>(type: "bigint", nullable: false),
                    Change = table.Column<long>(type: "bigint", nullable: false),
                    Warning = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmartAttributeChange", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmartAttributeChange_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SmartSnapshots",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DiskCardId = table.Column<int>(type: "integer", nullable: false),
                    TestSessionId = table.Column<int>(type: "integer", nullable: true),
                    RetrievedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsHealthy = table.Column<bool>(type: "boolean", nullable: false),
                    IsFailing = table.Column<bool>(type: "boolean", nullable: false),
                    Temperature = table.Column<int>(type: "integer", nullable: true),
                    PowerOnHours = table.Column<int>(type: "integer", nullable: true),
                    PowerCycleCount = table.Column<int>(type: "integer", nullable: false),
                    ReallocatedSectorCount = table.Column<int>(type: "integer", nullable: true),
                    PendingSectorCount = table.Column<int>(type: "integer", nullable: true),
                    UncorrectableErrorCount = table.Column<int>(type: "integer", nullable: true),
                    WearLevelingCount = table.Column<int>(type: "integer", nullable: true),
                    AvailableSpare = table.Column<int>(type: "integer", nullable: true),
                    PercentageUsed = table.Column<int>(type: "integer", nullable: true),
                    MediaErrors = table.Column<int>(type: "integer", nullable: true),
                    UnsafeShutdowns = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmartSnapshots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmartSnapshots_DiskCards_DiskCardId",
                        column: x => x.DiskCardId,
                        principalTable: "DiskCards",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SmartSnapshots_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "TemperatureSample",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TemperatureCelsius = table.Column<int>(type: "integer", nullable: false),
                    Phase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TemperatureSample", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TemperatureSample_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestAnomalyEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false),
                    Phase = table.Column<int>(type: "integer", nullable: false),
                    StartStandardIndex = table.Column<int>(type: "integer", nullable: false),
                    EndStandardIndex = table.Column<int>(type: "integer", nullable: false),
                    StartProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    EndProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    StartBytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    EndBytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    StartLba512 = table.Column<long>(type: "bigint", nullable: false),
                    EndLba512 = table.Column<long>(type: "bigint", nullable: false),
                    DurationMs = table.Column<double>(type: "double precision", nullable: false),
                    MinSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    MaxSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    AvgSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    EntrySpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    ExitSpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    MaxDeviationPercent = table.Column<double>(type: "double precision", nullable: false),
                    SeverityScore = table.Column<double>(type: "double precision", nullable: false),
                    OverlayGroup = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    DefectType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestAnomalyEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestAnomalyEvents_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestError",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Message = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    Phase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsCritical = table.Column<bool>(type: "boolean", nullable: false),
                    Details = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestError", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestError_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestSessions_ReadSamples",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    ProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    BytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    IsStalled = table.Column<bool>(type: "boolean", nullable: false),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestSessions_ReadSamples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestSessions_ReadSamples_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestSessions_WriteSamples",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Timestamp = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    ProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    BytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    IsStalled = table.Column<bool>(type: "boolean", nullable: false),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestSessions_WriteSamples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestSessions_WriteSamples_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestStallEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false),
                    Phase = table.Column<int>(type: "integer", nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DurationMs = table.Column<double>(type: "double precision", nullable: false),
                    StartProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    EndProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    BytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    LastSpeedBeforeStallMBps = table.Column<double>(type: "double precision", nullable: true),
                    FirstSpeedAfterStallMBps = table.Column<double>(type: "double precision", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestStallEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestStallEvents_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TestTelemetrySamples",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TestSessionId = table.Column<int>(type: "integer", nullable: false),
                    Phase = table.Column<int>(type: "integer", nullable: false),
                    SequenceIndex = table.Column<int>(type: "integer", nullable: false),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ElapsedMs = table.Column<double>(type: "double precision", nullable: true),
                    ProgressPercent = table.Column<double>(type: "double precision", nullable: false),
                    BytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    SpeedMBps = table.Column<double>(type: "double precision", nullable: false),
                    IsStalled = table.Column<bool>(type: "boolean", nullable: false),
                    IsAnomaly = table.Column<bool>(type: "boolean", nullable: false),
                    RetentionReason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TestTelemetrySamples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TestTelemetrySamples_TestSessions_TestSessionId",
                        column: x => x.TestSessionId,
                        principalTable: "TestSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SmartaRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TestId = table.Column<Guid>(type: "uuid", nullable: false),
                    PowerOnHours = table.Column<int>(type: "integer", nullable: false),
                    ReallocatedSectorCount = table.Column<long>(type: "bigint", nullable: false),
                    PendingSectorCount = table.Column<long>(type: "bigint", nullable: false),
                    UncorrectableErrorCount = table.Column<long>(type: "bigint", nullable: false),
                    Temperature = table.Column<double>(type: "double precision", nullable: false),
                    WearLevelingCount = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmartaRecord", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmartaRecord_TestRecord_TestId",
                        column: x => x.TestId,
                        principalTable: "TestRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SurfaceTestSamples",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TestId = table.Column<Guid>(type: "uuid", nullable: false),
                    ThroughputMbps = table.Column<double>(type: "double precision", nullable: false),
                    Temperature = table.Column<int>(type: "integer", nullable: true),
                    ErrorCount = table.Column<int>(type: "integer", nullable: false),
                    BytesProcessed = table.Column<long>(type: "bigint", nullable: false),
                    OffsetBytes = table.Column<long>(type: "bigint", nullable: false),
                    BlockSizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    TimestampUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SurfaceTestSamples", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SurfaceTestSamples_TestRecord_TestId",
                        column: x => x.TestId,
                        principalTable: "TestRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SmartAttributeSummary",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsCritical = table.Column<bool>(type: "boolean", nullable: false),
                    DiskCertificateId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmartAttributeSummary", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmartAttributeSummary_DiskCertificates_DiskCertificateId",
                        column: x => x.DiskCertificateId,
                        principalTable: "DiskCertificates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DiskArchives_ArchivedAt",
                table: "DiskArchives",
                column: "ArchivedAt");

            migrationBuilder.CreateIndex(
                name: "IX_DiskArchives_DiskCardId",
                table: "DiskArchives",
                column: "DiskCardId");

            migrationBuilder.CreateIndex(
                name: "IX_DiskArchives_Reason",
                table: "DiskArchives",
                column: "Reason");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCards_DevicePath",
                table: "DiskCards",
                column: "DevicePath");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCards_IsArchived",
                table: "DiskCards",
                column: "IsArchived");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCards_OverallScore",
                table: "DiskCards",
                column: "OverallScore");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCards_SerialNumber",
                table: "DiskCards",
                column: "SerialNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DiskCertificates_CertificateNumber",
                table: "DiskCertificates",
                column: "CertificateNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DiskCertificates_DiskCardId",
                table: "DiskCertificates",
                column: "DiskCardId");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCertificates_GeneratedAt",
                table: "DiskCertificates",
                column: "GeneratedAt");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCertificates_Status",
                table: "DiskCertificates",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_DiskCertificates_TestSessionId",
                table: "DiskCertificates",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_DriveRecord_Path",
                table: "DriveRecord",
                column: "Path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeekSamples_TestSessionId",
                table: "SeekSamples",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_SeekSamples_TestSessionId_SeekDistance",
                table: "SeekSamples",
                columns: new[] { "TestSessionId", "SeekDistance" });

            migrationBuilder.CreateIndex(
                name: "IX_SeekSamples_TestSessionId_TestType_Index",
                table: "SeekSamples",
                columns: new[] { "TestSessionId", "TestType", "Index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeekSamples_TestSessionId_TimestampUtc",
                table: "SeekSamples",
                columns: new[] { "TestSessionId", "TimestampUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SmartaRecord_TestId",
                table: "SmartaRecord",
                column: "TestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SmartAttributeChange_TestSessionId",
                table: "SmartAttributeChange",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_SmartAttributeSummary_DiskCertificateId",
                table: "SmartAttributeSummary",
                column: "DiskCertificateId");

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_DiskCardId",
                table: "SmartSnapshots",
                column: "DiskCardId");

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_DiskCardId_PercentageUsed",
                table: "SmartSnapshots",
                columns: new[] { "DiskCardId", "PercentageUsed" });

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_DiskCardId_PowerOnHours",
                table: "SmartSnapshots",
                columns: new[] { "DiskCardId", "PowerOnHours" });

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_DiskCardId_ReallocatedSectorCount",
                table: "SmartSnapshots",
                columns: new[] { "DiskCardId", "ReallocatedSectorCount" });

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_DiskCardId_RetrievedAtUtc",
                table: "SmartSnapshots",
                columns: new[] { "DiskCardId", "RetrievedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_RetrievedAtUtc",
                table: "SmartSnapshots",
                column: "RetrievedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_SmartSnapshots_TestSessionId",
                table: "SmartSnapshots",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_SurfaceTestSamples_TestId",
                table: "SurfaceTestSamples",
                column: "TestId");

            migrationBuilder.CreateIndex(
                name: "IX_TemperatureSample_TestSessionId",
                table: "TemperatureSample",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestAnomalyEvents_TestSessionId",
                table: "TestAnomalyEvents",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestAnomalyEvents_TestSessionId_Phase_StartLba512",
                table: "TestAnomalyEvents",
                columns: new[] { "TestSessionId", "Phase", "StartLba512" });

            migrationBuilder.CreateIndex(
                name: "IX_TestAnomalyEvents_TestSessionId_Phase_StartProgressPercent",
                table: "TestAnomalyEvents",
                columns: new[] { "TestSessionId", "Phase", "StartProgressPercent" });

            migrationBuilder.CreateIndex(
                name: "IX_TestAnomalyEvents_TestSessionId_SeverityScore",
                table: "TestAnomalyEvents",
                columns: new[] { "TestSessionId", "SeverityScore" });

            migrationBuilder.CreateIndex(
                name: "IX_TestError_TestSessionId",
                table: "TestError",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestRecord_DriveId",
                table: "TestRecord",
                column: "DriveId");

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_DiskCardId",
                table: "TestSessions",
                column: "DiskCardId");

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_HealthAssessment",
                table: "TestSessions",
                column: "HealthAssessment");

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_Result",
                table: "TestSessions",
                column: "Result");

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_SessionId",
                table: "TestSessions",
                column: "SessionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_StartedAt",
                table: "TestSessions",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_ReadSamples_TestSessionId",
                table: "TestSessions_ReadSamples",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestSessions_WriteSamples_TestSessionId",
                table: "TestSessions_WriteSamples",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestStallEvents_TestSessionId",
                table: "TestStallEvents",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestStallEvents_TestSessionId_Phase_StartedAtUtc",
                table: "TestStallEvents",
                columns: new[] { "TestSessionId", "Phase", "StartedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TestStallEvents_TestSessionId_Phase_StartProgressPercent",
                table: "TestStallEvents",
                columns: new[] { "TestSessionId", "Phase", "StartProgressPercent" });

            migrationBuilder.CreateIndex(
                name: "IX_TestTelemetrySamples_TestSessionId",
                table: "TestTelemetrySamples",
                column: "TestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_TestTelemetrySamples_TestSessionId_IsAnomaly",
                table: "TestTelemetrySamples",
                columns: new[] { "TestSessionId", "IsAnomaly" });

            migrationBuilder.CreateIndex(
                name: "IX_TestTelemetrySamples_TestSessionId_IsStalled",
                table: "TestTelemetrySamples",
                columns: new[] { "TestSessionId", "IsStalled" });

            migrationBuilder.CreateIndex(
                name: "IX_TestTelemetrySamples_TestSessionId_Phase_ProgressPercent",
                table: "TestTelemetrySamples",
                columns: new[] { "TestSessionId", "Phase", "ProgressPercent" });

            migrationBuilder.CreateIndex(
                name: "IX_TestTelemetrySamples_TestSessionId_Phase_SequenceIndex",
                table: "TestTelemetrySamples",
                columns: new[] { "TestSessionId", "Phase", "SequenceIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TestTelemetrySamples_TestSessionId_Phase_TimestampUtc",
                table: "TestTelemetrySamples",
                columns: new[] { "TestSessionId", "Phase", "TimestampUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DiskArchives");

            migrationBuilder.DropTable(
                name: "EmailSettings");

            migrationBuilder.DropTable(
                name: "ReplicationQueue");

            migrationBuilder.DropTable(
                name: "SeekSamples");

            migrationBuilder.DropTable(
                name: "SmartaRecord");

            migrationBuilder.DropTable(
                name: "SmartAttributeChange");

            migrationBuilder.DropTable(
                name: "SmartAttributeSummary");

            migrationBuilder.DropTable(
                name: "SmartSnapshots");

            migrationBuilder.DropTable(
                name: "SurfaceTestSamples");

            migrationBuilder.DropTable(
                name: "TemperatureSample");

            migrationBuilder.DropTable(
                name: "TestAnomalyEvents");

            migrationBuilder.DropTable(
                name: "TestError");

            migrationBuilder.DropTable(
                name: "TestSessions_ReadSamples");

            migrationBuilder.DropTable(
                name: "TestSessions_WriteSamples");

            migrationBuilder.DropTable(
                name: "TestStallEvents");

            migrationBuilder.DropTable(
                name: "TestTelemetrySamples");

            migrationBuilder.DropTable(
                name: "DiskCertificates");

            migrationBuilder.DropTable(
                name: "TestRecord");

            migrationBuilder.DropTable(
                name: "TestSessions");

            migrationBuilder.DropTable(
                name: "DriveRecord");

            migrationBuilder.DropTable(
                name: "DiskCards");
        }
    }
}
