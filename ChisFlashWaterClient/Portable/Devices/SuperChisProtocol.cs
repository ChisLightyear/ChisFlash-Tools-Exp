using System.Diagnostics;
using System.Security.Cryptography;
using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

/// <summary>SuperChis 底层总线最小抽象（兼容实卡串口/USB 与离线 Mock 单元测试）。</summary>
internal interface ISuperChisBus
{
    bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite);
    bool TryWriteRomWord(uint wordAddress, ushort value, int timeoutMs = Timeout.Infinite);
    bool TryProgramRom(uint byteAddress, byte[] data, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite);
    bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite);
    bool TryWriteRam(uint byteAddress, byte[] data, int timeoutMs = Timeout.Infinite);
    bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite);
    string DescribeLastFailure();
    void MarkWriteActivity();
}

internal sealed class WaterSuperChisBus(WaterDeviceProtocol protocol) : ISuperChisBus
{
    public bool TryReadRom(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) =>
        protocol.TryReadRom(byteAddress, buffer, timeoutMs);

    public bool TryWriteRomWord(uint wordAddress, ushort value, int timeoutMs = Timeout.Infinite) =>
        protocol.TryWriteRom(wordAddress, BitConverter.GetBytes(value), timeoutMs);

    public bool TryProgramRom(uint byteAddress, byte[] data, ushort bufferWriteBytes, int timeoutMs = Timeout.Infinite) =>
        protocol.TryProgramRom(byteAddress, data, bufferWriteBytes, timeoutMs);

    public bool TryReadRam(uint byteAddress, byte[] buffer, int timeoutMs = Timeout.Infinite) =>
        protocol.TryReadRam(byteAddress, buffer, timeoutMs);

    public bool TryWriteRam(uint byteAddress, byte[] data, int timeoutMs = Timeout.Infinite) =>
        protocol.TryWriteRam(byteAddress, data, timeoutMs);

    public bool TryReadLegacyNorId(out byte[] id, int timeoutMs = Timeout.Infinite) =>
        protocol.TryReadLegacyNorId(out id, timeoutMs);

    public string DescribeLastFailure() => protocol.DescribeLastAckFailure();

    public void MarkWriteActivity() => protocol.MarkWriteActivity();
}

/// <summary>32 MiB SDRAM 诊断结果。</summary>
internal sealed record SuperChisSdramTestReport(
    bool Passed,
    int TestedBankCount,
    bool WriteProtectVerified,
    bool FlashModeRestored,
    IReadOnlyList<string> Details);

/// <summary>SuperChis CPLD 魔术控制协议（对齐 superchis.vhd / superchis-01g.vhd / supercard_driver.c）。</summary>
internal static class SuperChisProtocol
{
    internal const uint MagicWordAddress = 0x00FFFFFFu; // GBA 0x09FFFFFE >> 1
    internal const uint MagicByteAddress = 0x01FFFFFEu; // GBA 0x09FFFFFE & 0x01FFFFFF
    internal const ushort MagicUnlockValue = 0xA55A;
    internal const ushort ExitUnlockValue = 0x00F0;

    internal const ushort ModeFlashReadOnly = 0x0000;
    internal const ushort ModeFlashWrite = 0x0004;
    internal const ushort ModeSdramReadOnly = 0x0001;
    internal const ushort ModeSdramWrite = 0x0005;
    internal const ushort ModeSramBank0 = 0x0070;
    internal const ushort ModeSramBank1 = 0x0078;
    internal const ushort ModeWriteEnableMask = 0x00B0;

    internal static bool TryExitUnlock(ISuperChisBus bus) =>
        bus.TryWriteRomWord(MagicWordAddress, ExitUnlockValue, 1500);

    internal static bool TryReadStatusClean(ISuperChisBus bus, out ushort status)
    {
        status = 0xFFFF;
        byte[] buf = new byte[2];
        if (!bus.TryWriteRomWord(MagicWordAddress, MagicUnlockValue, 1500) ||
            !bus.TryWriteRomWord(MagicWordAddress, MagicUnlockValue, 1500) ||
            !bus.TryReadRom(MagicByteAddress, buf, 1500))
        {
            TryExitUnlock(bus);
            return false;
        }
        status = BitConverter.ToUInt16(buf, 0);
        TryExitUnlock(bus);
        return true;
    }

    internal static bool TrySetMode(ISuperChisBus bus, ushort modeValue) =>
        bus.TryWriteRomWord(MagicWordAddress, MagicUnlockValue, 1500) &&
        bus.TryWriteRomWord(MagicWordAddress, MagicUnlockValue, 1500) &&
        bus.TryWriteRomWord(MagicWordAddress, modeValue, 1500) &&
        bus.TryWriteRomWord(MagicWordAddress, modeValue, 1500);

