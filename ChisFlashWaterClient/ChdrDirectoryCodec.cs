using System.Buffers.Binary;
using System.Text;

namespace ChisFlashWaterClient;

/// <summary>CHDR v2 单个 SPI 存档槽归属记录（8 字节；全 0xFF 表示尚无存档）。</summary>
internal readonly record struct ChdrSaveOwner(string GameCode, uint RomCrc32, bool IsEmpty)
{
    internal static readonly ChdrSaveOwner Empty = new("", 0xFFFF_FFFFu, true);
}

/// <summary>CHDR v2 单个游戏条目（168 字节，条目索引 i 永久对应 SPI 存档槽 i）。</summary>
internal sealed record ChdrEntry(
    int SlotIndex,
    bool InUse,
    byte BucketCount,
    byte[] Buckets,
    byte SaveType,
    uint Order,
    uint RomSize,
    uint RomCrc32,
    string GameCode,
    byte UpperDieMask,
    byte CoverBank,
    string Name)
{
    internal static ChdrEntry Empty(int slotIndex) =>
        new(slotIndex, false, 0, new byte[ChdrDirectoryCodec.MaxGameBuckets], 0, 0, 0, 0, "", 0, 0, "");

    internal int GetPhysicalBucket(int window)
    {
        if ((uint)window >= ChdrDirectoryCodec.MaxGameBuckets)
            throw new ArgumentOutOfRangeException(nameof(window));
        int id = Buckets[window];
        int die = (UpperDieMask >> window) & 1;
        return id + die * 32;
    }
}

/// <summary>CHDR v2 目录主体（11120 字节；兼容从 5488 字节 v1 自动升级）。</summary>
internal sealed class ChdrDirectory
{
    internal uint Version { get; set; } = ChdrDirectoryCodec.CurrentVersion;
    internal uint Seq { get; set; }
    internal uint NextOrder { get; set; }
    internal uint MenuSize { get; set; }
    internal byte Reserved2Byte0 { get; set; }
    internal ChdrSaveOwner[] Owners { get; }
    internal ChdrEntry[] Entries { get; }
    internal string? MenuFileName { get; set; }

    internal ChdrDirectory()
    {
        Owners = new ChdrSaveOwner[ChdrDirectoryCodec.EntryCount];
        Entries = new ChdrEntry[ChdrDirectoryCodec.EntryCount];
        for (int i = 0; i < ChdrDirectoryCodec.EntryCount; i++)
        {
            Owners[i] = ChdrSaveOwner.Empty;
            Entries[i] = ChdrEntry.Empty(i);
        }
    }

    internal int ActiveGameCount => Entries.Count(e => e.InUse);
    internal int FindFreeEntry()
    {
        for (int i = 0; i < Entries.Length; i++)
            if (!Entries[i].InUse) return i;
        return -1;
    }
}

/// <summary>
/// Chimera / WaterLink MTP 游戏目录 CHDR v2 纯编解码器。
/// 严格对齐 src/firmware/chimera-ausar-v0.1-src/common/chdir.h、chdir.c、chdir_write.c 与 docs/directory-format.md。
/// </summary>
internal static class ChdrDirectoryCodec
{
    internal const uint NorBlockBytes = 0x20000u;     // 128 KiB 擦除块
    internal const uint NorPageBytes = 0x400u;        // 1 KiB 编程页
    internal const uint BucketBytes = 0x400000u;      // 4 MiB 桶
    internal const int BucketCount = 160;             // 五片 01G 最大 160 桶
    internal const int FirstGameBucket = 1;           // 桶 0 为菜单 + 元数据

    internal const uint CopyAAddress = 29u * NorBlockBytes;       // 0x3A0000
    internal const uint CopyBAddress = 30u * NorBlockBytes;       // 0x3C0000
    internal const uint StatusAddress = 31u * NorBlockBytes;      // 0x3E0000
    internal const uint LegacyCopyAAddress = 8u * NorBlockBytes;  // 0x100000
    internal const uint LegacyCopyBAddress = 9u * NorBlockBytes;  // 0x120000
    internal const uint CommitOffset = 0x10000u;

