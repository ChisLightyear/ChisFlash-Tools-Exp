using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

/// <summary>SuperFW NOR 游戏存档类型（对齐 SuperFW common.h EnumSavetype）。</summary>
internal enum SuperChisSaveMode : byte
{
    None = 0,
    Sram = 1,
    Eeprom4K = 2,
    Eeprom64K = 3,
    Flash512K = 4,
    Flash1024K = 5,
    Unknown = 7,
}

/// <summary>SuperFW 固件头解析结果（位于块 0 偏移 0xC0..0xFF）。</summary>
internal sealed record SuperFwHeaderInfo(
    uint BranchOp,
    uint Version,
    uint GitVersion,
    uint FirmwareSize,
    string HardwareVariant,
    string FirmwareVariant,
    byte[] TruncatedSha256,
    string Magic)
{
    internal string VersionText => $"v0.{Version:D2}";
    internal string ShortSummary =>
        $"SuperFW {VersionText} ({HardwareVariant}/{FirmwareVariant} · {GitVersion:X8})";
}

/// <summary>SuperFW NOR 目录中的单个游戏条目（严格对齐 flash_mgr.h t_flash_game_entry，276 字节）。</summary>
internal sealed record SuperChisGameEntry(
    string GameCode,
    byte GameVersion,
    byte BlockCount,
    byte Attributes,
    byte BaseNameOffset,
    uint EntryAddress,
    byte[] BlockMap,
    string GameName)
{
    internal const byte AttrDirectSave = 0x80;
    internal const byte AttrInGameMenu = 0x40;
    internal const byte AttrRtc = 0x20;
    internal const byte AttrSaveTypeMask = 0x07;

    internal bool UsesDirectSave => (Attributes & AttrDirectSave) != 0;
    internal bool UsesInGameMenu => (Attributes & AttrInGameMenu) != 0;
    internal bool UsesRtc => (Attributes & AttrRtc) != 0;
    internal SuperChisSaveMode SaveMode => (SuperChisSaveMode)(Attributes & AttrSaveTypeMask);

    internal IReadOnlyList<byte> UsedBlocks =>
        BlockMap.Where(b => b is >= 1 and < SuperChisLayout.TotalBlockCount)
            .Distinct()
            .ToArray();

    internal string DisplayBaseName
    {
        get
        {
            if (string.IsNullOrEmpty(GameName))
                return GameCode;
            byte[] utf8 = Encoding.UTF8.GetBytes(GameName);
            if (BaseNameOffset > 0 && BaseNameOffset < utf8.Length)
            {
                string sliced = Encoding.UTF8.GetString(utf8, BaseNameOffset, utf8.Length - BaseNameOffset);
                if (!string.IsNullOrWhiteSpace(sliced))
                    return sliced;
            }
            int sep = GameName.LastIndexOfAny(['/', '\\']);
            return sep >= 0 && sep + 1 < GameName.Length ? GameName[(sep + 1)..] : GameName;
        }
    }

    internal string FormatSaveAndAttrSummary()
    {
        string saveText = SaveMode switch
        {
            SuperChisSaveMode.None => LocalizedText.T("client", "id_none", "None"),
            SuperChisSaveMode.Sram => "SRAM 32K",
            SuperChisSaveMode.Eeprom4K => "EEPROM 4K",
            SuperChisSaveMode.Eeprom64K => "EEPROM 64K",
            SuperChisSaveMode.Flash512K => "FLASH 512K",
            SuperChisSaveMode.Flash1024K => "FLASH 1M",
            _ => LocalizedText.T("client", "id_unknown", "Unknown"),
        };
        return saveText;
    }

    internal string FormatAttributeBadges()
    {
        var list = new List<string>(3);
        if (UsesInGameMenu) list.Add("IGM");
        if (UsesRtc) list.Add("RTC");
        if (UsesDirectSave) list.Add("DSAVE");
        return list.Count > 0 ? string.Join(" · ", list) : "NOR";
    }
}

/// <summary>SuperFW NOR 元数据目录快照（对齐 flash_mgr.h t_reg_entry）。</summary>
internal sealed class SuperChisToc
{
    public uint[] WriteCycles { get; init; } = new uint[SuperChisLayout.TotalBlockCount];
    public List<SuperChisGameEntry> Games { get; init; } = [];
    public int ActiveOffset { get; set; } = -1;
    public int NextAppendOffset { get; set; }
    public int RecordCount { get; set; }
    public bool TrailingCorrupted { get; set; }