    internal static bool TrySetNorWriteEnabled(ISuperChisBus bus, bool enabled) =>
        TrySetMode(bus, (ushort)(ModeWriteEnableMask | (enabled ? ModeFlashWrite : ModeFlashReadOnly)));

    internal static bool TrySelectSramBank(ISuperChisBus bus, int bank) =>
        TrySetMode(bus, (bank & 1) != 0 ? ModeSramBank1 : ModeSramBank0);

    internal static bool TrySetNorMap(ISuperChisBus bus, ReadOnlySpan<byte> blocks8)
    {
        if (blocks8.Length != SuperChisLayout.MaxGameBlocks)
            throw new ArgumentException("NOR mapping requires exactly 8 block indices.", nameof(blocks8));

        for (int i = 0; i < SuperChisLayout.MaxGameBlocks; i++)
        {
            ushort val = (ushort)(0x0100 | (blocks8[i] & 0x1F));
            if (!bus.TryWriteRomWord(MagicWordAddress, MagicUnlockValue, 1500) ||
                !bus.TryWriteRomWord(MagicWordAddress, MagicUnlockValue, 1500) ||
                !bus.TryWriteRomWord(MagicWordAddress, val, 1500))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool ResetNorMap(ISuperChisBus bus) =>
        TrySetNorMap(bus, stackalloc byte[8]);

    internal static bool MapSingleBlockAtZero(ISuperChisBus bus, byte block)
    {
        Span<byte> map = stackalloc byte[8];
        map[0] = (byte)(block & 0x1F);
        return TrySetNorMap(bus, map);
    }

    /// <summary>无损探测 SuperChis CPLD：仅在魔术回读高 12 位全零时依次独立翻转 bit2 与 bit3 并立即复原，绝不碰 SRAM 或 NOR。</summary>
    internal static bool TryProbe(ISuperChisBus bus, out ushort initialStatus, Action<string>? log = null)
    {
        initialStatus = 0;
        if (!TryExitUnlock(bus))
            return false;
        if (!TryReadStatusClean(bus, out ushort s1))
            return false;
        if ((s1 & 0xFFF0) != 0)
            return false;

        const ushort Bit2Mask = 0x00B0; // 仅写 bit2 (config_write_enable)
        const ushort Bit3Mask = 0x0070; // 仅写 bit3 (config_sram_bank)
        const ushort Bit3Flag = 0x0008;

        ushort flipBit2 = (ushort)(Bit2Mask | ((s1 ^ ModeFlashWrite) & ModeFlashWrite));
        ushort restoreBit2 = (ushort)(Bit2Mask | (s1 & ModeFlashWrite));
        ushort flipBit3 = (ushort)(Bit3Mask | ((s1 ^ Bit3Flag) & Bit3Flag));
        ushort restoreBit3 = (ushort)(Bit3Mask | (s1 & Bit3Flag));

        bool matched = false;
        try
        {
            if (!TrySetMode(bus, flipBit2))
                return false;
            if (!TryReadStatusClean(bus, out ushort s2) || s2 != (ushort)(s1 ^ ModeFlashWrite))
                return false;
            if (!TrySetMode(bus, restoreBit2))
                return false;
            if (!TryReadStatusClean(bus, out ushort s2r) || s2r != s1)
                return false;

            if (!TrySetMode(bus, flipBit3))
                return false;
            if (!TryReadStatusClean(bus, out ushort s3) || s3 != (ushort)(s1 ^ Bit3Flag))
                return false;
            if (!TrySetMode(bus, restoreBit3))
                return false;
            matched = TryReadStatusClean(bus, out ushort s3r) && s3r == s1;
        }
        finally
        {
            TrySetMode(bus, restoreBit2);
            TrySetMode(bus, restoreBit3);
            TryExitUnlock(bus);
        }

        if (!matched)
            return false;
        if (!TryReadStatusClean(bus, out ushort finalStatus) || finalStatus != s1)
            return false;

        initialStatus = s1;
        log?.Invoke(LocalizedText.Tf("client", "superchis_probe_ok",
            "SuperChis CPLD detected (status 0x{0:X4}).", initialStatus));
        return true;
    }
}

/// <summary>SuperChis 高层存储服务积木（固件、目录、128 MiB NOR、128 KiB 双 Bank FRAM 与 32 MiB SDRAM 诊断）。</summary>
internal static class SuperChisCartridgeService
{
    private const int ReadChunkBytes = 4096;
    private const int ErasePollMs = 50;
    private const int EraseTimeoutMs = 10000;

    internal static void ScanBlock0(
        ISuperChisBus bus,
        bool scanDirectory,
        out SuperFwHeaderInfo? firmware,
        out SuperChisToc? toc,
        Action<string>? log = null)
    {
        firmware = null;
        toc = null;
        SuperChisProtocol.ResetNorMap(bus);

        byte[] head = new byte[256];
        if (bus.TryReadRom(SuperChisLayout.FirmwareOffsetBytes, head, 2000) &&
            SuperFwCodec.TryParseHeader(head, out firmware) &&
            firmware is not null)
        {
            log?.Invoke($"SuperChis: {firmware.ShortSummary} ({firmware.FirmwareSize / 1024d:0.#} KiB)");
        }

        if (!scanDirectory)
            return;

        // 按 4 KiB 链式读取元数据区，严守全烧录器单次读上限，遇无效魔数立即终止。
        using var meta = new MemoryStream(64 * 1024);
        byte[] chunk = new byte[ReadChunkBytes];
        int walkOffset = 0;
        bool reachedEnd = false;
        while (!reachedEnd && meta.Length < SuperChisLayout.MetadataAreaBytes)
        {
            uint readAddr = (uint)(SuperChisLayout.MetadataOffsetBytes + meta.Length);
            if (!bus.TryReadRom(readAddr, chunk, 3000))
                break;
            meta.Write(chunk, 0, chunk.Length);

            var data = meta.GetBuffer().AsSpan(0, (int)meta.Length);
            while (walkOffset + 4 <= data.Length)
            {
                uint magic = BitConverter.ToUInt32(data.Slice(walkOffset, 4));
                if (magic != SuperChisLayout.NorEntryMagic)
                {
                    reachedEnd = true;
                    break;
                }
                if (walkOffset + SuperChisLayout.EntryHeaderBytes > data.Length)
                    break;
                uint gameCnt = BitConverter.ToUInt32(data.Slice(walkOffset + 8, 4));
                if (gameCnt > SuperChisLayout.MaxGameEntries)
                {
                    reachedEnd = true;
                    break;
                }
                int recLen = SuperChisLayout.EntryHeaderBytes + (int)gameCnt * SuperChisLayout.GameEntryBytes;
                if (walkOffset + recLen > data.Length)
                    break;
                walkOffset += recLen;
            }
        }

        var metaSpan = meta.GetBuffer().AsSpan(0, (int)meta.Length);
        if (SuperChisTocCodec.TryDecodeLatest(metaSpan, out toc) && toc is not null)
        {
            log?.Invoke(LocalizedText.Tf("client", "superchis_toc_loaded",
                "SuperChis NOR directory loaded @ 0x{0:X6}: {1} game(s), {2}/{3} blocks used.",
                SuperChisLayout.MetadataOffsetBytes + toc.ActiveOffset,
                toc.Games.Count,
                toc.UsedBlockCount,
                SuperChisLayout.GameBlockCount));
        }
        else
        {
            log?.Invoke(LocalizedText.T("client", "superchis_toc_empty",
                "SuperChis NOR directory not found or empty."));
        }
    }

    internal static void ReadBlockRange(
        ISuperChisBus bus,
        byte block,
        uint offsetInBlock,
        byte[] destination,
        Action<int>? onRead = null,
        CancellationToken token = default)
    {
        if (!SuperChisProtocol.MapSingleBlockAtZero(bus, block))
            throw new IOException($"Failed to map SuperChis NOR block {block}. {bus.DescribeLastFailure()}");
        try
        {
            for (int off = 0; off < destination.Length;)
            {
                token.ThrowIfCancellationRequested();
                int count = Math.Min(ReadChunkBytes, destination.Length - off);
                byte[] chunk = new byte[count];
                if (!bus.TryReadRom(offsetInBlock + (uint)off, chunk, 5000))
                    throw new IOException($"Failed to read SuperChis block {block} @ 0x{offsetInBlock + off:X6}. {bus.DescribeLastFailure()}");
                Buffer.BlockCopy(chunk, 0, destination, off, count);
                off += count;
                onRead?.Invoke(count);
            }
        }
        finally
        {
            SuperChisProtocol.ResetNorMap(bus);
        }
    }

    internal static byte[] ReadMappedGameRom(
        ISuperChisBus bus,
        IReadOnlyList<byte> blocks,
        int? trimToBytes = null,
        Action<int, string>? onProgress = null,
        CancellationToken token = default)
    {
        if (blocks.Count == 0)
            throw new InvalidDataException("Game entry has no mapped NOR blocks.");

        long total = (long)blocks.Count * SuperChisLayout.BlockSizeBytes;
        int targetLen = trimToBytes is > 0 && trimToBytes.Value < total ? trimToBytes.Value : checked((int)total);
        byte[] rom = new byte[targetLen];
        int written = 0;
        try
        {
            for (int i = 0; i < blocks.Count && written < targetLen; i++)
            {
                byte blk = blocks[i];
                int take = Math.Min(SuperChisLayout.BlockSizeBytes, targetLen - written);
                if (!SuperChisProtocol.MapSingleBlockAtZero(bus, blk))
                    throw new IOException($"Failed to map SuperChis NOR block {blk}. {bus.DescribeLastFailure()}");
                for (int off = 0; off < take;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = Math.Min(ReadChunkBytes, take - off);
                    byte[] chunk = new byte[count];
                    if (!bus.TryReadRom((uint)off, chunk, 5000))
                        throw new IOException($"Failed to read SuperChis block {blk} @ 0x{off:X6}. {bus.DescribeLastFailure()}");
                    Buffer.BlockCopy(chunk, 0, rom, written + off, count);
                    off += count;
                    onProgress?.Invoke(count, $"NOR B{blk:00}");
                }
                written += take;
            }
        }
        finally
        {
            SuperChisProtocol.ResetNorMap(bus);
        }
        return rom;
    }

    internal static void EraseSectorInCurrentBlock(ISuperChisBus bus, uint sectorOffset, CancellationToken token)
    {
        uint sectorWord = sectorOffset >> 1;
        bus.MarkWriteActivity();
        if (!bus.TryWriteRomWord(0x555, 0xAA, 2000) ||
            !bus.TryWriteRomWord(0x2AA, 0x55, 2000) ||
            !bus.TryWriteRomWord(0x555, 0x80, 2000) ||
            !bus.TryWriteRomWord(0x555, 0xAA, 2000) ||
            !bus.TryWriteRomWord(0x2AA, 0x55, 2000) ||
            !bus.TryWriteRomWord(sectorWord, 0x30, 2000))
        {
            bus.TryWriteRomWord(0, 0xF0, 1500);
            throw new IOException($"SuperChis NOR sector erase command failed @ 0x{sectorOffset:X6}. {bus.DescribeLastFailure()}");
        }

        var sw = Stopwatch.StartNew();
        byte[] probe = new byte[2];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!bus.TryReadRom(sectorOffset, probe, 2000))
                throw new IOException($"SuperChis NOR erase poll failed @ 0x{sectorOffset:X6}.");
            ushort val = BitConverter.ToUInt16(probe, 0);
            if (val == 0xFFFF)
                return;
            if ((val & 0x0020) != 0)
            {
                if (bus.TryReadRom(sectorOffset, probe, 2000) && BitConverter.ToUInt16(probe, 0) == 0xFFFF)
                    return;
                bus.TryWriteRomWord(0, 0xF0, 1500);
                throw new IOException($"SuperChis NOR sector erase error (DQ5 set, 0x{val:X4}) @ 0x{sectorOffset:X6}.");
            }
            if (sw.ElapsedMilliseconds >= EraseTimeoutMs)
            {
                bus.TryWriteRomWord(0, 0xF0, 1500);
                throw new IOException($"SuperChis NOR sector erase timed out @ 0x{sectorOffset:X6}.");
            }
            Thread.Sleep(ErasePollMs);
        }
    }

