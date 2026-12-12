using GbaMultiMenuBuilder.Services;

namespace ChisFlashWaterClient;

public enum Mbc5LayoutError
{
    None,
    InvalidSlot,
    MenuRequired,
    FourthSlotOccupied,
    FourthSlotUnavailable,
    GamesRequireMenu,
    RomTooSmall,
    RomTooLarge,
    SaveTooLarge,
}

public sealed class Mbc5SlotContent
{
    private readonly byte[] data;

    public Mbc5SlotContent(byte[] romData, int addressableSizeBytes, int saveSizeBytes, string title, string source)
    {
        ArgumentNullException.ThrowIfNull(romData);
        if (addressableSizeBytes < romData.Length || saveSizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(addressableSizeBytes));
        data = romData.ToArray();
        AddressableSizeBytes = addressableSizeBytes;
        SaveSizeBytes = saveSizeBytes;
        Title = title;
        Source = source;
    }

    public ReadOnlyMemory<byte> Data => data;
    public int AddressableSizeBytes { get; }
    public int SaveSizeBytes { get; }
    public string Title { get; }
    public string Source { get; }

    private Mbc5SlotContent(Mbc5SlotContent original, string title)
    {
        data = original.data.ToArray();
        GameBoyRomHeaderService.WriteFixedSlotRomTitle(data, title);
        AddressableSizeBytes = original.AddressableSizeBytes;
        SaveSizeBytes = original.SaveSizeBytes;
        Title = title;
        Source = original.Source;
    }

    internal Mbc5SlotContent WithRomTitle(string title) => new(this, title);
}

public readonly record struct Mbc5SlotDefinition(int Index, bool Enabled, int OffsetBytes, int CapacityBytes, int SaveOffsetBytes, int SaveCapacityBytes);

public class Mbc5EightMiBLayout
{
    public const int MiB = 0x100000;
    public const int CapacityBytes = 8 * MiB;
    public const int SlotCount = 5;
    private readonly Mbc5SlotContent?[] contents;

    public Mbc5EightMiBLayout() : this(false) { }
    protected Mbc5EightMiBLayout(bool max32)
    {
        IsMaxThirtyTwoMiB = max32;
        contents = new Mbc5SlotContent?[NumberOfSlots];
    }
    public bool IsMaxThirtyTwoMiB { get; }
    public int ImageCapacityBytes => IsMaxThirtyTwoMiB ? 32 * MiB : CapacityBytes;
    public int NumberOfSlots => IsMaxThirtyTwoMiB ? 17 : SlotCount;

    public bool HasMenu => contents[0] is not null;
    public bool GameOneExceedsMenuLimit => contents[1]?.AddressableSizeBytes > MiB;
    public bool IsThreeInOne => !IsMaxThirtyTwoMiB && HasMenu && contents[3]?.AddressableSizeBytes > 2 * MiB;
    public bool HasContent => contents.Any(content => content is not null);
    public Mbc5SlotContent? GetContent(int slot) => contents[ValidateSlot(slot)];

    public Mbc5SlotDefinition GetSlot(int slot)
    {
        ValidateSlot(slot);
        if (slot == 0)
            return new(slot, true, 0, MiB, 0, 0);
        if (!HasMenu)
            return new(slot, slot == 1, 0, slot == 1 ? ImageCapacityBytes : 0, 0, slot == 1 ? 0x20000 : 0);
        if (IsMaxThirtyTwoMiB)
            return new(slot, true, slot == 1 ? MiB : (slot - 1) * 2 * MiB,
                slot == 1 ? MiB : 2 * MiB, (slot - 1) * 0x8000, 0x8000);
        int offset = slot switch { 1 => MiB, 2 => 2 * MiB, 3 => 4 * MiB, _ => 6 * MiB };
        int capacity = slot switch { 1 => MiB, 2 => 2 * MiB, 3 => 4 * MiB, _ => 2 * MiB };
        return new(slot, slot != 4 || !IsThreeInOne, offset, capacity, (slot - 1) * 0x8000, 0x8000);
    }

    public bool TrySet(int slot, Mbc5SlotContent? content, out Mbc5LayoutError error)
    {
        error = Mbc5LayoutError.None;
        if (slot < 0 || slot >= NumberOfSlots)
        {
            error = Mbc5LayoutError.InvalidSlot;
            return false;
        }
        Mbc5SlotContent?[] proposed = contents.ToArray();
        proposed[slot] = content;
        if (!Validate(proposed, out error))
            return false;
        proposed.CopyTo(contents, 0);
        return true;
    }

    public void Clear() => Array.Clear(contents);

    public Mbc5EightMiBLayout Snapshot()
    {
        Mbc5EightMiBLayout snapshot = IsMaxThirtyTwoMiB ? new Mbc5MaxThirtyTwoMiBLayout() : new Mbc5EightMiBLayout();
        contents.CopyTo(snapshot.contents, 0);
        return snapshot;
    }

    public byte[] BuildImage()
    {
        if (!Validate(contents, out Mbc5LayoutError error))
            throw new InvalidOperationException(error.ToString());
        byte[] image = new byte[ImageCapacityBytes];
        Array.Fill(image, (byte)0xFF);
        for (int slot = 0; slot < NumberOfSlots; slot++)
            if (contents[slot] is { } content)
                content.Data.Span.CopyTo(image.AsSpan(GetSlot(slot).OffsetBytes));
        return image;
    }

    private bool Validate(Mbc5SlotContent?[] proposed, out Mbc5LayoutError error)
    {
        error = Mbc5LayoutError.None;
        bool hasMenu = proposed[0] is not null;
        if (!hasMenu && proposed.Skip(2).Any(content => content is not null))
        {
            error = Mbc5LayoutError.GamesRequireMenu;
            return false;
        }
        bool threeInOne = !IsMaxThirtyTwoMiB && hasMenu && proposed[3]?.AddressableSizeBytes > 2 * MiB;
        if (threeInOne && proposed[4] is not null)
        {
            error = Mbc5LayoutError.FourthSlotOccupied;
            return false;
        }
        for (int slot = 0; slot < NumberOfSlots; slot++)
        {
            if (proposed[slot] is not { } content)
                continue;
            int capacity = slot switch { 0 => MiB, 1 => hasMenu ? MiB : ImageCapacityBytes, 2 => 2 * MiB, 3 => IsMaxThirtyTwoMiB ? 2 * MiB : 4 * MiB, _ => 2 * MiB };
            if (content.Data.Length < (slot == 0 ? 0x150 : 0x8000))
            {
                error = Mbc5LayoutError.RomTooSmall;
                return false;
            }
            if (content.Data.Length > capacity || (slot != 0 && content.AddressableSizeBytes > capacity))
            {
                error = Mbc5LayoutError.RomTooLarge;
                return false;
            }
            if (slot != 0 && content.SaveSizeBytes > (hasMenu ? 0x8000 : 0x20000))
            {
                error = Mbc5LayoutError.SaveTooLarge;
                return false;
            }
        }
        return true;
    }

    private int ValidateSlot(int slot) => slot >= 0 && slot < NumberOfSlots
        ? slot : throw new ArgumentOutOfRangeException(nameof(slot));
}

public sealed class Mbc5MaxThirtyTwoMiBLayout : Mbc5EightMiBLayout
{
    public Mbc5MaxThirtyTwoMiBLayout() : base(true) { }
}
