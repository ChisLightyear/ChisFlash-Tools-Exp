using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

internal sealed class VfhramDevice : IDisposable
{
    private const int TimeoutMs = 5000;
    private readonly WaterDeviceProtocol device;
    private int bank = -1;

    internal static bool Identify(WaterDeviceProtocol device)
    {
        var identity = new byte[4];
        return device.TryReadGbc(0xb1f8, identity, TimeoutMs) && identity.AsSpan().SequenceEqual("CHVF"u8);
    }

    internal VfhramDevice(WaterDeviceProtocol device)
    {
        this.device = device;
        WriteRegister(0xb102, 0xa6);
    }

    internal bool Select(int selected)
    {
        if (bank == selected) return true;
        if (!device.TryWriteGbc(0xb100, [(byte)selected], TimeoutMs) ||
            !device.TryWriteGbc(0xb101, [(byte)(selected >> 8)], TimeoutMs)) return false;
        bank = selected;
        return true;
    }

    internal bool Read(int address, byte[] target)
    {
        for (int at = 0; at < target.Length;)
        {
            int absolute = address + at;
            int length = Math.Min(target.Length - at, Math.Min(4096, 0x4000 - (absolute & 0x3fff)));
            byte[] chunk = target.Length == length ? target : new byte[length];
            if (!Select(absolute >> 14) || !device.TryReadGbc(Window(absolute), chunk, TimeoutMs)) return false;
            if (!ReferenceEquals(chunk, target)) chunk.CopyTo(target, at);
            at += length;
        }
        return true;
    }

    internal void Program(int address, ReadOnlySpan<byte> data, ushort pageBytes, CancellationToken cancellationToken)
    {
        while (!data.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int span = Math.Min(data.Length, Math.Min(4096, 0x4000 - (address & 0x3fff)));
            var chunk = data[..span];
            if (chunk.ContainsAnyExcept((byte)0xff) &&
                (!Select(address >> 14) || !device.TryProgramGbcRom(Window(address), chunk.ToArray(), pageBytes, TimeoutMs)))
                throw new IOException(ClientText.Tf("error", "vfhram_nor_write_failed", "VFHRAM NOR write failed at 0x{0:X}.", address));
            address += span;
            data = data[span..];
        }
    }

    private static uint Window(int address) => (uint)((address < 0x4000 ? 0 : 0x4000) | (address & 0x3fff));

    private void WriteRegister(uint address, byte value)
    {
        if (!device.TryWriteGbc(address, [value], TimeoutMs))
            throw new IOException(ClientText.Tf("error", "vfhram_window_reg_write_failed", "Failed to write VFHRAM physical window register 0x{0:X}.", address));
    }

    public void Dispose() => device.TryWriteGbc(0xb102, [0], TimeoutMs);
}