    internal static void ProgramBlockRange(
        ISuperChisBus bus,
        byte block,
        uint offsetInBlock,
        ReadOnlySpan<byte> data,
        int sectorSize,
        int bufferWriteBytes,
        bool eraseRequired,
        Action<int, string>? onProgress = null,
        CancellationToken token = default)
    {
        if (data.IsEmpty)
            return;
        if (sectorSize <= 0) sectorSize = SuperChisLayout.DefaultSectorSizeBytes;
        if (bufferWriteBytes <= 0) bufferWriteBytes = SuperChisLayout.DefaultBufferWriteBytes;
        if (offsetInBlock % (uint)sectorSize != 0)
            throw new ArgumentException($"SuperChis write offset 0x{offsetInBlock:X6} must align to sector size 0x{sectorSize:X}.");

        byte[] aligned = data.Length % 2 == 0 ? data.ToArray() : [.. data, 0xFF];
        if (!SuperChisProtocol.TrySetNorWriteEnabled(bus, true))
            throw new IOException($"Failed to enable SuperChis NOR write mode. {bus.DescribeLastFailure()}");
        if (!SuperChisProtocol.MapSingleBlockAtZero(bus, block))
        {
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
            throw new IOException($"Failed to map SuperChis NOR block {block}. {bus.DescribeLastFailure()}");
        }

        try
        {
            int sectorCount = (aligned.Length + sectorSize - 1) / sectorSize;
            byte[] checkBuf = new byte[ReadChunkBytes];
            for (int s = 0; s < sectorCount; s++)
            {
                token.ThrowIfCancellationRequested();
                uint secOff = offsetInBlock + (uint)(s * sectorSize);
                int secDataOff = s * sectorSize;
                int secDataLen = Math.Min(sectorSize, aligned.Length - secDataOff);

                bool isAllFf = IsAllErased(aligned.AsSpan(secDataOff, secDataLen));
                if (eraseRequired)
                {
                    bool alreadyBlank = IsRegionBlankOnChip(bus, secOff, sectorSize, checkBuf);
                    if (!alreadyBlank)
                    {
                        EraseSectorInCurrentBlock(bus, secOff, token);
                        onProgress?.Invoke(0, $"ERASE B{block:00} 0x{secOff:X6}");
                    }
                }
                if (isAllFf)
                {
                    onProgress?.Invoke(secDataLen, $"SKIP B{block:00} 0x{secOff:X6}");
                    continue;
                }

                ProgramSpanPageSafe(
                    bus,
                    secOff,
                    aligned.AsSpan(secDataOff, secDataLen),
                    bufferWriteBytes,
                    allowMultiPageChunk: true,
                    onWritten: written => onProgress?.Invoke(written, $"NOR B{block:00}"),
                    token: token,
                    errorLabel: $"B{block:00}+0x");
            }
            bus.TryWriteRomWord(0, 0xF0, 1500);
        }
        finally
        {
            bus.TryWriteRomWord(0, 0xF0, 1500);
            SuperChisProtocol.ResetNorMap(bus);
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
        }
    }

