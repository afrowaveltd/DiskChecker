using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DiskChecker.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DiskCards",
                columns: table => new
                {
                    Id = table.Column<int>(nullable: false),
                    ModelName = table.Column<string>(maxLength: 256, nullable: false),
                    Manufacturer = table.Column<string>(maxLength: 128, nullable: false),
                    ModelFamily = table.Column<string>(maxLength: 256, nullable: true),
                    SerialNumber = table.Column<string>(maxLength: 128, nullable: false),
                    DevicePath = table.Column<string>(maxLength: 512, nullable: false),
                    DiskType = table.Column<string>(maxLength: 32, nullable: false),
                    InterfaceType = table.Column<string>(maxLength: 32, nullable: false),
                    Capacity = table.Column<long>(nullable: false),
                    FirmwareVersion = table.Column<string>(maxLength: 64, nullable: false),
                    ConnectionType = table.Column<string>(maxLength: 32, nullable: false),
                    CreatedAt = table.Column<DateTime>(nullable: false),
                    LastTestedAt = table.Column<DateTime>(nullable: false),
                    OverallGrade = table.Column<string>(maxLength: 1, nullable: false),
                    OverallScore = table.Column<double>(nullable: false),
                    TestCount = table.Column<int>(nullable: false),
                    IsArchived = table.Column<bool>(nullable: false),
                    ArchiveReason = table.Column<string>(maxLength: 256, nullable: true),
                    Notes = table.Column<string>(maxLength: 2000, nullable: true),
                    PowerOnHours = table.Column<int>(nullable: true),
                    PowerCycleCount = table.Column<int>(nullable: true),
                    IsLocked = table.Column<bool>(nullable: false),
                    LockReason = table.Column<string>(maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DiskCards", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DriveRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Path = table.Column<string>(maxLength: 512, nullable: false),
                    Name = table.Column<string>(maxLength: 256, nullable: false),
                    ModelFamily = table.Column<string>(maxLength: 200, nullable: false),
                    DeviceModel = table.Column<string>(maxLength: 200, nullable: false),
                    SerialNumber = table.Column<string>(maxLength: 100, nullable: false),
                    FirmwareVersion = table.Column<string>(maxLength: 50, nullable: false),
                    FileSystem = table.Column<string>(maxLength: 50, nullable: false),
                    TotalSize = table.Column<long>(nullable: false),
                    FreeSpace = table.Column<long>(nullable: false),
                    FirstSeen = table.Column<DateTime>(nullable: false),
                    LastSeen = table.Column<DateTime>(nullable: false),
                    TotalTests = table.Column<int>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriveRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EmailSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Host = table.Column<string>(maxLength: 200, nullable: false),
                    Port = table.Column<int>(nullable: false),
                    UseSsl = table.Column<bool>(nullable: false),
                    AllowInsecureSmtp = table.Column<bool>(nullable: false),
                    UserName = table.Column<string>(maxLength: 200, nullable: false),
                    Password = table.Column<string>(maxLength: 500, nullable: false),
                    FromName = table.Column<string>(maxLength: 100, nullable: true),
                    FromAddress = table.Column<string>(maxLength: 200, nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(nullable: true),
                    SmtpServer = table.Column<string>(maxLength: 200, nullable: false),
                    SmtpPort = table.Column<int>(nullable: false),
                    EnableSsl = table.Column<bool>(nullable: false),
                    IncludeCertificateAttachment = table.Column<bool>(nullable: false),
                    AttachCertificate = table.Column<bool>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReplicationQueue",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    TestId = table.Column<Guid>(nullable: false),
                    CreatedAt = table.Column<DateTime>(nullable: false),
                    ProcessedAt = table.Column<DateTime>(nullable: true),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    ErrorMessage = table.Column<string>(maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplicationQueue", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DiskArchives",
                columns: table => new
                {
                    Id = table.Column<int>(nullable: false),
                    DiskCardId = table.Column<int>(nullable: false),
                    ArchivedAt = table.Column<DateTime>(nullable: false),
                    Reason = table.Column<int>(nullable: false),
                    Notes = table.Column<string>(maxLength: 2000, nullable: true),
                    ArchivedBy = table.Column<string>(maxLength: 256, nullable: false),
                    Summary = table.Column<string>(maxLength: 512, nullable: false),
                    FinalGrade = table.Column<string>(maxLength: 1, nullable: false),
                    FinalScore = table.Column<double>(nullable: false),
                    TotalTests = table.Column<int>(nullable: false),
                    CanRestore = table.Column<bool>(nullable: false)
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
                    Id = table.Column<int>(nullable: false),
                    DiskCardId = table.Column<int>(nullable: false),
                    SessionId = table.Column<Guid>(nullable: false),
                    TestType = table.Column<int>(nullable: false),
                    StartedAt = table.Column<DateTime>(nullable: false),
                    CompletedAt = table.Column<DateTime>(nullable: true),
                    Duration = table.Column<TimeSpan>(nullable: false),
                    SmartBeforeJson = table.Column<string>(nullable: true),
                    SmartAfterJson = table.Column<string>(nullable: true),
                    Status = table.Column<int>(nullable: false),
                    IsDestructive = table.Column<bool>(nullable: false),
                    WasLocked = table.Column<bool>(nullable: false),
                    BytesWritten = table.Column<long>(nullable: false),
                    AverageWriteSpeedMBps = table.Column<double>(nullable: false),
                    MaxWriteSpeedMBps = table.Column<double>(nullable: false),
                    MinWriteSpeedMBps = table.Column<double>(nullable: false),
                    WriteSpeedStdDev = table.Column<double>(nullable: false),
                    WriteDuration = table.Column<TimeSpan>(nullable: false),
                    WriteErrors = table.Column<int>(nullable: false),
                    BytesRead = table.Column<long>(nullable: false),
                    AverageReadSpeedMBps = table.Column<double>(nullable: false),
                    MaxReadSpeedMBps = table.Column<double>(nullable: false),
                    MinReadSpeedMBps = table.Column<double>(nullable: false),
                    ReadSpeedStdDev = table.Column<double>(nullable: false),
                    ReadDuration = table.Column<TimeSpan>(nullable: false),
                    ReadErrors = table.Column<int>(nullable: false),
                    VerificationErrors = table.Column<int>(nullable: false),
                    StartTemperature = table.Column<int>(nullable: true),
                    MaxTemperature = table.Column<int>(nullable: true),
                    AverageTemperature = table.Column<double>(nullable: true),
                    StalledSampleCount = table.Column<int>(nullable: false),
                    PartitionCreated = table.Column<bool>(nullable: false),
                    PartitionScheme = table.Column<string>(maxLength: 32, nullable: true),
                    WasFormatted = table.Column<bool>(nullable: false),
                    FileSystem = table.Column<string>(maxLength: 32, nullable: true),
                    VolumeLabel = table.Column<string>(maxLength: 256, nullable: true),
                    Result = table.Column<int>(nullable: false),
                    Grade = table.Column<string>(maxLength: 1, nullable: false),
                    Score = table.Column<double>(nullable: false),
                    HealthAssessment = table.Column<int>(nullable: false),
                    ChartImagePath = table.Column<string>(maxLength: 512, nullable: true),
                    CertificateId = table.Column<int>(nullable: true),
                    SeekResultsJson = table.Column<string>(nullable: true),
                    Sanitize1ResultJson = table.Column<string>(nullable: true),
                    Sanitize2ResultJson = table.Column<string>(nullable: true),
                    Notes = table.Column<string>(maxLength: 2000, nullable: true),
                    AnomaliesJson = table.Column<string>(nullable: true)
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
                    Id = table.Column<Guid>(nullable: false),
                    DriveId = table.Column<Guid>(nullable: false),
                    TestDate = table.Column<DateTime>(nullable: false),
                    TestType = table.Column<string>(maxLength: 50, nullable: false),
                    AverageSpeed = table.Column<double>(nullable: false),
                    PeakSpeed = table.Column<double>(nullable: false),
                    MinSpeed = table.Column<double>(nullable: false),
                    TotalBytesWritten = table.Column<long>(nullable: false),
                    TotalBytesRead = table.Column<long>(nullable: false),
                    TotalBytesTested = table.Column<long>(nullable: false),
                    ErrorCount = table.Column<int>(nullable: false),
                    Errors = table.Column<int>(nullable: false),
                    IsCompleted = table.Column<bool>(nullable: false),
                    IsArchived = table.Column<bool>(nullable: false),
                    HealthScore = table.Column<double>(nullable: false),
                    Grade = table.Column<string>(maxLength: 10, nullable: false),
                    Score = table.Column<int>(nullable: false),
                    CertificatePath = table.Column<string>(maxLength: 500, nullable: true),
                    SurfaceProfile = table.Column<string>(maxLength: 50, nullable: true),
                    SurfaceOperation = table.Column<string>(maxLength: 50, nullable: true),
                    SurfaceTechnology = table.Column<string>(maxLength: 50, nullable: true),
                    SecureErasePerformed = table.Column<bool>(nullable: false),
                    BytesProcessed = table.Column<long>(nullable: false),
                    TestResults = table.Column<string>(nullable: true)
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
                    Id = table.Column<int>(nullable: false),
                    CertificateNumber = table.Column<string>(maxLength: 64, nullable: false),
                    DiskCardId = table.Column<int>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false),
                    GeneratedAt = table.Column<DateTime>(nullable: false),
                    GeneratedBy = table.Column<string>(maxLength: 256, nullable: false),
                    DiskModel = table.Column<string>(maxLength: 256, nullable: false),
                    SerialNumber = table.Column<string>(maxLength: 128, nullable: false),
                    Capacity = table.Column<string>(maxLength: 32, nullable: false),
                    DiskType = table.Column<string>(maxLength: 32, nullable: false),
                    Firmware = table.Column<string>(maxLength: 64, nullable: false),
                    Interface = table.Column<string>(maxLength: 32, nullable: false),
                    TestType = table.Column<string>(maxLength: 64, nullable: false),
                    Grade = table.Column<string>(maxLength: 1, nullable: false),
                    Score = table.Column<double>(nullable: false),
                    HealthStatus = table.Column<string>(maxLength: 64, nullable: false),
                    TestDuration = table.Column<TimeSpan>(nullable: false),
                    AvgWriteSpeed = table.Column<double>(nullable: false),
                    MaxWriteSpeed = table.Column<double>(nullable: false),
                    AvgReadSpeed = table.Column<double>(nullable: false),
                    MaxReadSpeed = table.Column<double>(nullable: false),
                    TemperatureRange = table.Column<string>(maxLength: 32, nullable: false),
                    ErrorCount = table.Column<int>(nullable: false),
                    SmartPassed = table.Column<bool>(nullable: false),
                    PowerOnHours = table.Column<int>(nullable: false),
                    PowerCycles = table.Column<int>(nullable: false),
                    ReallocatedSectors = table.Column<int>(nullable: false),
                    PendingSectors = table.Column<int>(nullable: false),
                    SanitizationPerformed = table.Column<bool>(nullable: false),
                    SanitizationMethod = table.Column<string>(maxLength: 64, nullable: true),
                    DataVerified = table.Column<bool>(nullable: false),
                    PartitionScheme = table.Column<string>(maxLength: 32, nullable: true),
                    FileSystem = table.Column<string>(maxLength: 32, nullable: true),
                    VolumeLabel = table.Column<string>(maxLength: 256, nullable: true),
                    Status = table.Column<int>(nullable: false),
                    ValidUntil = table.Column<DateTime>(nullable: true),
                    PdfGenerated = table.Column<bool>(nullable: false),
                    PdfPath = table.Column<string>(maxLength: 512, nullable: true),
                    Notes = table.Column<string>(maxLength: 2000, nullable: true),
                    TechnicianAssessment = table.Column<string>(maxLength: 2000, nullable: true),
                    TechnicianAssessmentUpdatedAtUtc = table.Column<DateTime>(nullable: true),
                    SeekAvgLatencyMs = table.Column<double>(nullable: true),
                    SeekMinLatencyMs = table.Column<double>(nullable: true),
                    SeekMaxLatencyMs = table.Column<double>(nullable: true),
                    SeekStdDevLatencyMs = table.Column<double>(nullable: true),
                    SeekP95LatencyMs = table.Column<double>(nullable: true),
                    SeekTestSummary = table.Column<string>(nullable: true),
                    Sanitize1AvgWriteMBps = table.Column<double>(nullable: true),
                    Sanitize2AvgWriteMBps = table.Column<double>(nullable: true),
                    WriteSpeedChangePercent = table.Column<double>(nullable: true),
                    Sanitize1AvgReadMBps = table.Column<double>(nullable: true),
                    Sanitize2AvgReadMBps = table.Column<double>(nullable: true),
                    ReadSpeedChangePercent = table.Column<double>(nullable: true),
                    Sanitize1Errors = table.Column<int>(nullable: true),
                    Sanitize2Errors = table.Column<int>(nullable: true),
                    SmartDeltaSummary = table.Column<string>(nullable: true),
                    Recommended = table.Column<bool>(nullable: false),
                    RecommendationNotes = table.Column<string>(maxLength: 1024, nullable: true)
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
                    Id = table.Column<long>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false),
                    TestType = table.Column<int>(nullable: false),
                    Index = table.Column<int>(nullable: false),
                    SourceLba = table.Column<long>(nullable: false),
                    DestinationLba = table.Column<long>(nullable: false),
                    SeekDistance = table.Column<long>(nullable: false),
                    LatencyMs = table.Column<double>(nullable: false),
                    TimestampUtc = table.Column<DateTime>(nullable: false),
                    HasError = table.Column<bool>(nullable: false),
                    ErrorMessage = table.Column<string>(maxLength: 1024, nullable: true)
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
                    Id = table.Column<int>(nullable: false),
                    AttributeId = table.Column<int>(nullable: false),
                    AttributeName = table.Column<string>(maxLength: 128, nullable: false),
                    ValueBefore = table.Column<long>(nullable: false),
                    ValueAfter = table.Column<long>(nullable: false),
                    Change = table.Column<long>(nullable: false),
                    Warning = table.Column<string>(maxLength: 512, nullable: true),
                    TestSessionId = table.Column<int>(nullable: false)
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
                    Id = table.Column<int>(nullable: false),
                    DiskCardId = table.Column<int>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: true),
                    RetrievedAtUtc = table.Column<DateTime>(nullable: false),
                    IsHealthy = table.Column<bool>(nullable: false),
                    IsFailing = table.Column<bool>(nullable: false),
                    Temperature = table.Column<int>(nullable: true),
                    PowerOnHours = table.Column<int>(nullable: true),
                    PowerCycleCount = table.Column<int>(nullable: false),
                    ReallocatedSectorCount = table.Column<int>(nullable: true),
                    PendingSectorCount = table.Column<int>(nullable: true),
                    UncorrectableErrorCount = table.Column<int>(nullable: true),
                    WearLevelingCount = table.Column<int>(nullable: true),
                    AvailableSpare = table.Column<int>(nullable: true),
                    PercentageUsed = table.Column<int>(nullable: true),
                    MediaErrors = table.Column<int>(nullable: true),
                    UnsafeShutdowns = table.Column<int>(nullable: true)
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
                    Id = table.Column<int>(nullable: false),
                    Timestamp = table.Column<DateTime>(nullable: false),
                    TemperatureCelsius = table.Column<int>(nullable: false),
                    Phase = table.Column<string>(maxLength: 32, nullable: false),
                    ProgressPercent = table.Column<double>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false)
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
                    Id = table.Column<long>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false),
                    Phase = table.Column<int>(nullable: false),
                    StartStandardIndex = table.Column<int>(nullable: false),
                    EndStandardIndex = table.Column<int>(nullable: false),
                    StartProgressPercent = table.Column<double>(nullable: false),
                    EndProgressPercent = table.Column<double>(nullable: false),
                    StartBytesProcessed = table.Column<long>(nullable: false),
                    EndBytesProcessed = table.Column<long>(nullable: false),
                    StartLba512 = table.Column<long>(nullable: false),
                    EndLba512 = table.Column<long>(nullable: false),
                    DurationMs = table.Column<double>(nullable: false),
                    MinSpeedMBps = table.Column<double>(nullable: false),
                    MaxSpeedMBps = table.Column<double>(nullable: false),
                    AvgSpeedMBps = table.Column<double>(nullable: false),
                    EntrySpeedMBps = table.Column<double>(nullable: false),
                    ExitSpeedMBps = table.Column<double>(nullable: false),
                    MaxDeviationPercent = table.Column<double>(nullable: false),
                    SeverityScore = table.Column<double>(nullable: false),
                    OverlayGroup = table.Column<string>(maxLength: 128, nullable: true),
                    DefectType = table.Column<string>(maxLength: 128, nullable: true)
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
                    Id = table.Column<int>(nullable: false),
                    Timestamp = table.Column<DateTime>(nullable: false),
                    ErrorCode = table.Column<string>(maxLength: 32, nullable: false),
                    Message = table.Column<string>(maxLength: 1024, nullable: false),
                    Phase = table.Column<string>(maxLength: 32, nullable: false),
                    IsCritical = table.Column<bool>(nullable: false),
                    Details = table.Column<string>(maxLength: 2000, nullable: true),
                    TestSessionId = table.Column<int>(nullable: false)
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
                    Id = table.Column<int>(nullable: false),
                    Timestamp = table.Column<DateTime>(nullable: false),
                    SpeedMBps = table.Column<double>(nullable: false),
                    ProgressPercent = table.Column<double>(nullable: false),
                    BytesProcessed = table.Column<long>(nullable: false),
                    IsStalled = table.Column<bool>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false)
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
                    Id = table.Column<int>(nullable: false),
                    Timestamp = table.Column<DateTime>(nullable: false),
                    SpeedMBps = table.Column<double>(nullable: false),
                    ProgressPercent = table.Column<double>(nullable: false),
                    BytesProcessed = table.Column<long>(nullable: false),
                    IsStalled = table.Column<bool>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false)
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
                    Id = table.Column<long>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false),
                    Phase = table.Column<int>(nullable: false),
                    StartedAtUtc = table.Column<DateTime>(nullable: false),
                    EndedAtUtc = table.Column<DateTime>(nullable: false),
                    DurationMs = table.Column<double>(nullable: false),
                    StartProgressPercent = table.Column<double>(nullable: false),
                    EndProgressPercent = table.Column<double>(nullable: false),
                    BytesProcessed = table.Column<long>(nullable: false),
                    LastSpeedBeforeStallMBps = table.Column<double>(nullable: true),
                    FirstSpeedAfterStallMBps = table.Column<double>(nullable: true)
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
                    Id = table.Column<long>(nullable: false),
                    TestSessionId = table.Column<int>(nullable: false),
                    Phase = table.Column<int>(nullable: false),
                    SequenceIndex = table.Column<int>(nullable: false),
                    TimestampUtc = table.Column<DateTime>(nullable: false),
                    ElapsedMs = table.Column<double>(nullable: true),
                    ProgressPercent = table.Column<double>(nullable: false),
                    BytesProcessed = table.Column<long>(nullable: false),
                    SpeedMBps = table.Column<double>(nullable: false),
                    IsStalled = table.Column<bool>(nullable: false),
                    IsAnomaly = table.Column<bool>(nullable: false),
                    RetentionReason = table.Column<string>(maxLength: 64, nullable: true)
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
                    Id = table.Column<Guid>(nullable: false),
                    TestId = table.Column<Guid>(nullable: false),
                    PowerOnHours = table.Column<int>(nullable: false),
                    ReallocatedSectorCount = table.Column<long>(nullable: false),
                    PendingSectorCount = table.Column<long>(nullable: false),
                    UncorrectableErrorCount = table.Column<long>(nullable: false),
                    Temperature = table.Column<double>(nullable: false),
                    WearLevelingCount = table.Column<int>(nullable: true)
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
                    Id = table.Column<Guid>(nullable: false),
                    TestId = table.Column<Guid>(nullable: false),
                    ThroughputMbps = table.Column<double>(nullable: false),
                    Temperature = table.Column<int>(nullable: true),
                    ErrorCount = table.Column<int>(nullable: false),
                    BytesProcessed = table.Column<long>(nullable: false),
                    OffsetBytes = table.Column<long>(nullable: false),
                    BlockSizeBytes = table.Column<long>(nullable: false),
                    TimestampUtc = table.Column<DateTime>(nullable: true)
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
                    Id = table.Column<int>(nullable: false),
                    Name = table.Column<string>(maxLength: 128, nullable: false),
                    Value = table.Column<string>(maxLength: 64, nullable: false),
                    Status = table.Column<string>(maxLength: 32, nullable: false),
                    IsCritical = table.Column<bool>(nullable: false),
                    DiskCertificateId = table.Column<int>(nullable: false)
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
