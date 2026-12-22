using System.Collections.Generic;
using DiskChecker.Core.Models;
using DiskChecker.Core.Services;
using Xunit;

namespace DiskChecker.Tests;

public sealed class MediaCategoryClassificationTests
{
    private static SmartaData Smart(
        string deviceType = "SATA/ATA",
        int? rotationRate = null,
        int? wearLeveling = null,
        params string[] attributeNames)
    {
        var attributes = new List<SmartaAttributeItem>();
        foreach (var name in attributeNames)
            attributes.Add(new SmartaAttributeItem { Name = name });
        return new SmartaData
        {
            DeviceType = deviceType,
            RotationRate = rotationRate,
            PowerOnHours = 20_000,
            IsHealthy = true,
            IsSmartAvailable = true,
            WearLevelingCount = wearLeveling,
            Attributes = attributes
        };
    }

    [Fact]
    public void SataSsdWithoutWearMetricsUsesSolidStateProfileFromRotationRate()
    {
        var rating = new QualityCalculator().CalculateQuality(Smart(rotationRate: 0))!;

        Assert.Equal(QualityGrade.A, rating.Grade);
        Assert.Equal(97, rating.Score, 3);
    }

    [Fact]
    public void HddWithVendorWearAttributeAndRotationRateUsesRotationalProfile()
    {
        var rating = new QualityCalculator().CalculateQuality(
            Smart(rotationRate: 7200, wearLeveling: 100))!;

        Assert.Equal(QualityGrade.B, rating.Grade);
        Assert.Equal(89, rating.Score, 3);
    }

    [Fact]
    public void HddWithRotationalAttributeWinsOverVendorWearAttribute()
    {
        var rating = new QualityCalculator().CalculateQuality(
            Smart(wearLeveling: 100, attributeNames: "Spin_Up_Time"))!;

        Assert.Equal(QualityGrade.B, rating.Grade);
        Assert.Equal(89, rating.Score, 3);
    }

    [Fact]
    public void DeclaredSsdDeviceTypeUsesSolidStateProfileWithoutWearMetrics()
    {
        var rating = new QualityCalculator().CalculateQuality(
            Smart(deviceType: "SSD", attributeNames: "Media_Wearout_Indicator"))!;

        Assert.Equal(QualityGrade.A, rating.Grade);
        Assert.Equal(97, rating.Score, 3);
    }
}