    private static void ProgramSpanPageSafe(
        ISuperChisBus bus,
        uint baseAddr,
        ReadOnlySpan<byte> data,
        int bufferSize,
        bool allowMultiPageChunk,
        Action<int>? onWritten,
        CancellationToken token,
        string errorLabel)
    {
        if (bufferSize <= 0) bufferSize = SuperChisLayout.DefaultBufferWriteBytes;
        int maxAlignedChunk = allowMultiPageChunk
            ? Math.Max(bufferSize, (ReadChunkBytes / bufferSize) * bufferSize)
            : bufferSize;

        for (int off = 0; off < data.Length;)
        {
            token.ThrowIfCancellationRequested();
            uint curAddr = baseAddr + (uint)off;
            int remain = data.Length - off;
            int pageOffset = (int)(curAddr % (uint)bufferSize);
            int pageRemain = bufferSize - pageOffset;

            int take;
            if (pageOffset != 0)
                take = Math.Min(pageRemain, remain);
            else if (remain >= bufferSize)
                take = Math.Min(maxAlignedChunk, (remain / bufferSize) * bufferSize);
            else
                take = remain;

            var slice = data.Slice(off, take);
            if (allowMultiPageChunk && IsAllErased(slice))
            {
                off += take;
                onWritten?.Invoke(take);
                continue;
            }

            byte[] payload;
            if ((slice.Length & 1) == 0)
            {
                payload = slice.ToArray();
            }
            else
            {
                payload = new byte[slice.Length + 1];
                slice.CopyTo(payload);
                payload[^1] = 0xFF;
            }

            bus.MarkWriteActivity();
            if (!bus.TryProgramRom(curAddr, payload, (ushort)bufferSize, 5000))
                throw new IOException($"SuperChis NOR program failed @ {errorLabel}{curAddr:X6}. {bus.DescribeLastFailure()}");
            off += take;
            onWritten?.Invoke(take);
        }
    }

