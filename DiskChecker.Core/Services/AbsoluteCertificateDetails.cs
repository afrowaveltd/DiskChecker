using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DiskChecker.Core.Interfaces;
using DiskChecker.Core.Models;

namespace DiskChecker.Core.Services;

/// <summary>Phase-specific evidence; a missing historical phase stays missing.</summary>
public sealed record AbsoluteCertificateDetails(
    IReadOnlyList<SeekTestResult?> Seeks,
    SanitizationResult? First,
    SanitizationResult? Second,
    SmartaData? Before,
    SmartaData? After)
{
    public static bool IsAbsolute(DiskCertificate c) =>
        string.Equals(c.TestType, nameof(TestType.AbsoluteDestructive), StringComparison.OrdinalIgnoreCase) ||
        c.TestType.Contains("Absolutní destruktivní", StringComparison.OrdinalIgnoreCase);

    public static void Hydrate(DiskCertificate certificate, TestSession session)
    {
        if (session.TestType != TestType.AbsoluteDestructive || certificate.TestSessionId != session.Id ||
            certificate.DiskCardId != session.DiskCardId) return;

        var envelope = Read<SeekEnvelope>(session.SeekResultsJson, 16_000_000);
        var first = Read<SanitizationResult>(session.Sanitize1ResultJson, 2_000_000);
        var second = Read<SanitizationResult>(session.Sanitize2ResultJson, 2_000_000);
        certificate.AbsoluteDetails = new AbsoluteCertificateDetails(
            new[] { envelope?.FullStroke, envelope?.Random, envelope?.Skip }, first, second,
            session.SmartBefore, session.SmartAfter);
        if (first != null)
        {
            certificate.Sanitize1WritePoints = first.CertificateWritePoints.Take(512).ToList();
            certificate.Sanitize1ReadPoints = first.CertificateReadPoints.Take(512).ToList();
        }
        if (second != null)
        {
            certificate.Sanitize2WritePoints = second.CertificateWritePoints.Take(512).ToList();
            certificate.Sanitize2ReadPoints = second.CertificateReadPoints.Take(512).ToList();
        }
    }

    private static T? Read<T>(string? json, int limit) where T : class
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > limit) return null;
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    private sealed class SeekEnvelope
    {
        public SeekTestResult? FullStroke { get; set; }
        public SeekTestResult? Random { get; set; }
        public SeekTestResult? Skip { get; set; }
    }
}
