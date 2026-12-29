using ClientText = ChisFlashWaterClient.Services.LocalizedText;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ChisFlashWaterClient;

internal sealed class VfhramDirectory
{
    internal const int CopyA = 0x40000;
    internal const int CopyB = 0x60000;
    internal const int ImageLength = 9216;
    internal const int Capacity = 0x2000000;
    private const int OwnerOffset = 512;
    private const int RecordOffset = 640;
    private const int RecordSize = 128;
    private const int BigCount = 28;
    private const int SmallCount = 24;
    internal const int CopyLength = 0x20000;
    internal const int CommitOffset = 36;
    internal const byte Committed = 0x3f;
    private const uint Magic = 0x484d524e;

    internal int ActiveCopy { get; }
    internal ushort Generation { get; }
    internal uint NextIdentity { get; private set; }
    private readonly byte[]?[] records;
    private readonly byte[]? originalHeader;
    internal IEnumerable<int> Slots => Enumerable.Range(0, records.Length).Where(slot => records[slot] is not null);

    private VfhramDirectory(int copy, ushort generation, uint identity, byte[]?[] records, byte[]? originalHeader = null)
    {
        ActiveCopy = copy;
        Generation = generation;
        NextIdentity = identity;
        this.records = records;
        this.originalHeader = originalHeader;
    }

    internal static VfhramDirectory? Decode(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var left = ParseCopy(a, CopyA);
        var right = ParseCopy(b, CopyB);
        if (right is not null && (left is null ||
            (right.Generation != left.Generation && unchecked((ushort)(right.Generation - left.Generation)) < 0x8000)))
            return right;
        if (left is not null) return left;
        var empty = new VfhramDirectory(0, 0, 5, new byte[64][]);
        var (_, baseline) = empty.PrepareCommit();
        baseline[CommitOffset] = Committed;
        if (IsEmptyInitialization(a, baseline) && IsEmptyInitialization(b, baseline)) return empty;
        return null;
    }

    private static bool IsEmptyInitialization(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> baseline)
    {
        if (actual.Length != ImageLength) return false;
        for (int i = 0; i < 512; i++)
            if ((actual[i] & baseline[i]) != baseline[i]) return false;
        return true;
    }

    internal static VfhramDirectory CommittedCopy(byte[] data, int address)
    {
        byte[] committed = data.ToArray();
        committed[CommitOffset] = Committed;
        return ParseCopy(committed, address)!;
    }

    private static VfhramDirectory? ParseCopy(ReadOnlySpan<byte> image, int copy)
    {
        if (image.Length != ImageLength || U32(image) != Magic || image[CommitOffset] != Committed) return null;
        int version = U16(image[4..]);
        var entries = new byte[64][];
        if (version == 4)
        {
            if (U16(image[8..]) > 4 || U16(image[10..]) != 0 || U16(image[12..]) != 4 ||
                U16(image[14..]) != 0 || U16(image[16..]) != 4 || U16(image[18..]) != 0 ||
                U32(image[20..]) != 512 || U32(image[28..]) != 520) return null;
            for (int slot = 0; slot < 4; slot++)
            {
                int owner = U16(image[(512 + slot * 2)..]);
                if (owner == 0xffff) continue;
                if (owner >= U16(image[8..])) return null;
                var legacy = image.Slice(520 + owner * 124, 124);
                if ((legacy[0] & 3) != 1 || legacy[12] != slot || U32(legacy[8..]) > LegacyCapacity(slot)) return null;
                var entry = new byte[RecordSize];
                legacy[..4].CopyTo(entry);
                entry[0] = 3;
                legacy.Slice(8, 4).CopyTo(entry.AsSpan(4));
                W32(entry.AsSpan(8), (uint)(slot + 1));
                entry[12] = (byte)(slot == 0 && U32(legacy[8..]) < 0x100000 ? 0 : 1);
                entry[14] = (byte)slot;
                entry.AsSpan(16, 8).Fill(0xff);
                legacy.Slice(44, 79).CopyTo(entry.AsSpan(24));
                entry[126] = BatterySave(entry[1], entry[3]) ? (byte)1 : (byte)0;
                entries[slot] = entry;
            }
        }
        else if (version == 5)
        {
            if (U16(image[12..]) != 64 || U16(image[14..]) != 64 || U16(image[16..]) != BigCount ||
                U16(image[18..]) != SmallCount || U32(image[20..]) != OwnerOffset ||
                U32(image[24..]) != OwnerOffset + BigCount * 2 || U32(image[28..]) != RecordOffset ||
                U32(image[32..]) != RecordOffset || U32(image[44..]) is 0 or uint.MaxValue) return null;
            for (int slot = 0; slot < entries.Length; slot++)
            {
                var raw = image.Slice(RecordOffset + slot * RecordSize, RecordSize);
                if (raw[0] is 1 or 3) entries[slot] = raw.ToArray();
            }
        }
        else return null;

        var result = new VfhramDirectory(copy, U16(image[6..]), version == 5 ? U32(image[44..]) : 5, entries,
            version == 5 ? image[..512].ToArray() : null);
        if (!result.TryOwners(out _)) return null;
        if (version == 5 && (U16(image[8..]) != result.Slots.Count(slot => entries[slot]![12] == 1) ||
            U16(image[10..]) != result.Slots.Count(slot => entries[slot]![12] == 0))) return null;
        return result;
    }