    internal SuperChisToc Clone() => new()
    {
        WriteCycles = (uint[])WriteCycles.Clone(),
        Games = Games.Select(g => g with { BlockMap = (byte[])g.BlockMap.Clone() }).ToList(),
        ActiveOffset = ActiveOffset,
        NextAppendOffset = NextAppendOffset,
        RecordCount = RecordCount,
        TrailingCorrupted = TrailingCorrupted,
    };

    internal HashSet<byte> GetUsedBlocks()
    {
        var used = new HashSet<byte>();
        foreach (var game in Games)
        {
            foreach (byte b in game.UsedBlocks)
                used.Add(b);
        }
        return used;
    }

    internal int UsedBlockCount => GetUsedBlocks().Count;
    internal int FreeBlockCount => Math.Max(0, (SuperChisLayout.TotalBlockCount - 1) - UsedBlockCount);
}

/// <summary>SuperChis 128 MiB NOR 与 128 KiB 双 Bank FRAM 的固定布局常量。</summary>
internal static class SuperChisLayout
{
    internal const int TotalCapacityBytes = 128 * 1024 * 1024;
    internal const int BlockSizeBytes = 4 * 1024 * 1024;
    internal const int TotalBlockCount = 32;
    internal const int GameBlockCount = TotalBlockCount - 1;
    internal const int MaxGameBlocks = 8;
    internal const int MaxGameEntries = 32;

    internal const int FirmwareOffsetBytes = 0x000000;
    internal const int FirmwareMaxBytes = 0x200000;
    internal const int FirmwareHeaderOffset = 0xC0;
    internal const int FirmwareHeaderSize = 64;

    internal const int MetadataOffsetBytes = 0x200000;
    internal const int MetadataAreaBytes = 0x200000;
    internal const uint NorEntryMagic = 0x6A7E60D1u;
    internal const int EntryHeaderBytes = 12 + TotalBlockCount * 4; // 140
    internal const int GameEntryBytes = 4 + 1 + 1 + 1 + 1 + 4 + MaxGameBlocks + 256; // 276

    internal const int FramCapacityBytes = 128 * 1024;
    internal const int FramBankBytes = 64 * 1024;
    internal const int DefaultSectorSizeBytes = 128 * 1024;
    internal const int DefaultBufferWriteBytes = 512;

    internal const int SdramBankSizeBytes = 8 * 1024 * 1024;
    internal const int SdramBankCount = 4;
}

/// <summary>SuperFW 固件头解析与完整性校验积木。</summary>
internal static class SuperFwCodec
{
    private const string ExpectedMagic = "SUPERFW~DAVIDGF";
    private const int ChecksumFieldOffset = 0xE0;
    private const int ChecksumFieldLength = 16;
    private const int MagicFieldOffset = 0xF0;

