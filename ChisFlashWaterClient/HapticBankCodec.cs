using System.Buffers.Binary;
using System.Text.Json;
using ClientText = ChisFlashWaterClient.Services.LocalizedText;

namespace ChisFlashWaterClient;

/// <summary>1.2L 震感步骤：driver 槽位使用 Effect/Ms/Amplitude，legacy 槽位使用 On/Ms。</summary>
internal readonly record struct HapticStep(byte Effect, ushort Ms, double Amplitude, bool On);

/// <summary>1.2L DRV2605L 驱动参数（对齐 firmware/src/wave_program.c 与 web/haptic-debug.js）。</summary>
internal sealed record HapticDriverProfile(
    byte Rated = 48,
    byte Clamp = 80,
    byte DriveTime = 19,
    byte Brake = 3,
    byte Loop = 1,
    byte Bemf = 2,
    byte Sample = 3,
    byte Blanking = 1,
    byte Idiss = 1,
    bool Stabilizer = true,
    bool HalfCycle = false,
    bool StartupBoost = true,
    bool OpenLoop = false,
    byte OpenPeriod = 60,
    bool SupplyComp = true,
    byte Extra1 = 0,
    byte ExtraValue1 = 0,
    byte Extra2 = 0,
    byte ExtraValue2 = 0)
{
    internal static readonly HapticDriverProfile Default = new();
}

/// <summary>1.2L 单个槽位震感程序（legacy / driver / sustain / release）。</summary>
internal sealed record HapticSlot(
    int Id,
    string Kind,
    string Name,
    byte Repeat,
    IReadOnlyList<HapticStep> Steps,
    HapticDriverProfile? Profile = null,
    bool IsRelease = false,
    int? SustainStart = null,
    int? SustainEnd = null)
{
    internal bool IsDriver => string.Equals(Kind, "driver", StringComparison.OrdinalIgnoreCase);
    internal bool HasSustain => SustainStart.HasValue && SustainEnd.HasValue;
    internal byte OpCode => IsDriver ? (IsRelease ? (byte)5 : HasSustain ? (byte)4 : (byte)3) : (byte)1;
}

/// <summary>1.2L 震感库解析结果。</summary>
internal sealed record HapticBankParseResult(
    string? Schema,
    string? Sha256,
    IReadOnlyList<HapticSlot?> Slots,
    IReadOnlyList<uint> FileCrcs)
{
    internal int Capacity => Slots.Count;
    internal int PopulatedCount => Slots.Count(s => s is not null);
}

/// <summary>
/// ChisFlash 1.2L 震感库纯编解码器（无串口依赖，供 Core 策略校验与 Devices 协议共用）。
/// 对齐 firmware/src/effect_program.c、wave_program.c 及 web/direct-flash.js、haptic-debug.js。
/// </summary>
internal static class HapticBankCodec
{
    internal const uint UploadMagicCfp8 = 0x38504643u; // "CFP8"
    internal const uint DebugMagicCfd9 = 0x39444643u;  // "CFD9"
    internal const uint CommitMagicEnd8 = 0x38444E45u; // "END8"
    internal const uint ProgramMagicHpr8 = 0x38525048u; // "HPR8"
    internal const uint WaveMagicHpad = 0x44415048u;    // "HPAD"
    internal const int RequestLengthBytes = 64;
    internal const int MaxSlots = 50;
    internal const int LegacySlotCount = 30;