    internal static void WriteFirmware(
        ISuperChisBus bus,
        ReadOnlySpan<byte> firmwareImage,
        NorGeometryInfo geometry,
        Action<int, string>? onProgress = null,
        CancellationToken token = default)
    {
        if (!SuperFwCodec.ValidateFirmwareImage(firmwareImage, out _, out string err))
            throw new InvalidDataException(err);

        int sectorSize = geometry.SectorSizeBytes > 0 ? geometry.SectorSizeBytes : SuperChisLayout.DefaultSectorSizeBytes;
        int bufferSize = geometry.BufferWriteBytes > 0 ? geometry.BufferWriteBytes : SuperChisLayout.DefaultBufferWriteBytes;
        if (firmwareImage.Length > SuperChisLayout.FirmwareMaxBytes)
            throw new InvalidDataException("Firmware exceeds 2 MiB block-0 firmware region.");

        ProgramBlockRange(bus, 0, SuperChisLayout.FirmwareOffsetBytes, firmwareImage, sectorSize, bufferSize,
            eraseRequired: true, onProgress: onProgress, token: token);

        byte[] readback = new byte[firmwareImage.Length];
        ReadBlockRange(bus, 0, SuperChisLayout.FirmwareOffsetBytes, readback, token: token);
        byte[] srcHash = SHA256.HashData(firmwareImage);
        byte[] dstHash = SHA256.HashData(readback);
        if (!srcHash.AsSpan().SequenceEqual(dstHash))
            throw new IOException(LocalizedText.T("client", "superchis_fw_verify_err",
                "SuperFW firmware readback SHA-256 verification failed."));
    }