    internal const int EntryCount = 63;
    internal const int LegacyV1EntryCount = 31;
    internal const int MaxGameBuckets = 8;
    internal const int MaxNameUnits = 64;
    internal const int MaxMenuNameUnits = MaxNameUnits + 4;

    internal const uint MagicChdr = 0x52444843u;      // "CHDR"
    internal const uint MagicChcm = 0x4D434843u;      // "CHCM"
    internal const uint CurrentVersion = 2u;

    internal const int HeaderSize = 32;
    internal const int OwnerSize = 8;
    internal const int EntrySize = 168;
    internal const int DirSizeV2 = HeaderSize + EntryCount * (OwnerSize + EntrySize);           // 11120 B
    internal const int DirSizeV1 = HeaderSize + LegacyV1EntryCount * (OwnerSize + EntrySize);   // 5488 B
    internal const int CommitSize = 32;

    internal static uint ComputeCrc32(ReadOnlySpan<byte> data) => HapticBankCodec.ComputeCrc32(data);

    /// <summary>校验单份 CHDR 副本（body + 0x10000 处的 commit + 可选 menu_name），兼容 v1 与 v2。</summary>
    internal static bool TryParseCopy(
        ReadOnlySpan<byte> bodyRegion,
        ReadOnlySpan<byte> commitRegion,
        out ChdrDirectory? directory)
    {
        directory = null;
        if (commitRegion.Length < CommitSize) return false;

        uint commitMagic = BinaryPrimitives.ReadUInt32LittleEndian(commitRegion.Slice(0, 4));
        if (commitMagic != MagicChcm) return false;

        uint selfCrcExpected = BinaryPrimitives.ReadUInt32LittleEndian(commitRegion.Slice(28, 4));
        if (ComputeCrc32(commitRegion[..28]) != selfCrcExpected) return false;

        uint commitSeq = BinaryPrimitives.ReadUInt32LittleEndian(commitRegion.Slice(4, 4));
        uint bodyLen = BinaryPrimitives.ReadUInt32LittleEndian(commitRegion.Slice(8, 4));
        uint bodyCrcExpected = BinaryPrimitives.ReadUInt32LittleEndian(commitRegion.Slice(12, 4));
        if (bodyLen != DirSizeV2 && bodyLen != DirSizeV1) return false;
        if (bodyRegion.Length < bodyLen) return false;

        var body = bodyRegion[..(int)bodyLen];
        if (ComputeCrc32(body) != bodyCrcExpected) return false;

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(0, 4));
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4, 2));
        ushort entrySize = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2));
        uint seq = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8, 4));
        uint nextOrder = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(12, 4));
        byte entryCount = body[16];
        uint menuSize = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(20, 4));
        byte reserved2Byte0 = body[24];

        if (magic != MagicChdr || entrySize != EntrySize || seq != commitSeq) return false;
        bool isV1 = bodyLen == DirSizeV1;
        if (isV1 && (version != 1 || entryCount != LegacyV1EntryCount)) return false;
        if (!isV1 && (version != CurrentVersion || entryCount != EntryCount)) return false;

        int parsedCount = isV1 ? LegacyV1EntryCount : EntryCount;
        var dir = new ChdrDirectory
        {
            Version = CurrentVersion,
            Seq = seq,
            NextOrder = nextOrder,
            MenuSize = menuSize,
            Reserved2Byte0 = reserved2Byte0,
        };

        int ownersOffset = HeaderSize;
        int entriesOffset = ownersOffset + parsedCount * OwnerSize;
        for (int i = 0; i < parsedCount; i++)
        {
            var ow = body.Slice(ownersOffset + i * OwnerSize, OwnerSize);
            bool empty = true;
            for (int b = 0; b < OwnerSize; b++)
                if (ow[b] != 0xFF) { empty = false; break; }
            dir.Owners[i] = empty
                ? ChdrSaveOwner.Empty
                : new ChdrSaveOwner(DecodeAsciiCode(ow[..4]), BinaryPrimitives.ReadUInt32LittleEndian(ow.Slice(4, 4)), false);
        }

        for (int i = 0; i < parsedCount; i++)
        {
            var en = body.Slice(entriesOffset + i * EntrySize, EntrySize);
            byte inUse = en[0];
            if (inUse == 0) continue;
            if (inUse != 1) return false;

            byte bucketCount = en[1];
            byte[] buckets = en.Slice(2, MaxGameBuckets).ToArray();
            byte saveType = en[10];
            byte nameLen = en[11];
            uint order = BinaryPrimitives.ReadUInt32LittleEndian(en.Slice(12, 4));
            uint romSize = BinaryPrimitives.ReadUInt32LittleEndian(en.Slice(16, 4));
            uint romCrc = BinaryPrimitives.ReadUInt32LittleEndian(en.Slice(20, 4));
            string gameCode = DecodeAsciiCode(en.Slice(24, 4));
            byte upperDieMask = en[28];
            byte coverBank = isV1 ? (byte)0 : en[29];
            if (nameLen == 0 || nameLen > MaxNameUnits) return false;
            string name = Encoding.Unicode.GetString(en.Slice(40, nameLen * 2));

            dir.Entries[i] = new ChdrEntry(i, true, bucketCount, buckets, saveType, order, romSize, romCrc,
                gameCode, upperDieMask, coverBank, name);
        }

        // 解析可选菜单原名（紧跟在 32B commit 之后）
        if (commitRegion.Length >= CommitSize + 2)
        {
            ushort menuNameLen = BinaryPrimitives.ReadUInt16LittleEndian(commitRegion.Slice(CommitSize, 2));
            if (menuNameLen is >= 1 and <= MaxMenuNameUnits && commitRegion.Length >= CommitSize + 2 + menuNameLen * 2)
                dir.MenuFileName = Encoding.Unicode.GetString(commitRegion.Slice(CommitSize + 2, menuNameLen * 2));
        }

        if (!IsSane(dir, isV1Source: isV1)) return false;
        directory = dir;
        return true;
    }

    /// <summary>在 A/B 两份副本中选出合法且 seq 更大的一份（0=A，1=B，-1=无有效副本）。</summary>
    internal static int SelectCurrentCopy(
        ReadOnlySpan<byte> bodyA, ReadOnlySpan<byte> commitA,
        ReadOnlySpan<byte> bodyB, ReadOnlySpan<byte> commitB,
        out ChdrDirectory? current)
    {
        bool okA = TryParseCopy(bodyA, commitA, out var dirA);
        bool okB = TryParseCopy(bodyB, commitB, out var dirB);
        if (okA && okB)
        {
            if (dirB!.Seq > dirA!.Seq) { current = dirB; return 1; }
            current = dirA; return 0;
        }
        if (okB) { current = dirB; return 1; }
        if (okA) { current = dirA; return 0; }
        current = null;
        return -1;
    }

    /// <summary>对齐 chd_dir_sane：检查桶号范围、防双占用、upper_die_mask 与 rom_size 区间。</summary>
    internal static bool IsSane(ChdrDirectory dir, bool isV1Source = false)
    {
        var used = new bool[BucketCount];
        for (int i = 0; i < EntryCount; i++)
        {
            var e = dir.Entries[i];
            if (!e.InUse) continue;
            if (e.BucketCount is < 1 or > MaxGameBuckets) return false;
            if (string.IsNullOrEmpty(e.Name) || e.Name.Length > MaxNameUnits) return false;
            uint maxBytes = (uint)e.BucketCount * BucketBytes;
            uint minExclusiveBytes = (uint)(e.BucketCount - 1) * BucketBytes;
            if (e.RomSize == 0 || e.RomSize > maxBytes || e.RomSize <= minExclusiveBytes) return false;

            for (int j = 0; j < e.BucketCount; j++)
            {
                if (((e.UpperDieMask >> j) & 1) != 0 && e.Buckets[j] >= 32) return false;
                int b = e.GetPhysicalBucket(j);
                if (b < FirstGameBucket || b >= BucketCount) return false;
                if (isV1Source && b >= 32) return false;
                if (used[b]) return false;
                used[b] = true;
            }
        }
        return true;
    }

    /// <summary>序列化 CHDR v2 目录正文（11120 字节）。</summary>
    internal static byte[] EncodeDirectory(ChdrDirectory dir)
    {
        if (!IsSane(dir))
            throw new InvalidOperationException("CHDR v2 directory failed sanity check.");

        byte[] buf = new byte[DirSizeV2];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), MagicChdr);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), (ushort)CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), EntrySize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), dir.Seq);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), dir.NextOrder);
        buf[16] = EntryCount;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20, 4), dir.MenuSize);
        buf[24] = dir.Reserved2Byte0;

        int ownersOffset = HeaderSize;
        for (int i = 0; i < EntryCount; i++)
        {
            var ow = dir.Owners[i];
            var dest = buf.AsSpan(ownersOffset + i * OwnerSize, OwnerSize);
            if (ow.IsEmpty)
            {
                dest.Fill(0xFF);
            }
            else
            {
                WriteAsciiCode(dest[..4], ow.GameCode);
                BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(4, 4), ow.RomCrc32);
            }
        }

        int entriesOffset = ownersOffset + EntryCount * OwnerSize;
        for (int i = 0; i < EntryCount; i++)
        {
            var e = dir.Entries[i];
            if (!e.InUse) continue;
            var dest = buf.AsSpan(entriesOffset + i * EntrySize, EntrySize);
            dest[0] = 1;
            dest[1] = e.BucketCount;
            e.Buckets.AsSpan(0, Math.Min(e.Buckets.Length, MaxGameBuckets)).CopyTo(dest.Slice(2, MaxGameBuckets));
            dest[10] = e.SaveType;
            byte[] nameBytes = Encoding.Unicode.GetBytes(e.Name);
            int units = Math.Min(nameBytes.Length / 2, MaxNameUnits);
            dest[11] = (byte)units;
            BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(12, 4), e.Order);
            BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(16, 4), e.RomSize);
            BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(20, 4), e.RomCrc32);
            WriteAsciiCode(dest.Slice(24, 4), e.GameCode);
            dest[28] = e.UpperDieMask;
            dest[29] = e.CoverBank;
            nameBytes.AsSpan(0, units * 2).CopyTo(dest.Slice(40, units * 2));
        }
        return buf;
    }

    /// <summary>生成 32 字节 CHCM 提交记录 + 可选菜单原名（对齐 chdir_write.c，保留区填 0xFF）。</summary>
    internal static byte[] EncodeCommitRecord(ReadOnlySpan<byte> encodedBody, uint seq, string? menuFileName = null)
    {
        if (encodedBody.Length != DirSizeV2)
            throw new ArgumentException($"Encoded CHDR v2 body must be {DirSizeV2} bytes.", nameof(encodedBody));

        int extraLen = 0;
        byte[]? menuNameBytes = null;
        if (!string.IsNullOrEmpty(menuFileName))
        {
            menuNameBytes = Encoding.Unicode.GetBytes(menuFileName);
            int units = menuNameBytes.Length / 2;
            if (units > MaxMenuNameUnits)
                throw new ArgumentException($"Menu filename exceeds {MaxMenuNameUnits} UTF-16 units.", nameof(menuFileName));
            extraLen = 2 + units * 2;
        }

        byte[] rec = new byte[CommitSize + extraLen];
        rec.AsSpan(0, CommitSize).Fill(0xFF);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(0, 4), MagicChcm);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(4, 4), seq);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(8, 4), (uint)encodedBody.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(12, 4), ComputeCrc32(encodedBody));
        BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(28, 4), ComputeCrc32(rec.AsSpan(0, 28)));

        if (menuNameBytes is not null)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rec.AsSpan(CommitSize, 2), (ushort)(menuNameBytes.Length / 2));
            menuNameBytes.CopyTo(rec.AsSpan(CommitSize + 2));
        }
        return rec;
    }

    private static string DecodeAsciiCode(ReadOnlySpan<byte> fourBytes)
    {
        Span<char> chars = stackalloc char[4];
        int len = 0;
        for (int i = 0; i < 4; i++)
        {
            byte b = fourBytes[i];
            if (b is >= 0x20 and <= 0x7E) chars[len++] = (char)b;
        }
        return new string(chars[..len]);
    }

    private static void WriteAsciiCode(Span<byte> dest, string code)
    {
        dest.Clear();
        for (int i = 0; i < 4 && i < code.Length; i++)
            dest[i] = (byte)code[i];
    }
}