    internal static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFF_FFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc >> 1) ^ ((crc & 1u) != 0 ? 0xEDB8_8320u : 0u);
        }
        return ~crc;
    }

    internal static uint ComputeWaveCrc32(ReadOnlySpan<byte> slot64)
    {
        uint crc = 0xFFFF_FFFFu;
        for (int i = 0; i < 64; i++)
        {
            crc ^= (i is >= 40 and < 44) ? (byte)0 : slot64[i];
            for (int j = 0; j < 8; j++)
                crc = (crc >> 1) ^ ((crc & 1u) != 0 ? 0xEDB8_8320u : 0u);
        }
        return ~crc;
    }

    /// <summary>生成 64 字节 HPR8 / HPAD 槽位载荷（与 firmware/src/effect_program.c 完全一致）。</summary>
    internal static byte[] BuildProgramBytes(HapticSlot slot)
    {
        byte[] buf = new byte[64];
        if (slot.IsDriver)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), WaveMagicHpad);
            byte op = slot.OpCode;
            buf[4] = slot.IsRelease ? (byte)0 : (byte)slot.Steps.Count;
            buf[5] = slot.IsRelease
                ? (byte)0
                : slot.HasSustain
                    ? (byte)((slot.SustainStart!.Value << 4) | slot.SustainEnd!.Value)
                    : slot.Repeat;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), op);
            if (!slot.IsRelease)
            {
                FillDriverSteps(buf.AsSpan(8, 32), slot.Steps);
                FillDriverProfile(buf.AsSpan(44, 12), slot.Profile ?? HapticDriverProfile.Default);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40, 4), ComputeWaveCrc32(buf));
            return buf;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), ProgramMagicHpr8);
        buf[4] = (byte)slot.Steps.Count;
        buf[5] = slot.Repeat;
        for (int i = 0; i < slot.Steps.Count; i++)
        {
            var step = slot.Steps[i];
            ushort encoded = (ushort)((step.On ? 0x8000 : 0) | (step.Ms & 0x7FFF));
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8 + i * 2, 2), encoded);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(40, 4), ComputeCrc32(buf.AsSpan(0, 40)));
        return buf;
    }

    internal static uint ComputeProgramCrc32(HapticSlot slot)
    {
        byte[] bytes = BuildProgramBytes(slot);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40, 4));
    }

    /// <summary>生成 64 字节 CFP8 槽位写入/清空请求帧（slot=null 表示 op=2 清空该槽位）。</summary>
    internal static byte[] BuildUploadRequest(int slotId, HapticSlot? slot, uint token)
    {
        if (slotId is < 1 or > MaxSlots)
            throw new ArgumentOutOfRangeException(nameof(slotId), ClientText.Tf("client", "haptic_err_slot_range", "Slot ID must be 1-{0}.", MaxSlots));
        if (token == 0) token = 1;

        byte[] req = new byte[RequestLengthBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(0, 4), UploadMagicCfp8);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(4, 4), token);
        req[9] = (byte)slotId;

        if (slot is null)
        {
            req[8] = 2;
        }
        else if (slot.IsDriver)
        {
            req[8] = slot.OpCode;
            if (!slot.IsRelease)
            {
                req[10] = (byte)slot.Steps.Count;
                req[11] = slot.HasSustain
                    ? (byte)((slot.SustainStart!.Value << 4) | slot.SustainEnd!.Value)
                    : slot.Repeat;
                FillDriverSteps(req.AsSpan(12, 32), slot.Steps);
                FillDriverProfile(req.AsSpan(44, 12), slot.Profile ?? HapticDriverProfile.Default);
            }
        }
        else
        {
            req[8] = 1;
            req[10] = (byte)slot.Steps.Count;
            req[11] = slot.Repeat;
            for (int i = 0; i < slot.Steps.Count; i++)
            {
                var step = slot.Steps[i];
                ushort encoded = (ushort)((step.On ? 0x8000 : 0) | (step.Ms & 0x7FFF));
                BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(12 + i * 2, 2), encoded);
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(56, 4), ComputeCrc32(req.AsSpan(0, 56)));
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(60, 4), CommitMagicEnd8);
        return req;
    }

    /// <summary>生成 64 字节 CFD9 能力/掩码查询帧（op=4 查能力，op=6 查 50 槽高 18 位掩码）。</summary>
    internal static byte[] BuildDebugQueryRequest(byte op, byte versionOrId, uint token)
    {
        if (token == 0) token = 1;
        byte[] req = new byte[RequestLengthBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(0, 4), DebugMagicCfd9);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(4, 4), token);
        req[8] = op;
        req[9] = versionOrId;
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(56, 4), ComputeCrc32(req.AsSpan(0, 56)));
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(60, 4), CommitMagicEnd8);
        return req;
    }

    private static void FillDriverSteps(Span<byte> dest, IReadOnlyList<HapticStep> steps)
    {
        for (int i = 0; i < steps.Count && i < 8; i++)
        {
            var s = steps[i];
            int off = i * 4;
            BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(off, 2), s.Ms);
            dest[off + 2] = s.Effect;
            if (s.Effect is 252 or 253)
            {
                // 与 JS Math.round(x) 对齐：朝 +∞ 舍入，避免负数 .5 银行家舍入产生 1-LSB 差异
                double scaled = s.Amplitude * (s.Amplitude < 0 ? 128.0 : 127.0) / 100.0;
                int rounded = (int)Math.Floor(scaled + 0.5);
                dest[off + 3] = unchecked((byte)rounded);
            }
        }
    }

    private static void FillDriverProfile(Span<byte> dest, HapticDriverProfile c)
    {
        dest[0] = c.Rated;
        dest[1] = c.Clamp;
        dest[2] = (byte)((c.StartupBoost ? 0x80 : 0) | (c.DriveTime & 0x1F));
        dest[3] = (byte)(0x80 | ((c.Brake & 0x07) << 4) | ((c.Loop & 0x03) << 2) | (c.Bemf & 0x03));
        dest[4] = (byte)(0x80 | (c.Stabilizer ? 0x40 : 0) | ((c.Sample & 0x03) << 4) | ((c.Blanking & 0x03) << 2) | (c.Idiss & 0x03));
        dest[5] = (byte)(0xA0 | (c.HalfCycle ? 0x04 : 0) | (c.OpenLoop ? 0x01 : 0) | (c.SupplyComp ? 0 : 0x10));
        dest[6] = 0x20;
        dest[7] = c.OpenPeriod;
        dest[8] = c.Extra1;
        dest[9] = c.ExtraValue1;
        dest[10] = c.Extra2;
        dest[11] = c.ExtraValue2;
    }

    /// <summary>
    /// 解析震感库 JSON（兼容 chisflash-slots-v2 / v1、library.slots 与 programs 数组）。
    /// 对齐 web/direct-flash.js：不绑定也不强制校验文件的 sha256 / crcs / mask 元数据。
    /// </summary>
    internal static HapticBankParseResult ParseBankJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new FormatException(ClientText.T("client", "strat_haptic_empty", "Haptic bank JSON is empty."));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException(ClientText.T("client", "strat_haptic_root", "Haptic bank root must be a JSON object."));

        string? schema = root.TryGetProperty("schema", out var schemaEl) && schemaEl.ValueKind == JsonValueKind.String
            ? schemaEl.GetString()
            : null;
        string? sha256 = root.TryGetProperty("sha256", out var shaEl) && shaEl.ValueKind == JsonValueKind.String
            ? shaEl.GetString()
            : null;

        var fileCrcs = new List<uint>();
        JsonElement source = root;
        if (root.TryGetProperty("library", out var libEl) && libEl.ValueKind == JsonValueKind.Object)
            source = libEl;

        if (source.TryGetProperty("crcs", out var crcsEl) && crcsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in crcsEl.EnumerateArray())
                if (c.ValueKind == JsonValueKind.Number && c.TryGetUInt32(out uint val))
                    fileCrcs.Add(val);
        }

        if (source.TryGetProperty("slots", out var slotsEl) && slotsEl.ValueKind == JsonValueKind.Array)
        {
            int rawCount = slotsEl.GetArrayLength();
            if (rawCount is < 1 or > MaxSlots)
                throw new FormatException(ClientText.Tf("client", "haptic_err_bank_count", "Haptic bank must contain 1-{0} slots (got {1}).", MaxSlots, rawCount));
            int capacity = rawCount > LegacySlotCount ? MaxSlots : LegacySlotCount;
            var slots = new HapticSlot?[capacity];
            int idx = 0;
            foreach (var item in slotsEl.EnumerateArray())
            {
                if (item.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    slots[idx] = ParseSlot(item, idx + 1);
                idx++;
            }
            return new HapticBankParseResult(schema, sha256, slots, fileCrcs);
        }

        JsonElement programsEl = default;
        bool hasPrograms =
            (source.TryGetProperty("programs", out programsEl) && programsEl.ValueKind == JsonValueKind.Array) ||
            (root.TryGetProperty("points", out var ptsEl) && ptsEl.ValueKind == JsonValueKind.Object &&
             ptsEl.TryGetProperty("programs", out programsEl) && programsEl.ValueKind == JsonValueKind.Array) ||
            (source.TryGetProperty("items", out programsEl) && programsEl.ValueKind == JsonValueKind.Array);

        if (!hasPrograms)
            throw new FormatException(ClientText.T("client", "strat_haptic_no_slots", "Missing slots or programs array."));

        int maxId = 0;
        if (root.TryGetProperty("slotCount", out var scEl) && scEl.TryGetInt32(out int sc))
            maxId = Math.Max(maxId, sc);
        var parsed = new List<HapticSlot>();
        foreach (var item in programsEl.EnumerateArray())
        {
            var slot = ParseSlot(item, parsed.Count + 1);
            if (slot.Id is < 1 or > MaxSlots)
                throw new FormatException(ClientText.Tf("client", "haptic_err_slot_range", "Slot ID must be 1-{0}.", MaxSlots));
            maxId = Math.Max(maxId, slot.Id);
            parsed.Add(slot);
        }
        int targetCap = maxId > LegacySlotCount ? MaxSlots : LegacySlotCount;
        var outSlots = new HapticSlot?[targetCap];
        foreach (var s in parsed)
        {
            if (outSlots[s.Id - 1] is not null)
                throw new FormatException(ClientText.Tf("client", "haptic_err_dup_slot", "Duplicate haptic slot ID: #{0}.", s.Id));
            outSlots[s.Id - 1] = s;
        }
        return new HapticBankParseResult(schema, sha256, outSlots, fileCrcs);
    }

    private static HapticSlot ParseSlot(JsonElement el, int fallbackId)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new FormatException(ClientText.Tf("client", "haptic_err_slot_object", "Slot #{0} must be a JSON object.", fallbackId));

        int id = fallbackId;
        if (el.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int parsedId))
            id = parsedId;
        else if (el.TryGetProperty("effectId", out var eidEl) && eidEl.TryGetInt32(out int parsedEid))
            id = parsedEid;

        string kind = el.TryGetProperty("kind", out var kEl) && kEl.ValueKind == JsonValueKind.String
            ? kEl.GetString() ?? "legacy"
            : "legacy";
        string name = el.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
            ? nEl.GetString() ?? ""
            : "";

        bool isDriver = string.Equals(kind, "driver", StringComparison.OrdinalIgnoreCase);
        bool isRelease = el.TryGetProperty("release", out var relEl) && relEl.ValueKind == JsonValueKind.True;
        if (isDriver && isRelease)
            return new HapticSlot(id, "driver", name, 1, [], HapticDriverProfile.Default, IsRelease: true);

        byte repeat = el.TryGetProperty("repeat", out var repEl) && repEl.TryGetInt32(out int r)
            ? (byte)Math.Clamp(r, 1, 255)
            : (byte)1;

        int? sustainStart = null;
        int? sustainEnd = null;
        if (isDriver && el.TryGetProperty("sustain", out var susEl) && susEl.ValueKind == JsonValueKind.Object)
        {
            if (susEl.TryGetProperty("start", out var ss) && ss.TryGetInt32(out int ssv) &&
                susEl.TryGetProperty("end", out var se) && se.TryGetInt32(out int sev))
            {
                sustainStart = ssv;
                sustainEnd = sev;
                repeat = 1;
            }
        }

        if (!el.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
            throw new FormatException(ClientText.Tf("client", "haptic_err_no_steps", "Slot #{0} is missing steps array.", id));

        var steps = new List<HapticStep>(stepsEl.GetArrayLength());
        foreach (var st in stepsEl.EnumerateArray())
        {
            int ms = st.TryGetProperty("ms", out var msEl) && msEl.TryGetInt32(out int msv) ? msv : 0;
            if (isDriver)
            {
                byte effect = st.TryGetProperty("effect", out var efEl) && efEl.TryGetInt32(out int efv) ? (byte)efv : (byte)0;
                double amp = st.TryGetProperty("amplitude", out var aEl) && aEl.TryGetDouble(out double av) ? av : 0;
                if (ms is < 1 or > 60000)
                    throw new FormatException(ClientText.Tf("client", "haptic_err_step_ms", "Slot #{0} has invalid step duration: {1} ms.", id, ms));
                steps.Add(new HapticStep(effect, (ushort)ms, amp, On: effect != 0));
            }
            else
            {
                bool on = st.TryGetProperty("on", out var onEl) && onEl.ValueKind == JsonValueKind.True;
                if (ms is < 1 or > 10000)
                    throw new FormatException(ClientText.Tf("client", "haptic_err_step_ms", "Slot #{0} has invalid step duration: {1} ms.", id, ms));
                steps.Add(new HapticStep(0, (ushort)ms, 0, on));
            }
        }

        if (isDriver && steps.Count is < 1 or > 8)
            throw new FormatException(ClientText.Tf("client", "haptic_err_driver_steps", "Driver slot #{0} must have 1-8 steps (got {1}).", id, steps.Count));
        if (!isDriver && steps.Count is < 1 or > 16)
            throw new FormatException(ClientText.Tf("client", "haptic_err_legacy_steps", "Legacy slot #{0} must have 1-16 steps (got {1}).", id, steps.Count));

        HapticDriverProfile? profile = null;
        if (isDriver)
        {
            var d = HapticDriverProfile.Default;
            if (el.TryGetProperty("profile", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                static byte ByteProp(JsonElement obj, string key, byte fallback) =>
                    obj.TryGetProperty(key, out var v) && v.TryGetInt32(out int n) ? (byte)Math.Clamp(n, 0, 255) : fallback;
                static bool BoolProp(JsonElement obj, string key, bool fallback) =>
                    obj.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

                profile = new HapticDriverProfile(
                    Rated: ByteProp(p, "rated", d.Rated),
                    Clamp: ByteProp(p, "clamp", d.Clamp),
                    DriveTime: ByteProp(p, "driveTime", d.DriveTime),
                    Brake: ByteProp(p, "brake", d.Brake),
                    Loop: ByteProp(p, "loop", d.Loop),
                    Bemf: ByteProp(p, "bemf", d.Bemf),
                    Sample: ByteProp(p, "sample", d.Sample),
                    Blanking: ByteProp(p, "blanking", d.Blanking),
                    Idiss: ByteProp(p, "idiss", d.Idiss),
                    Stabilizer: BoolProp(p, "stabilizer", d.Stabilizer),
                    HalfCycle: BoolProp(p, "halfCycle", d.HalfCycle),
                    StartupBoost: BoolProp(p, "startupBoost", d.StartupBoost),
                    OpenLoop: BoolProp(p, "openLoop", d.OpenLoop),
                    OpenPeriod: ByteProp(p, "openPeriod", d.OpenPeriod),
                    SupplyComp: BoolProp(p, "supplyComp", d.SupplyComp),
                    Extra1: ByteProp(p, "extra1", d.Extra1),
                    ExtraValue1: ByteProp(p, "extraValue1", d.ExtraValue1),
                    Extra2: ByteProp(p, "extra2", d.Extra2),
                    ExtraValue2: ByteProp(p, "extraValue2", d.ExtraValue2));
            }
            else
            {
                profile = d;
            }
        }

        return new HapticSlot(id, isDriver ? "driver" : "legacy", name, repeat, steps, profile,
            IsRelease: false, SustainStart: sustainStart, SustainEnd: sustainEnd);
    }
}