    internal static void CommitToc(
        ISuperChisBus bus,
        SuperChisToc toc,
        NorGeometryInfo geometry,
        CancellationToken token = default)
    {
        int sectorSize = geometry.SectorSizeBytes > 0 ? geometry.SectorSizeBytes : SuperChisLayout.DefaultSectorSizeBytes;
        int bufferSize = geometry.BufferWriteBytes > 0 ? geometry.BufferWriteBytes : SuperChisLayout.DefaultBufferWriteBytes;
        byte[] encoded = SuperChisTocCodec.EncodeRecord(toc);
        if (encoded.Length > SuperChisLayout.MetadataAreaBytes)
            throw new InvalidDataException("Encoded SuperChis TOC exceeds 2 MiB metadata area.");

        bool canAppend = !toc.TrailingCorrupted &&
                         toc.ActiveOffset >= 0 &&
                         toc.NextAppendOffset >= 0 &&
                         toc.NextAppendOffset + encoded.Length <= SuperChisLayout.MetadataAreaBytes;

        int targetOffset = 0;
        bool eraseNeeded = true;
        if (canAppend)
        {
            byte[] check = new byte[encoded.Length];
            ReadBlockRange(bus, 0, (uint)(SuperChisLayout.MetadataOffsetBytes + toc.NextAppendOffset), check, token: token);
            if (IsAllErased(check))
            {
                targetOffset = toc.NextAppendOffset;
                eraseNeeded = false;
            }
        }

        if (!SuperChisProtocol.TrySetNorWriteEnabled(bus, true))
            throw new IOException($"Failed to enable SuperChis NOR write mode. {bus.DescribeLastFailure()}");
        if (!SuperChisProtocol.ResetNorMap(bus))
        {
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
            throw new IOException($"Failed to map SuperChis block 0. {bus.DescribeLastFailure()}");
        }

        try
        {
            if (eraseNeeded)
            {
                byte[] checkBuf = new byte[ReadChunkBytes];
                for (int off = 0; off < SuperChisLayout.MetadataAreaBytes; off += sectorSize)
                {
                    token.ThrowIfCancellationRequested();
                    uint secOff = (uint)(SuperChisLayout.MetadataOffsetBytes + off);
                    if (!IsRegionBlankOnChip(bus, secOff, sectorSize, checkBuf))
                        EraseSectorInCurrentBlock(bus, secOff, token);
                }
                targetOffset = 0;
            }

            uint writeBase = (uint)(SuperChisLayout.MetadataOffsetBytes + targetOffset);
            ProgramSpanPageSafe(
                bus,
                writeBase,
                encoded,
                bufferSize,
                allowMultiPageChunk: false,
                onWritten: null,
                token: token,
                errorLabel: "TOC 0x");
            bus.TryWriteRomWord(0, 0xF0, 1500);
        }
        finally
        {
            bus.TryWriteRomWord(0, 0xF0, 1500);
            SuperChisProtocol.ResetNorMap(bus);
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
        }

        // 回读校验新写入的 TOC
        byte[] verify = new byte[encoded.Length];
        ReadBlockRange(bus, 0, (uint)(SuperChisLayout.MetadataOffsetBytes + targetOffset), verify, token: token);
        if (!verify.AsSpan().SequenceEqual(encoded) ||
            !SuperChisTocCodec.TryDecodeLatest(verify, out var decoded) ||
            decoded is null ||
            decoded.Games.Count != toc.Games.Count)
        {
            throw new IOException(LocalizedText.T("client", "superchis_toc_verify_err",
                "SuperChis NOR directory readback verification failed."));
        }

        toc.ActiveOffset = targetOffset;
        toc.NextAppendOffset = targetOffset + encoded.Length;
        toc.RecordCount = eraseNeeded ? 1 : toc.RecordCount + 1;
        toc.TrailingCorrupted = false;
    }

    internal static void WipeToc(
        ISuperChisBus bus,
        NorGeometryInfo geometry,
        Action<int, string>? onProgress = null,
        CancellationToken token = default)
    {
        int sectorSize = geometry.SectorSizeBytes > 0 ? geometry.SectorSizeBytes : SuperChisLayout.DefaultSectorSizeBytes;
        if (!SuperChisProtocol.TrySetNorWriteEnabled(bus, true))
            throw new IOException($"Failed to enable SuperChis NOR write mode. {bus.DescribeLastFailure()}");
        if (!SuperChisProtocol.ResetNorMap(bus))
        {
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
            throw new IOException($"Failed to map SuperChis block 0. {bus.DescribeLastFailure()}");
        }
        try
        {
            byte[] checkBuf = new byte[ReadChunkBytes];
            for (int off = 0; off < SuperChisLayout.MetadataAreaBytes; off += sectorSize)
            {
                token.ThrowIfCancellationRequested();
                uint secOff = (uint)(SuperChisLayout.MetadataOffsetBytes + off);
                if (!IsRegionBlankOnChip(bus, secOff, sectorSize, checkBuf))
                    EraseSectorInCurrentBlock(bus, secOff, token);
                onProgress?.Invoke(sectorSize, $"DIR 0x{secOff:X6}");
            }
        }
        finally
        {
            bus.TryWriteRomWord(0, 0xF0, 1500);
            SuperChisProtocol.ResetNorMap(bus);
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
        }
    }

