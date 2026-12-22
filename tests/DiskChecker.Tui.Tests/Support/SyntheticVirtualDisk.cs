using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace DiskChecker.Tui.Tests.Support;

/// <summary>
/// Deterministic synthetic MBR disk (no mount, no privileges) holding an EFI System
/// partition (type 0xEF with a FAT32 boot sector) and an NTFS partition (type 0x07 with
/// an NTFS boot sector). Used to prove that backup, restore and the safe destructive
/// round-trip preserve partition tables and filesystem data byte-for-byte.
/// </summary>
internal static class SyntheticVirtualDisk
{
    public const int SectorSize = 512;
    public const long SizeBytes = 6L * 1024 * 1024;
    public const uint EfiStartLba = 2048;
    public const uint EfiSectors = 4096;
    public const uint NtfsStartLba = 6144;
    public const uint NtfsSectors = 6144;
    public const byte EfiPartitionType = 0xEF;
    public const byte NtfsPartitionType = 0x07;
    public const string EfiMarker = "EFI/BOOT/BOOTX64.EFI";
    public const string NtfsMarker = "SYNTHETIC_NTFS_FILE_FILE0";
    private const string MbrMarker = "SYNTHETIC-MBR";

    public static byte[] Build()
    {
        var disk = new byte[SizeBytes];
        uint state = 0xC0FFEE01;
        for (int i = 0; i < disk.Length; i++)
        {
            state = unchecked(state * 1664525 + 1013904223);
            disk[i] = (byte)(state >> 24);
        }

        WriteMbr(disk);
        WriteEfiBootSector(disk);
        WriteNtfsBootSector(disk);
        WritePartitionPayloads(disk);
        return disk;
    }