    internal VfhramDirectory Copy() => new(ActiveCopy, Generation, NextIdentity, records.ToArray(), originalHeader);
    internal void Remove(int slot) => records[slot] = null;
    internal int FileLength(int slot) => (int)U32(records[slot]!.AsSpan(4));
    internal string Title(int slot)
    {
        var name = records[slot]!.AsSpan(24, 80);
        return Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]);
    }
    internal byte Mapper(int slot) => records[slot]![1];
    internal bool Saves(int slot) => records[slot]![15] switch
    {
        0 => HasBattery(Mapper(slot)),
        2 => true,
        _ => false,
    };
    internal int RomStart(int slot) => Extents(records[slot]!).First().Address;
    internal int AllocatedBytes(int slot) => Extents(records[slot]!).Sum(extent => extent.Size);
    internal IEnumerable<(int Address, int Size)> GetExtents(int slot) => Extents(records[slot]!);

    internal int Add(VfhramDirectory original, string filename, byte[] rom, int replacementSlot = -1)
    {
        int slot = replacementSlot >= 0 ? replacementSlot : Array.FindIndex(records, item => item is null);
        if (rom.Length < 32768 || rom.Length > 8388608 || slot < 0 ||
            replacementSlot >= 0 && records[slot] is null)
            throw new InvalidOperationException(ClientText.T("error", "vfhram_game_size_or_count_invalid", "VFHRAM accepts games between 32 KiB and 8 MiB, up to 64 directory entries."));
        if (!TryOwners(out var owners) || !original.TryOwners(out var activeOwners))
            throw new InvalidOperationException(ClientText.T("error", "vfhram_directory_invalid", "Invalid VFHRAM game directory."));
        int storageClass = rom.Length < 0x100000 ? 0 : 1;
        int unit = Unit(storageClass);
        int length = (LogicalSpan(rom.Length) + unit - 1) / unit;
        int ownerBase = storageClass == 0 ? BigCount : 0;
        int count = storageClass == 0 ? SmallCount : BigCount;
        int[] free = Enumerable.Range(0, count)
            .Where(i => owners[ownerBase + i] == 0xffff && activeOwners[ownerBase + i] == 0xffff).ToArray();
        if (free.Length < length) throw new InvalidOperationException(ClientText.T("error", "vfhram_no_free_units", "Not enough free VFHRAM mapping units in the target region."));
        int[] map = free.Take(length).ToArray();
        for (int i = 0; i <= free.Length - length; i++)
        {
            if (free[i + length - 1] != free[i] + length - 1) continue;
            map = free.Skip(i).Take(length).ToArray();
            break;
        }

        var entry = new byte[RecordSize];
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(filename));
        var previous = records[slot];
        uint id = previous is not null && (previous[0] == 3 || ConfigKeyMatches(previous, key))
            ? U32(previous.AsSpan(8)) : NextIdentity++;
        if (id >= 0xfffffffe) throw new InvalidOperationException(ClientText.T("error", "vfhram_game_id_exhausted", "VFHRAM game IDs exhausted."));
        entry[0] = 1;
        rom.AsSpan(0x147, 3).CopyTo(entry.AsSpan(1));
        W32(entry.AsSpan(4), (uint)rom.Length);
        W32(entry.AsSpan(8), id);
        entry[12] = (byte)storageClass;
        entry[13] = (byte)length;
        entry[14] = 0xff;
        bool batterySave = BatterySave(entry[1], entry[3]);
        entry[15] = batterySave ? (byte)2 : (byte)1;
        entry.AsSpan(16, 8).Fill(0xff);
        for (int i = 0; i < length; i++) entry[16 + i] = (byte)map[i];
        Encoding.UTF8.GetEncoder().Convert(filename, entry.AsSpan(24, 79), true, out _, out _, out _);
        "CFN1"u8.CopyTo(entry.AsSpan(104));
        key.AsSpan(0, 16).CopyTo(entry.AsSpan(108));
        entry[124] = (byte)(rom[0x143] >> 7);
        entry[125] = VfhramPalette.Default(rom.AsSpan(0x134));
        entry[126] = batterySave ? (byte)1 : (byte)0;
        records[slot] = entry;
        return slot;
    }

    private static bool ConfigKeyMatches(byte[] entry, ReadOnlySpan<byte> key)
    {
        if (entry.AsSpan(104, 4).SequenceEqual("CFN1"u8))
            return entry.AsSpan(108, 16).SequenceEqual(key[..16]);
        var name = entry.AsSpan(24, 80);
        return SHA256.HashData(name[..name.IndexOf((byte)0)]).AsSpan(0, 16).SequenceEqual(key[..16]);
    }

    internal (int Address, byte[] Data) PrepareCommit()
    {
        if (!TryOwners(out var owners)) throw new InvalidOperationException(ClientText.T("error", "vfhram_directory_invalid", "Invalid VFHRAM game directory."));
        int next = ActiveCopy == CopyA ? CopyB : CopyA;
        byte[] image = new byte[ImageLength];
        originalHeader?.CopyTo(image, 0);
        image.AsSpan(512).Fill(0xff);
        W32(image, Magic);
        W16(image.AsSpan(4), 5);
        W16(image.AsSpan(6), ActiveCopy == 0 ? 0 : unchecked((ushort)(Generation + 1)));
        W16(image.AsSpan(8), Slots.Count(slot => records[slot]![12] == 1));
        W16(image.AsSpan(10), Slots.Count(slot => records[slot]![12] == 0));
        W16(image.AsSpan(12), 64);
        W16(image.AsSpan(14), 64);
        W16(image.AsSpan(16), BigCount);
        W16(image.AsSpan(18), SmallCount);
        W32(image.AsSpan(20), OwnerOffset);
        W32(image.AsSpan(24), OwnerOffset + BigCount * 2);
        W32(image.AsSpan(28), RecordOffset);
        W32(image.AsSpan(32), RecordOffset);
        image[CommitOffset] = 0xff;
        W32(image.AsSpan(40), 0);
        W32(image.AsSpan(44), NextIdentity);
        for (int i = 0; i < owners.Length; i++) W16(image.AsSpan(OwnerOffset + i * 2), owners[i]);
        foreach (int slot in Slots) records[slot]!.CopyTo(image.AsSpan(RecordOffset + slot * RecordSize));
        return (next, image);
    }

    private bool TryOwners(out ushort[] owners)
    {
        owners = new ushort[BigCount + SmallCount];
        Array.Fill(owners, (ushort)0xffff);
        var identities = new HashSet<uint>();
        foreach (int slot in Slots)
        {
            byte[] entry = records[slot]!;
            int size = (int)U32(entry.AsSpan(4));
            uint id = U32(entry.AsSpan(8));
            if (size < 1 || size > 0x800000 || id == 0 || id >= NextIdentity || !identities.Add(id) ||
                entry[12] > 1 || entry[103] != 0 || entry[15] > 2) return false;
            if (entry[0] == 3)
            {
                if (entry[14] >= 4 || entry[13] != 0 || size > LegacyCapacity(entry[14])) return false;
            }
            else
            {
                int count = (LogicalSpan(size) + Unit(entry[12]) - 1) / Unit(entry[12]);
                if (entry[13] != count || count > 8 || entry[14] != 0xff ||
                    entry.AsSpan(16 + count, 8 - count).ContainsAnyExcept((byte)0xff)) return false;
                for (int i = 0; i < count; i++)
                    if (entry[16 + i] >= (entry[12] == 0 ? SmallCount : BigCount)) return false;
            }
            foreach (var (address, span) in Extents(entry))
            {
                int end = address + span;
                for (int n = 0; n < owners.Length; n++)
                {
                    int sizeOfUnit = n < BigCount ? Unit(1) : Unit(0);
                    int start = n < BigCount ? RegionStart(1) + n * sizeOfUnit : RegionStart(0) + (n - BigCount) * sizeOfUnit;
                    if (start >= end || start + sizeOfUnit <= address) continue;
                    if (owners[n] != 0xffff) return false;
                    owners[n] = (ushort)slot;
                }
            }
        }
        return true;
    }

    private static IEnumerable<(int Address, int Size)> Extents(byte[] entry)
    {
        if (entry[0] == 3)
        {
            int start = entry[14] == 0 ? 0x100000 : entry[14] * 0x800000;
            int size = ((int)U32(entry.AsSpan(4)) + 0x1ffff) & ~0x1ffff;
            yield return (start,size);
        }
        else
        {
            int unit = Unit(entry[12]);
            for (int i = 0; i < entry[13]; i++) yield return (RegionStart(entry[12]) + entry[16 + i] * unit, unit);
        }
    }

    private static int LogicalSpan(int size) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(32768, size));
    private static int Unit(int storageClass) => storageClass == 0 ? 0x20000 : 0x100000;
    private static int RegionStart(int storageClass) => storageClass == 0 ? 0x100000 : 0x400000;
    private static uint LegacyCapacity(int slot) => slot == 0 ? 0x700000u : 0x800000u;
    private static bool HasBattery(byte mapper) => mapper is 3 or 6 or 9 or 0x0d or 0x0f or 0x10 or 0x13 or 0x1b or 0x1e or 0x22 or 0xfc or 0xfd or 0xfe or 0xff;
    private static bool BatterySave(byte mapper, byte ram) => HasBattery(mapper) && (ram != 0 || mapper is 5 or 6);
    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    private static void W16(Span<byte> bytes, int value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes,(ushort)value);
    private static void W32(Span<byte> bytes, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes,value);
}