    internal static void EraseEntireNor(
        ISuperChisBus bus,
        NorGeometryInfo geometry,
        Action<int, string>? onProgress = null,
        CancellationToken token = default)
    {
        int sectorSize = geometry.SectorSizeBytes > 0 ? geometry.SectorSizeBytes : SuperChisLayout.DefaultSectorSizeBytes;
        if (!SuperChisProtocol.TrySetNorWriteEnabled(bus, true))
            throw new IOException($"Failed to enable SuperChis NOR write mode. {bus.DescribeLastFailure()}");
        try
        {
            byte[] checkBuf = new byte[ReadChunkBytes];
            for (byte blk = 0; blk < SuperChisLayout.TotalBlockCount; blk++)
            {
                if (!SuperChisProtocol.MapSingleBlockAtZero(bus, blk))
                    throw new IOException($"Failed to map SuperChis NOR block {blk}.");
                for (uint off = 0; off < SuperChisLayout.BlockSizeBytes; off += (uint)sectorSize)
                {
                    token.ThrowIfCancellationRequested();
                    if (!IsRegionBlankOnChip(bus, off, sectorSize, checkBuf))
                        EraseSectorInCurrentBlock(bus, off, token);
                    onProgress?.Invoke(sectorSize, $"ERASE B{blk:00}");
                }
            }
        }
        finally
        {
            bus.TryWriteRomWord(0, 0xF0, 1500);
            SuperChisProtocol.ResetNorMap(bus);
            SuperChisProtocol.TrySetNorWriteEnabled(bus, false);
        }
    }

    internal static byte[] ReadFram(
        ISuperChisBus bus,
        int length,
        Action<int>? onChunk = null,
        CancellationToken token = default)
    {
        length = Math.Clamp(length, 1, SuperChisLayout.FramCapacityBytes);
        byte[] result = new byte[length];
        int currentBank = -1;
        try
        {
            for (int off = 0; off < length;)
            {
                token.ThrowIfCancellationRequested();
                int bank = off >> 16;
                uint addr = (uint)(off & 0xFFFF);
                if (bank != currentBank)
                {
                    if (!SuperChisProtocol.TrySelectSramBank(bus, bank))
                        throw new IOException($"Failed to switch SuperChis FRAM bank {bank}. {bus.DescribeLastFailure()}");
                    currentBank = bank;
                }
                int count = Math.Min(ReadChunkBytes, Math.Min(length - off, SuperChisLayout.FramBankBytes - (int)addr));
                byte[] chunk = new byte[count];
                if (!bus.TryReadRam(addr, chunk, 5000))
                    throw new IOException($"Failed to read SuperChis FRAM bank {bank} @ 0x{addr:X4}. {bus.DescribeLastFailure()}");
                Buffer.BlockCopy(chunk, 0, result, off, count);
                off += count;
                onChunk?.Invoke(count);
            }
            return result;
        }
        finally
        {
            SuperChisProtocol.TrySelectSramBank(bus, 0);
        }
    }

    internal static void WriteFram(
        ISuperChisBus bus,
        ReadOnlySpan<byte> data,
        Action<int>? onChunk = null,
        CancellationToken token = default)
    {
        if (data.Length == 0 || data.Length > SuperChisLayout.FramCapacityBytes)
            throw new InvalidDataException($"SuperChis FRAM write length must be 1..{SuperChisLayout.FramCapacityBytes} bytes.");

        int currentBank = -1;
        try
        {
            for (int off = 0; off < data.Length;)
            {
                token.ThrowIfCancellationRequested();
                int bank = off >> 16;
                uint addr = (uint)(off & 0xFFFF);
                if (bank != currentBank)
                {
                    if (!SuperChisProtocol.TrySelectSramBank(bus, bank))
                        throw new IOException($"Failed to switch SuperChis FRAM bank {bank}. {bus.DescribeLastFailure()}");
                    currentBank = bank;
                }
                int count = Math.Min(ReadChunkBytes, Math.Min(data.Length - off, SuperChisLayout.FramBankBytes - (int)addr));
                bus.MarkWriteActivity();
                if (!bus.TryWriteRam(addr, data.Slice(off, count).ToArray(), 5000))
                    throw new IOException($"Failed to write SuperChis FRAM bank {bank} @ 0x{addr:X4}. {bus.DescribeLastFailure()}");
                off += count;
                onChunk?.Invoke(count);
            }
        }
        finally
        {
            SuperChisProtocol.TrySelectSramBank(bus, 0);
        }
    }