    public static string Create(string directory, string fileName = "virtual-mbr-efi-ntfs.img")
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        File.WriteAllBytes(path, Build());
        return path;
    }

    public static void AssertPartitionedDiskIntact(byte[] disk)
    {
        Assert.Equal(SizeBytes, disk.Length);

        var efiEntry = disk.AsSpan(446, 16);
        Assert.Equal(EfiPartitionType, efiEntry[4]);
        Assert.Equal(EfiStartLba, BinaryPrimitives.ReadUInt32LittleEndian(efiEntry[8..]));
        Assert.Equal(EfiSectors, BinaryPrimitives.ReadUInt32LittleEndian(efiEntry[12..]));

        var ntfsEntry = disk.AsSpan(462, 16);
        Assert.Equal(NtfsPartitionType, ntfsEntry[4]);
        Assert.Equal(NtfsStartLba, BinaryPrimitives.ReadUInt32LittleEndian(ntfsEntry[8..]));
        Assert.Equal(NtfsSectors, BinaryPrimitives.ReadUInt32LittleEndian(ntfsEntry[12..]));
        Assert.Equal((byte)0x55, disk[510]);
        Assert.Equal((byte)0xAA, disk[511]);
        Assert.Equal(MbrMarker, Encoding.ASCII.GetString(disk, 400, MbrMarker.Length));

        int efiOffset = (int)EfiStartLba * SectorSize;
        Assert.Equal("FAT32   ", Encoding.ASCII.GetString(disk, efiOffset + 82, 8));
        Assert.Equal("EFI SYSTEM ", Encoding.ASCII.GetString(disk, efiOffset + 71, 11));
        Assert.Equal((byte)0x55, disk[efiOffset + 510]);
        Assert.Equal((byte)0xAA, disk[efiOffset + 511]);

        int ntfsOffset = (int)NtfsStartLba * SectorSize;
        Assert.Equal("NTFS    ", Encoding.ASCII.GetString(disk, ntfsOffset + 3, 8));
        Assert.Equal((byte)0x55, disk[ntfsOffset + 510]);
        Assert.Equal((byte)0xAA, disk[ntfsOffset + 511]);

        Assert.Equal(EfiMarker, Encoding.ASCII.GetString(disk, efiOffset + 0x4000, EfiMarker.Length));
        Assert.Equal(NtfsMarker, Encoding.ASCII.GetString(disk, ntfsOffset + 0x8000, NtfsMarker.Length));
    }

    private static void WriteMbr(byte[] disk)
    {
        Encoding.ASCII.GetBytes(MbrMarker).CopyTo(disk.AsSpan(400));

        disk[446] = 0x80; // active EFI partition
        disk[446 + 4] = EfiPartitionType;
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(446 + 8, 4), EfiStartLba);
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(446 + 12, 4), EfiSectors);

        disk[462] = 0x00; // NTFS data partition
        disk[462 + 4] = NtfsPartitionType;
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(462 + 8, 4), NtfsStartLba);
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(462 + 12, 4), NtfsSectors);

        disk[510] = 0x55;
        disk[511] = 0xAA;
    }

    private static void WriteEfiBootSector(byte[] disk)
    {
        int offset = (int)EfiStartLba * SectorSize;
        disk[offset] = 0xEB;
        disk[offset + 1] = 0x58;
        disk[offset + 2] = 0x90;
        Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(disk.AsSpan(offset + 3));
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 11, 2), SectorSize);
        disk[offset + 13] = 8; // sectors per cluster
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 14, 2), 32); // reserved
        disk[offset + 16] = 2; // FAT copies
        disk[offset + 21] = 0xF8;
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(offset + 32, 4), EfiSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(offset + 36, 4), 32); // FAT size
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(offset + 44, 4), 2); // root cluster
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 48, 2), 1); // FSInfo
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 50, 2), 6); // backup boot
        disk[offset + 64] = 0x80;
        disk[offset + 66] = 0x29;
        Encoding.ASCII.GetBytes("EFI SYSTEM ").CopyTo(disk.AsSpan(offset + 71));
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(disk.AsSpan(offset + 82));
        disk[offset + 510] = 0x55;
        disk[offset + 511] = 0xAA;
    }

    private static void WriteNtfsBootSector(byte[] disk)
    {
        int offset = (int)NtfsStartLba * SectorSize;
        disk[offset] = 0xEB;
        disk[offset + 1] = 0x52;
        disk[offset + 2] = 0x90;
        Encoding.ASCII.GetBytes("NTFS    ").CopyTo(disk.AsSpan(offset + 3));
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 11, 2), SectorSize);
        disk[offset + 13] = 8; // sectors per cluster
        disk[offset + 21] = 0xF8;
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 24, 2), 63);
        BinaryPrimitives.WriteUInt16LittleEndian(disk.AsSpan(offset + 26, 2), 255);
        BinaryPrimitives.WriteUInt32LittleEndian(disk.AsSpan(offset + 28, 4), NtfsStartLba);
        BinaryPrimitives.WriteUInt64LittleEndian(disk.AsSpan(offset + 40, 8), NtfsSectors);
        BinaryPrimitives.WriteUInt64LittleEndian(disk.AsSpan(offset + 48, 8), 4); // MFT LCN
        BinaryPrimitives.WriteUInt64LittleEndian(disk.AsSpan(offset + 56, 8), 2); // MFTMirr LCN
        disk[offset + 64] = 0xF6; // -10 clusters per file record
        disk[offset + 68] = 1; // clusters per index buffer
        BinaryPrimitives.WriteUInt64LittleEndian(disk.AsSpan(offset + 72, 8), 0x1122334455667788);
        disk[offset + 510] = 0x55;
        disk[offset + 511] = 0xAA;
    }

    private static void WritePartitionPayloads(byte[] disk)
    {
        int efiOffset = (int)EfiStartLba * SectorSize;
        int ntfsOffset = (int)NtfsStartLba * SectorSize;
        Encoding.ASCII.GetBytes(EfiMarker).CopyTo(disk.AsSpan(efiOffset + 0x4000));
        Encoding.ASCII.GetBytes("SYNTHETIC_EFI_LOADER_BINARY_PAYLOAD").CopyTo(disk.AsSpan(efiOffset + 0x4100));
        Encoding.ASCII.GetBytes(NtfsMarker).CopyTo(disk.AsSpan(ntfsOffset + 0x8000));
        Encoding.ASCII.GetBytes("SYNTHETIC_NTFS_USER_DOCUMENT_CONTENT").CopyTo(disk.AsSpan(ntfsOffset + 0x8100));
    }
}
