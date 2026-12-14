using ChisFlashWaterClient.Services;

namespace ChisFlashWaterClient;

internal sealed class LegacySramRestoreException(string message, Exception? inner = null) : IOException(message, inner);

// 已完整备份的 1.0G 换页后只回零，其他旧卡在同一串口事务内保存并还原 SRAM 原值。
internal sealed class LegacySramRestore(string marker, Func<string, bool> confirm, Action<string> log)
{
    private const int RestoreTimeoutMs = 1500;
    private byte[]? original;
    internal bool HasScanBackup { get; set; }
    private int selected = -1;
    private bool selectionFailed;
    private bool recordLoaded;
    private string? previous;

    internal static string MarkerPath(string identity)
    {
        string name = string.Concat(identity.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        return Path.Combine(Path.GetDirectoryName(AppConfigService.ConfigPath)!, "GBA-bank-state", "device-" + name + ".txt");
    }

    internal void BeforeChangingSavePage()
    {
        // 原页的两字节只能写回原页。NOR 操作与显式 SRAM 换页分属不同事务。
        if (original is not null)
            throw new IOException(LocalizedText.T("updates", "gba_bank_save_page_busy",
                "Finish the ROM bank operation before changing the SRAM bank."));
    }

    internal void RequirePowerConfirmation(bool changingBucket, bool recoveringFromSaveFile = false)
    {
        if (original is not null) return;
        if (!recordLoaded)
        {
            previous = File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
            recordLoaded = true;
        }
        if (previous is null) return;
        bool restored = previous.StartsWith("restored ", StringComparison.Ordinal);
        if (restored && !changingBucket) return;
        string prompt = restored
            ? LocalizedText.T("updates", "gba_bank_confirm_power", "Have you power-cycled the cartridge since ROM bank 0 was locked?")
            : recoveringFromSaveFile ? LocalizedText.Tf("updates", "gba_bank_confirm_file_recovery",
                "Previous SRAM restoration was interrupted ({0}, {1}). Have you power-cycled the intended cartridge and do you want to restore it from the selected save?", previous, marker)
            : LocalizedText.Tf("updates", "gba_bank_confirm_recovery", "Previous SRAM restoration was interrupted ({0}). Original bytes: {1}. Continue only after recovering the save and power-cycling the cartridge.", previous, marker);
        if (!confirm(prompt)) throw new LegacySramRestoreException(LocalizedText.T("updates", "gba_bank_cancelled", "ROM bank selection cancelled."));
        File.Delete(marker);
        previous = null;
    }

    // 写存档文件前先锁定 bank 0，再让整份文件作为普通 SRAM 数据写入。
    internal void PrepareSaveImport(WaterDeviceProtocol protocol, int length)
    {
        try
        {
            if (!SelectCore(protocol, 0, RestoreTimeoutMs, changingBucket: false, recoveringFromSaveFile: length >= 4))
                throw new LegacySramRestoreException(LocalizedText.Tf("updates", "gba_bank_capture_failed",
                    "Could not prepare the save bank. {0}", protocol.DescribeLastAckFailure()));
        }
        finally { Finish(protocol); }
    }

    internal bool Select(WaterDeviceProtocol protocol, int bucket, int timeout) =>
        SelectCore(protocol, bucket, timeout, changingBucket: true);

    private bool SelectCore(WaterDeviceProtocol protocol, int bucket, int timeout, bool changingBucket, bool recoveringFromSaveFile = false)
    {
        if (selectionFailed) return false;
        selectionFailed = true;
        RequirePowerConfirmation(changingBucket, recoveringFromSaveFile);
        // 写 C0 或直接回填原值都可能锁页。显式导入存档时仍须先锁在零页。
        if (original is null && (!HasScanBackup || !changingBucket))
        {
            byte[] saved = new byte[2];
            try
            {
                if (!protocol.TryReadRam(2, saved, timeout < 0 ? RestoreTimeoutMs : timeout))
                    throw new IOException(protocol.DescribeLastAckFailure());
                // 崩溃或拔线后仍可找回原值；保存失败时还没有发出任何换页写命令。
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                Record("pending", saved);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
            {
                throw new LegacySramRestoreException(LocalizedText.Tf("updates", "gba_bank_capture_failed",
                    "Could not save the original SRAM bytes before switching ROM banks. {0}", ex.Message), ex);
            }
            original = saved;
        }
        selected = -1;
        if (!protocol.WriteLegacyRomBucket(bucket, timeout)) return false;
        selected = bucket;
        selectionFailed = false;
        return true;
    }

    internal void Finish(WaterDeviceProtocol protocol)
    {
        if (original is not { } saved)
        {
            if (HasScanBackup && selected > 0 && !protocol.WriteLegacyRomBucket(0, RestoreTimeoutMs))
                throw new LegacySramRestoreException(LocalizedText.T("error", "erase_restore_bank_failed",
                    "Could not restore ROM bank 0.") + " " + protocol.DescribeLastAckFailure());
            return;
        }
        original = null;
        recordLoaded = false;
        previous = null;
        selectionFailed = true;
        try
        {
            if (selected != 0 && !protocol.WriteLegacyRomBucket(0, RestoreTimeoutMs))
                throw new IOException(protocol.DescribeLastAckFailure());
            // 先在零分区锁定，之后 SRAM 原值的任意位型都不会再改变 ROM 地址。
            if (!protocol.WriteRamCommand(3, [0xc0], RestoreTimeoutMs) ||
                !protocol.WriteRamCommand(2, saved, RestoreTimeoutMs))
                throw new IOException(protocol.DescribeLastAckFailure());
            Record("restored", saved);
            selectionFailed = false;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            throw new LegacySramRestoreException(LocalizedText.Tf("updates", "gba_bank_restore_failed",
                "SRAM restoration could not be confirmed. Original SRAM[2..3]: {0}. Record: {1}. {2}",
                Convert.ToHexString(saved), marker, ex.Message), ex);
        }
        log(LocalizedText.T("updates", "gba_bank_restored",
            "SRAM bytes 0x02 and 0x03 restored. ROM bank 0 is locked. Power-cycle the cartridge before the next bank switch."));
    }

    private void Record(string state, byte[] bytes)
    {
        string temp = marker + ".tmp";
        File.WriteAllText(temp, $"{state} {Convert.ToHexString(bytes)}");
        File.Move(temp, marker, overwrite: true);
    }
}