    internal static bool TryParseHeader(ReadOnlySpan<byte> romAtZero, out SuperFwHeaderInfo? info)
    {
        info = null;
        if (romAtZero.Length < SuperChisLayout.FirmwareHeaderOffset + SuperChisLayout.FirmwareHeaderSize)
            return false;

        var hdr = romAtZero.Slice(SuperChisLayout.FirmwareHeaderOffset, SuperChisLayout.FirmwareHeaderSize);
        string magic = ReadNullTerminatedAscii(hdr.Slice(0x30, 16));
        if (!string.Equals(magic, ExpectedMagic, StringComparison.Ordinal))
            return false;

        uint branch = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(0x00, 4));
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(0x04, 4));
        uint git = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(0x08, 4));
        uint fwSize = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(0x0C, 4));
        string hwVar = ReadNullTerminatedAscii(hdr.Slice(0x10, 4));
        string fwVar = ReadNullTerminatedAscii(hdr.Slice(0x14, 4));
        byte[] sha = hdr.Slice(0x20, 16).ToArray();

        info = new SuperFwHeaderInfo(branch, version, git, fwSize, hwVar, fwVar, sha, magic);
        return true;
    }

    internal static bool ValidateFirmwareImage(ReadOnlySpan<byte> image, out SuperFwHeaderInfo? info, out string error)
    {
        info = null;
        if (image.Length < 256 || image.Length > SuperChisLayout.FirmwareMaxBytes)
        {
            error = LocalizedText.Tf("client", "superchis_fw_size_err",
                "SuperFW firmware size must be between 256 B and 2 MiB (got {0} B).", image.Length);
            return false;
        }
        if (!TryParseHeader(image, out info) || info is null)
        {
            error = LocalizedText.T("client", "superchis_fw_magic_err",
                "Invalid SuperFW firmware header (missing SUPERFW~DAVIDGF signature).");
            return false;
        }
        if (info.FirmwareSize != (uint)image.Length)
        {
            error = LocalizedText.Tf("client", "superchis_fw_len_mismatch",
                "Firmware header length ({0} B) does not match file size ({1} B).", info.FirmwareSize, image.Length);
            return false;
        }
        if (!string.Equals(info.HardwareVariant, "Chis", StringComparison.OrdinalIgnoreCase))
        {
            error = LocalizedText.Tf("client", "superchis_fw_variant_err",
                "Firmware hardware variant is '{0}', expected 'Chis' for SuperChis.", info.HardwareVariant);
            return false;
        }

        byte[] copy = image.ToArray();
        copy.AsSpan(ChecksumFieldOffset, ChecksumFieldLength).Clear();
        byte[] hash = SHA256.HashData(copy);
        if (!hash.AsSpan(0, ChecksumFieldLength).SequenceEqual(info.TruncatedSha256))
        {
            error = LocalizedText.T("client", "superchis_fw_sha_err",
                "SuperFW firmware SHA-256 checksum verification failed.");
            return false;
        }
        _ = MagicFieldOffset;
        error = string.Empty;
        return true;
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0) end = bytes.Length;
        return Encoding.ASCII.GetString(bytes[..end]);
    }
}

/// <summary>SuperFW NOR 目录（0x6A7E60D1）纯二进制编解码与磨损均衡块分配器。</summary>
internal static class SuperChisTocCodec
{
    internal static uint ComputeCrc(ReadOnlySpan<byte> gamesBytes, uint gameCount)
    {
        uint crc = 0;
        for (int i = 0; i + 4 <= gamesBytes.Length; i += 4)
            crc ^= BinaryPrimitives.ReadUInt32LittleEndian(gamesBytes.Slice(i, 4));
        return crc ^ gameCount;
    }

    internal static bool TryDecodeLatest(ReadOnlySpan<byte> metadata, out SuperChisToc? toc)
    {
        toc = null;
        int offset = 0;
        int recordCount = 0;
        bool trailingCorrupted = false;
        SuperChisToc? lastValid = null;

        while (offset + SuperChisLayout.EntryHeaderBytes <= metadata.Length)
        {
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(metadata.Slice(offset, 4));
            if (magic != SuperChisLayout.NorEntryMagic)
            {
                if (HasNonErasedWord(metadata.Slice(offset, Math.Min(16, metadata.Length - offset))))
                    trailingCorrupted = true;
                break;
            }

            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(metadata.Slice(offset + 4, 4));
            uint gameCount = BinaryPrimitives.ReadUInt32LittleEndian(metadata.Slice(offset + 8, 4));
            if (gameCount > SuperChisLayout.MaxGameEntries)
            {
                trailingCorrupted = true;
                break;
            }

            int gamesLen = checked((int)gameCount * SuperChisLayout.GameEntryBytes);
            int recordLen = SuperChisLayout.EntryHeaderBytes + gamesLen;
            if (offset + recordLen > metadata.Length)
            {
                trailingCorrupted = true;
                break;
            }

            var gamesSpan = metadata.Slice(offset + SuperChisLayout.EntryHeaderBytes, gamesLen);
            if (ComputeCrc(gamesSpan, gameCount) != crc)
            {
                trailingCorrupted = true;
                break;
            }

            uint[] wear = new uint[SuperChisLayout.TotalBlockCount];
            for (int i = 0; i < SuperChisLayout.TotalBlockCount; i++)
                wear[i] = BinaryPrimitives.ReadUInt32LittleEndian(metadata.Slice(offset + 12 + i * 4, 4));

            var games = new List<SuperChisGameEntry>((int)gameCount);
            var seenBlocks = new HashSet<byte>();
            bool sane = true;
            for (int i = 0; i < (int)gameCount; i++)
            {
                var g = gamesSpan.Slice(i * SuperChisLayout.GameEntryBytes, SuperChisLayout.GameEntryBytes);
                string code = DecodeGameCode(g.Slice(0, 4));
                byte ver = g[4];
                byte numBlks = g[5];
                byte attrs = g[6];
                byte bnOff = g[7];
                uint entryAddr = BinaryPrimitives.ReadUInt32LittleEndian(g.Slice(8, 4));
                byte[] blkMap = g.Slice(12, SuperChisLayout.MaxGameBlocks).ToArray();
                if (numBlks is < 1 or > SuperChisLayout.MaxGameBlocks)
                {
                    sane = false;
                    break;
                }
                for (int j = 0; j < SuperChisLayout.MaxGameBlocks; j++)
                {
                    byte blk = blkMap[j];
                    if (j < numBlks)
                    {
                        if (blk is < 1 or >= SuperChisLayout.TotalBlockCount || !seenBlocks.Add(blk))
                        {
                            sane = false;
                            break;
                        }
                    }
                    else if (blk != 0)
                    {
                        sane = false;
                        break;
                    }
                }
                if (!sane) break;

                var nameSpan = g.Slice(20, 256);
                int nameEnd = nameSpan.IndexOf((byte)0);
                if (nameEnd < 0) nameEnd = nameSpan.Length;
                string name = Encoding.UTF8.GetString(nameSpan[..nameEnd]);

                games.Add(new SuperChisGameEntry(code, ver, numBlks, attrs, bnOff, entryAddr, blkMap, name));
            }

            if (!sane)
            {
                trailingCorrupted = true;
                break;
            }

            recordCount++;
            lastValid = new SuperChisToc
            {
                WriteCycles = wear,
                Games = games,
                ActiveOffset = offset,
                NextAppendOffset = offset + recordLen,
                RecordCount = recordCount,
            };
            offset += recordLen;
        }

        if (lastValid is not null)
        {
            lastValid.TrailingCorrupted = trailingCorrupted;
            toc = lastValid;
            return true;
        }

        return false;
    }