    /// <summary>32 MiB SDRAM 诊断自检：校验 4 个 8 MiB Bank 无别名串扰及写保护生效，结束必回 Flash 模式。</summary>
    internal static SuperChisSdramTestReport RunSdramSelfTest(ISuperChisBus bus, CancellationToken token = default)
    {
        var details = new List<string>();
        bool passed = true;
        bool wpOk = false;
        bool restored = false;
        ushort[] patterns = [0x1357, 0x2468, 0x5AA5, 0xC33C];
        const uint TestOffset = 0x00000100u;

        try
        {
            SuperChisProtocol.TryExitUnlock(bus);
            if (!SuperChisProtocol.TrySetMode(bus, SuperChisProtocol.ModeSdramWrite))
            {
                details.Add($"Failed to enter SDRAM write mode: {bus.DescribeLastFailure()}");
                return new(false, 0, false, false, details);
            }

            // 1. 写入 4 个 8 MiB Bank 独立特征字
            for (int b = 0; b < SuperChisLayout.SdramBankCount; b++)
            {
                token.ThrowIfCancellationRequested();
                uint wordAddr = (uint)((b * SuperChisLayout.SdramBankSizeBytes + TestOffset) >> 1);
                if (!bus.TryWriteRomWord(wordAddr, patterns[b], 2000))
                {
                    details.Add($"Bank {b} write failed: {bus.DescribeLastFailure()}");
                    passed = false;
                }
            }

            // 2. 回读 4 个 Bank 检查无别名串扰
            byte[] buf = new byte[2];
            for (int b = 0; b < SuperChisLayout.SdramBankCount; b++)
            {
                token.ThrowIfCancellationRequested();
                uint byteAddr = (uint)(b * SuperChisLayout.SdramBankSizeBytes + TestOffset);
                if (!bus.TryReadRom(byteAddr, buf, 2000))
                {
                    details.Add($"Bank {b} read failed.");
                    passed = false;
                    continue;
                }
                ushort got = BitConverter.ToUInt16(buf, 0);
                bool ok = got == patterns[b];
                details.Add($"Bank {b} @ 0x{byteAddr:X7}: wrote 0x{patterns[b]:X4}, read 0x{got:X4} ({(ok ? "PASS" : "FAIL")})");
                if (!ok) passed = false;
            }

            // 3. 切只读 SDRAM 验证写保护
            if (SuperChisProtocol.TrySetMode(bus, SuperChisProtocol.ModeSdramReadOnly))
            {
                uint wordAddr0 = TestOffset >> 1;
                bus.TryWriteRomWord(wordAddr0, 0x9999, 2000);
                if (bus.TryReadRom(TestOffset, buf, 2000))
                {
                    ushort after = BitConverter.ToUInt16(buf, 0);
                    wpOk = after == patterns[0];
                    details.Add($"Write protect check: read 0x{after:X4} ({(wpOk ? "PASS" : "FAIL")})");
                }
                else
                {
                    details.Add("Write protect check read failed.");
                }
            }
        }
        finally
        {
            bool modeOk = SuperChisProtocol.TrySetMode(bus, SuperChisProtocol.ModeFlashReadOnly);
            bool mapOk = SuperChisProtocol.ResetNorMap(bus);
            bool statusOk = SuperChisProtocol.TryReadStatusClean(bus, out ushort finalSt) &&
                            finalSt == SuperChisProtocol.ModeFlashReadOnly;
            restored = modeOk && mapOk && statusOk;
            details.Add($"Flash mode restore: {(restored ? "PASS" : "FAIL")} (mode={modeOk}, map={mapOk}, status=0x{finalSt:X4})");
            byte[] probe = new byte[256];
            if (bus.TryReadRom(0, probe, 2000) && SuperFwCodec.TryParseHeader(probe, out var fwInfo) && fwInfo is not null)
                details.Add($"Block 0 header: {fwInfo.ShortSummary}");
        }

        return new(passed && wpOk && restored, SuperChisLayout.SdramBankCount, wpOk, restored, details);
    }

    private static bool IsAllErased(ReadOnlySpan<byte> span) => span.IndexOfAnyExcept((byte)0xFF) < 0;

    private static bool IsRegionBlankOnChip(ISuperChisBus bus, uint startOffset, int length, byte[] scratch)
    {
        for (int off = 0; off < length;)
        {
            int take = Math.Min(scratch.Length, length - off);
            byte[] buf = take == scratch.Length ? scratch : new byte[take];
            if (!bus.TryReadRom(startOffset + (uint)off, buf, 3000))
                return false;
            if (!IsAllErased(buf))
                return false;
            off += take;
        }
        return true;
    }
}