    internal static byte[] EncodeRecord(SuperChisToc toc)
    {
        if (toc.Games.Count > SuperChisLayout.MaxGameEntries)
            throw new InvalidDataException(LocalizedText.Tf("client", "superchis_toc_max_games",
                "SuperFW NOR directory supports at most {0} games.", SuperChisLayout.MaxGameEntries));

        int gamesLen = toc.Games.Count * SuperChisLayout.GameEntryBytes;
        byte[] buffer = new byte[SuperChisLayout.EntryHeaderBytes + gamesLen];

        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(0, 4), SuperChisLayout.NorEntryMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), (uint)toc.Games.Count);
        for (int i = 0; i < SuperChisLayout.TotalBlockCount; i++)
        {
            uint val = i < toc.WriteCycles.Length ? toc.WriteCycles[i] : 0u;
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12 + i * 4, 4), val);
        }

        for (int i = 0; i < toc.Games.Count; i++)
        {
            var game = toc.Games[i];
            var dst = buffer.AsSpan(SuperChisLayout.EntryHeaderBytes + i * SuperChisLayout.GameEntryBytes, SuperChisLayout.GameEntryBytes);
            EncodeGameCode(game.GameCode, dst.Slice(0, 4));
            dst[4] = game.GameVersion;
            dst[5] = game.BlockCount;
            dst[6] = game.Attributes;
            dst[7] = EncodeUtf8NameAndBaseOffset(game.GameName, game.BaseNameOffset, dst.Slice(20, 256));
            BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(8, 4), game.EntryAddress);
            for (int b = 0; b < SuperChisLayout.MaxGameBlocks; b++)
                dst[12 + b] = b < game.BlockMap.Length ? game.BlockMap[b] : (byte)0;
        }

        uint crc = ComputeCrc(buffer.AsSpan(SuperChisLayout.EntryHeaderBytes, gamesLen), (uint)toc.Games.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4, 4), crc);
        return buffer;
    }

    internal static byte[] AllocateBlocks(SuperChisToc toc, int blockCount)
    {
        if (blockCount <= 0 || blockCount > SuperChisLayout.MaxGameBlocks)
            throw new InvalidDataException($"Invalid SuperChis block allocation count: {blockCount}.");

        var used = toc.GetUsedBlocks();
        byte[] allocated = new byte[SuperChisLayout.MaxGameBlocks];
        for (int a = 0; a < blockCount; a++)
        {
            byte best = 0;
            uint bestCycles = uint.MaxValue;
            for (byte blk = 1; blk < SuperChisLayout.TotalBlockCount; blk++)
            {
                if (used.Contains(blk)) continue;
                uint cyc = toc.WriteCycles[blk];
                if (cyc < bestCycles)
                {
                    best = blk;
                    bestCycles = cyc;
                }
            }
            if (best == 0)
                throw new InvalidOperationException(LocalizedText.Tf("client", "superchis_no_free_blocks",
                    "Not enough free 4 MiB NOR blocks on SuperChis (need {0}, available {1}).",
                    blockCount, toc.FreeBlockCount));

            used.Add(best);
            allocated[a] = best;
            toc.WriteCycles[best]++;
        }
        return allocated;
    }

    internal static SuperChisSaveMode FromDetectedSaveType(DetectedSaveTypeInfo info) => info.Kind switch
    {
        DetectedSaveTypeKind.None => SuperChisSaveMode.None,
        DetectedSaveTypeKind.Sram => SuperChisSaveMode.Sram,
        DetectedSaveTypeKind.Eeprom => info.SizeBytes is > 512 ? SuperChisSaveMode.Eeprom64K : SuperChisSaveMode.Eeprom4K,
        DetectedSaveTypeKind.Flash512 => SuperChisSaveMode.Flash512K,
        DetectedSaveTypeKind.Flash1M => SuperChisSaveMode.Flash1024K,
        DetectedSaveTypeKind.Flash => info.SizeBytes is > 65536 ? SuperChisSaveMode.Flash1024K : SuperChisSaveMode.Flash512K,
        _ => SuperChisSaveMode.Unknown,
    };

    internal static uint ComputeEntryAddressFromGbaRom(ReadOnlySpan<byte> rom)
    {
        if (rom.Length >= 4)
        {
            uint word = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(0, 4));
            if ((word & 0xFF000000u) == 0xEA000000u)
            {
                int signedOffset = (int)(word << 8) >> 6; // sign-extend 24-bit and << 2
                long target = 0x08000008L + signedOffset;
                if (target is >= 0x08000000L and < 0x0A000000L)
                    return (uint)target;
            }
        }
        return 0x080000C0u;
    }

    internal static byte ComputeBaseNameOffset(string name)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        int sep = name.LastIndexOfAny(['/', '\\']);
        if (sep < 0) return 0;
        int byteCount = Encoding.UTF8.GetByteCount(name.AsSpan(0, sep + 1));
        return byteCount <= byte.MaxValue ? (byte)byteCount : (byte)0;
    }

    private static byte EncodeUtf8NameAndBaseOffset(string name, byte hintOffset, Span<byte> destination)
    {
        destination.Clear();
        if (string.IsNullOrEmpty(name))
            return 0;

        int maxBytes = destination.Length - 1;
        byte[] utf8 = TruncateUtf8Safely(name, maxBytes);
        utf8.CopyTo(destination);

        string truncated = Encoding.UTF8.GetString(utf8);
        byte computed = ComputeBaseNameOffset(truncated);
        if (computed > 0 && computed < utf8.Length)
            return computed;
        return hintOffset < utf8.Length ? hintOffset : (byte)0;
    }

    private static byte[] TruncateUtf8Safely(string value, int maxBytes)
    {
        var enc = Encoding.UTF8;
        if (enc.GetByteCount(value) <= maxBytes)
            return enc.GetBytes(value);

        int len = value.Length;
        while (len > 0)
        {
            if (char.IsLowSurrogate(value[len - 1]) && len >= 2 && char.IsHighSurrogate(value[len - 2]))
                len -= 2;
            else
                len--;
            if (enc.GetByteCount(value[..len]) <= maxBytes)
                return enc.GetBytes(value[..len]);
        }
        return [];
    }

    private static string DecodeGameCode(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[4];
        for (int i = 0; i < 4; i++)
            chars[i] = bytes[i] is >= 0x20 and <= 0x7E ? (char)bytes[i] : '.';
        return new string(chars).TrimEnd('.');
    }

    private static void EncodeGameCode(string code, Span<byte> destination)
    {
        destination.Clear();
        if (string.IsNullOrEmpty(code)) return;
        for (int i = 0; i < 4 && i < code.Length; i++)
            destination[i] = code[i] <= 0x7F ? (byte)code[i] : (byte)'_';
    }

    private static bool HasNonErasedWord(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] != 0xFF)
                return true;
        }
        return false;
    }
}
