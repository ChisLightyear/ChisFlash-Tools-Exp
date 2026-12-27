using System.Buffers.Binary;
using System.Text;

namespace ChisFlashWaterClient;

/// <summary>
/// 跨平台 USB Bulk 双向通道抽象（由 Android UsbDeviceConnection 或离线伪设备实现）。
/// </summary>
internal interface IUsbBulkPipe : IDisposable
{
    int MaxPacketSizeIn { get; }
    int MaxPacketSizeOut { get; }
    int BulkRead(byte[] buffer, int offset, int count, int timeoutMs);
    int BulkWrite(byte[] buffer, int offset, int count, int timeoutMs);
}

/// <summary>
/// 便携式 PTP/MTP over USB-Bulk 客户端（ISO 15740），用于 Android 等无 WPD 的平台直连 WaterLink Chimera (CAFE:4020)。
/// </summary>
internal sealed class UsbBulkMtpClient : IMtpCartridgeClient
{
    private const int HeaderSize = 12;
    private const int StreamChunkSize = 64 * 1024;
    private const int DefaultTimeoutMs = 10_000;
    private const int CommitResponseTimeoutMs = 30_000;
    private const int MaxPacketRetries = 4;

    private const ushort TypeCommand = 1;
    private const ushort TypeData = 2;
    private const ushort TypeResponse = 3;

    private const ushort OpGetDeviceInfo = 0x1001;
    private const ushort OpOpenSession = 0x1002;
    private const ushort OpCloseSession = 0x1003;
    private const ushort OpGetStorageIds = 0x1004;
    private const ushort OpGetStorageInfo = 0x1005;
    private const ushort OpGetObjectHandles = 0x1007;
    private const ushort OpGetObjectInfo = 0x1008;
    private const ushort OpGetObject = 0x1009;
    private const ushort OpDeleteObject = 0x100B;
    private const ushort OpSendObjectInfo = 0x100C;
    private const ushort OpSendObject = 0x100D;
    private const ushort OpSetObjectPropValue = 0x9804;

    private const ushort RespOk = 0x2001;
    private const ushort RespSessionAlreadyOpen = 0x201E;

    private const ushort FormatFolder = 0x3001;
    private const ushort FormatUndefined = 0x3000;
    private const uint PropObjectFileName = 0xDC07;
    private const uint RootParent = 0xFFFFFFFF;
    private const uint DefaultStorageId = 0x00010001;

    private readonly IUsbBulkPipe pipe;
    private readonly string deviceId;
    private readonly string fallbackName;
    private readonly object ioLock = new();
    private uint transactionId;
    private uint storageId;
    private bool sessionOpened;
    private bool disposed;

    public MtpDeviceInfo DeviceInfo { get; }

    internal UsbBulkMtpClient(IUsbBulkPipe pipe, string deviceId, string fallbackName = "WaterLink Chimera")
    {
        this.pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));
        this.deviceId = deviceId;
        this.fallbackName = string.IsNullOrWhiteSpace(fallbackName) ? "WaterLink Chimera" : fallbackName;

        try
        {
            OpenSession();
            DeviceInfo = ReadDeviceInfo();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (ioLock)
        {
            if (disposed) return;
            disposed = true;
            if (sessionOpened)
            {
                try
                {
                    SendCommand(OpCloseSession, NextTransactionId());
                    _ = ReadResponse();
                }
                catch { }
            }
            pipe.Dispose();
        }
    }

    public MtpStorageInfo GetStorageInfo()
    {
        lock (ioLock)
        {
            uint sid = EnsureStorageId();
            uint tx = NextTransactionId();
            SendCommand(OpGetStorageInfo, tx, sid);
            var (data, resp) = ReadDataAndResponse();
            EnsureOk(resp, OpGetStorageInfo);
            if (data.Length < 26)
                throw new IOException($"MTP GetStorageInfo returned truncated payload ({data.Length} B).");

            int pos = 6; // storageType(2) + fsType(2) + accessCap(2)
            ulong maxCap = ReadU64(data, ref pos);
            ulong freeBytes = ReadU64(data, ref pos);
            pos += 4; // freeSpaceInObjects
            string desc = ReadMtpString(data, ref pos);
            if (string.IsNullOrWhiteSpace(desc)) desc = "NOR";
            return new MtpStorageInfo($"0x{sid:X8}", desc, maxCap, freeBytes);
        }
    }

    public IReadOnlyList<MtpObjectInfo> ListRootObjects()
    {
        lock (ioLock)
        {
            uint sid = EnsureStorageId();
            uint tx = NextTransactionId();
            SendCommand(OpGetObjectHandles, tx, sid, 0x00000000, RootParent);
            var (data, resp) = ReadDataAndResponse();
            EnsureOk(resp, OpGetObjectHandles);
            uint[] handles = ReadU32Array(data);

            var result = new List<MtpObjectInfo>(handles.Length);
            foreach (uint handle in handles)
            {
                uint infoTx = NextTransactionId();
                SendCommand(OpGetObjectInfo, infoTx, handle);
                var (infoData, infoResp) = ReadDataAndResponse();
                EnsureOk(infoResp, OpGetObjectInfo);
                if (infoData.Length < 53)
                    throw new IOException($"MTP GetObjectInfo returned truncated payload ({infoData.Length} B).");

                int pos = 4; // storageId
                ushort format = ReadU16(infoData, ref pos);
                pos += 2; // protectionStatus
                uint compressedSize = ReadU32(infoData, ref pos);
                pos = 52; // jump past thumb/image/parent/assoc/seq fields to Filename string
                string fileName = ReadMtpString(infoData, ref pos);
                bool isFolder = format == FormatFolder;
                result.Add(new MtpObjectInfo(handle.ToString(), fileName, isFolder ? 0UL : compressedSize, isFolder));
            }
            return result;
        }
    }

    public byte[] ReadObject(string objectId, Action<int>? onBytesTransferred = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        uint handle = ParseHandle(objectId);
        lock (ioLock)
        {
            uint tx = NextTransactionId();
            SendCommand(OpGetObject, tx, handle);

            var (data, resp) = ReadDataAndResponseStreaming(onBytesTransferred, ct);
            EnsureOk(resp, OpGetObject);
            return data;
        }
    }

    public string WriteObject(string fileName, byte[] data, Action<int>? onBytesTransferred = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ct.ThrowIfCancellationRequested();
        lock (ioLock)
        {
            uint sid = EnsureStorageId();
            byte[] objInfo = BuildObjectInfo(fileName, (uint)data.Length);

            uint infoTx = NextTransactionId();
            SendCommand(OpSendObjectInfo, infoTx, sid, RootParent);
            SendDataContainer(OpSendObjectInfo, infoTx, objInfo, null, ct);
            var infoResp = ReadResponse();
            EnsureOk(infoResp, OpSendObjectInfo);
            uint newHandle = infoResp.Params.Length >= 3 ? infoResp.Params[2] : 0;

            uint sendTx = NextTransactionId();
            SendCommand(OpSendObject, sendTx);
            SendDataContainer(OpSendObject, sendTx, data, onBytesTransferred, ct);
            var sendResp = ReadResponse(CommitResponseTimeoutMs, ct);
            EnsureOk(sendResp, OpSendObject);

            return newHandle.ToString();
        }
    }

    public void RenameObject(string objectId, string newFileName)
    {
        uint handle = ParseHandle(objectId);
        lock (ioLock)
        {
            byte[] payload = EncodeMtpString(newFileName);
            uint tx = NextTransactionId();
            SendCommand(OpSetObjectPropValue, tx, handle, PropObjectFileName);
            SendDataContainer(OpSetObjectPropValue, tx, payload, null, CancellationToken.None);
            var resp = ReadResponse();
            EnsureOk(resp, OpSetObjectPropValue);
        }
    }

    public void DeleteObject(string objectId)
    {
        uint handle = ParseHandle(objectId);
        lock (ioLock)
        {
            uint tx = NextTransactionId();
            SendCommand(OpDeleteObject, tx, handle, 0x00000000);
            var resp = ReadResponse(CommitResponseTimeoutMs);
            EnsureOk(resp, OpDeleteObject);
        }
    }

    private void OpenSession()
    {
        SendCommand(OpOpenSession, 0, 1);
        var resp = ReadResponse();
        if (resp.Code != RespOk && resp.Code != RespSessionAlreadyOpen)
            throw new IOException($"MTP OpenSession failed: 0x{resp.Code:X4}");
        sessionOpened = true;
        transactionId = 0;
    }

    private MtpDeviceInfo ReadDeviceInfo()
    {
        uint tx = NextTransactionId();
        SendCommand(OpGetDeviceInfo, tx);
        var (data, resp) = ReadDataAndResponse();
        EnsureOk(resp, OpGetDeviceInfo);

        int pos = 0;
        string manufacturer = "";
        string model = "";
        string firmware = "";
        if (data.Length >= 10)
        {
            pos += 8; // standardVersion(2) + vendorExtId(4) + vendorExtVersion(2)
            _ = ReadMtpString(data, ref pos); // vendorExtensionDesc
            pos += 2; // functionalMode
            SkipU16Array(data, ref pos); // operationsSupported
            SkipU16Array(data, ref pos); // eventsSupported
            SkipU16Array(data, ref pos); // devicePropertiesSupported
            SkipU16Array(data, ref pos); // captureFormats
            SkipU16Array(data, ref pos); // imageFormats
            manufacturer = ReadMtpString(data, ref pos);
            model = ReadMtpString(data, ref pos);
            firmware = ReadMtpString(data, ref pos);
        }
        string friendly = !string.IsNullOrWhiteSpace(model) ? model : fallbackName;
        return new MtpDeviceInfo(deviceId, friendly, manufacturer, model, string.IsNullOrWhiteSpace(firmware) ? null : firmware);
    }

    private uint EnsureStorageId()
    {
        if (storageId != 0) return storageId;
        uint tx = NextTransactionId();
        SendCommand(OpGetStorageIds, tx);
        var (data, resp) = ReadDataAndResponse();
        EnsureOk(resp, OpGetStorageIds);
        uint[] ids = ReadU32Array(data);
        storageId = ids.Length > 0 ? ids[0] : DefaultStorageId;
        return storageId;
    }

    private uint NextTransactionId() => ++transactionId;

    private static uint ParseHandle(string objectId)
    {
        if (uint.TryParse(objectId, out uint handle)) return handle;
        if (objectId.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(objectId[2..], System.Globalization.NumberStyles.HexNumber, null, out handle))
            return handle;
        throw new InvalidDataException($"Invalid MTP object handle: {objectId}");
    }

    private static void EnsureOk(PtpResponse resp, ushort opCode)
    {
        if (resp.Code != RespOk)
            throw new IOException($"MTP operation 0x{opCode:X4} failed with response 0x{resp.Code:X4}.");
    }

    private void SendCommand(ushort opCode, uint txId, params uint[] parameters)
    {
        int total = HeaderSize + parameters.Length * 4;
        var buf = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)total);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), TypeCommand);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(6, 2), opCode);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), txId);
        for (int i = 0; i < parameters.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(HeaderSize + i * 4, 4), parameters[i]);
        WriteAll(buf, 0, total, sendZlpIfAligned: true);
    }

    private void SendDataContainer(ushort opCode, uint txId, byte[] payload, Action<int>? onBytesTransferred, CancellationToken ct)
    {
        uint totalLen = checked((uint)(HeaderSize + payload.Length));
        var header = new byte[HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), totalLen);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), TypeData);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), opCode);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), txId);

        int maxOut = pipe.MaxPacketSizeOut;
        if (payload.Length == 0)
        {
            WriteAll(header, 0, HeaderSize, sendZlpIfAligned: maxOut > 0 && HeaderSize % maxOut == 0);
            return;
        }

        // 将 12 字节头与首块合并发送，减少一次 USB 事务并保证总长度对齐判断精确。
        int firstChunk = Math.Min(StreamChunkSize - HeaderSize, payload.Length);
        var buf = new byte[HeaderSize + firstChunk];
        Buffer.BlockCopy(header, 0, buf, 0, HeaderSize);
        Buffer.BlockCopy(payload, 0, buf, HeaderSize, firstChunk);
        ct.ThrowIfCancellationRequested();
        WriteAll(buf, 0, buf.Length, sendZlpIfAligned: false, ct: ct);
        onBytesTransferred?.Invoke(firstChunk);

        int offset = firstChunk;
        while (offset < payload.Length)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(StreamChunkSize, payload.Length - offset);
            WriteAll(payload, offset, n, sendZlpIfAligned: false, ct: ct);
            offset += n;
            onBytesTransferred?.Invoke(n);
        }

        if (maxOut > 0 && totalLen % (uint)maxOut == 0)
        {
            ct.ThrowIfCancellationRequested();
            pipe.BulkWrite([], 0, 0, DefaultTimeoutMs);
        }
    }

    private void WriteAll(byte[] buffer, int offset, int count, bool sendZlpIfAligned, int timeoutMs = DefaultTimeoutMs, CancellationToken ct = default)
    {
        int written = 0;
        while (written < count)
        {
            ct.ThrowIfCancellationRequested();
            int n = pipe.BulkWrite(buffer, offset + written, count - written, timeoutMs);
            if (n <= 0)
                throw new IOException($"MTP bulk write failed ({written}/{count} bytes sent).");
            written += n;
        }
        int maxOut = pipe.MaxPacketSizeOut;
        if (sendZlpIfAligned && count > 0 && maxOut > 0 && count % maxOut == 0)
        {
            ct.ThrowIfCancellationRequested();
            pipe.BulkWrite([], 0, 0, timeoutMs);
        }
    }

    private (byte[] Data, PtpResponse Response) ReadDataAndResponse() =>
        ReadDataAndResponseStreaming(null, CancellationToken.None);

    private (byte[] Data, PtpResponse Response) ReadDataAndResponseStreaming(Action<int>? onBytesTransferred, CancellationToken ct)
    {
        var first = ReadContainerHeaderAndPrefix(out uint totalLen, out ushort type, out ushort code, out uint txId, out byte[] prefix, DefaultTimeoutMs, ct);
        if (type == TypeResponse)
            return ([], ParseResponseFromContainer(code, txId, prefix));
        if (type != TypeData)
            throw new IOException($"Unexpected PTP container type {type} (code 0x{code:X4}).");

        _ = first;
        int payloadLen = checked((int)(totalLen - HeaderSize));
        var payload = new byte[payloadLen];
        int copied = Math.Min(prefix.Length, payloadLen);
        if (copied > 0)
        {
            Buffer.BlockCopy(prefix, 0, payload, 0, copied);
            onBytesTransferred?.Invoke(copied);
        }

        while (copied < payloadLen)
        {
            ct.ThrowIfCancellationRequested();
            int ask = Math.Min(StreamChunkSize, payloadLen - copied);
            int n = ReadNonEmpty(payload, copied, ask, DefaultTimeoutMs, ct);
            copied += n;
            onBytesTransferred?.Invoke(n);
        }

        var resp = ReadResponse(DefaultTimeoutMs, ct);
        return (payload, resp);
    }

    private PtpResponse ReadResponse(int timeoutMs = DefaultTimeoutMs, CancellationToken ct = default)
    {
        _ = ReadContainerHeaderAndPrefix(out uint totalLen, out ushort type, out ushort code, out uint txId, out byte[] prefix, timeoutMs, ct);
        if (type != TypeResponse)
            throw new IOException($"Expected PTP Response container (3), got {type} (code 0x{code:X4}).");
        int remaining = Math.Max(0, (int)(totalLen - HeaderSize) - prefix.Length);
        if (remaining > 0)
        {
            var full = new byte[prefix.Length + remaining];
            Buffer.BlockCopy(prefix, 0, full, 0, prefix.Length);
            int pos = prefix.Length;
            while (pos < full.Length)
                pos += ReadNonEmpty(full, pos, full.Length - pos, timeoutMs, ct);
            prefix = full;
        }
        return ParseResponseFromContainer(code, txId, prefix);
    }

    private bool ReadContainerHeaderAndPrefix(out uint totalLen, out ushort type, out ushort code, out uint txId, out byte[] prefix, int timeoutMs = DefaultTimeoutMs, CancellationToken ct = default)
    {
        // 读取至少 12 字节容器头；若单个 Bulk IN 包里连带返回了后续数据，保留在 prefix 中避免丢包。
        int firstReadSize = Math.Max(StreamChunkSize, pipe.MaxPacketSizeIn);
        var buf = new byte[Math.Min(firstReadSize, 4096)];
        int n = ReadNonEmpty(buf, 0, buf.Length, timeoutMs, ct);
        while (n < HeaderSize)
            n += ReadNonEmpty(buf, n, buf.Length - n, timeoutMs, ct);

        totalLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0, 4));
        type = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(4, 2));
        code = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(6, 2));
        txId = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(8, 4));
        if (totalLen < HeaderSize)
            throw new IOException($"Invalid PTP container length: {totalLen}");

        int extra = n - HeaderSize;
        prefix = new byte[extra];
        if (extra > 0)
            Buffer.BlockCopy(buf, HeaderSize, prefix, 0, extra);
        return true;
    }

    private int ReadNonEmpty(byte[] buffer, int offset, int count, int timeoutMs = DefaultTimeoutMs, CancellationToken ct = default)
    {
        for (int attempt = 0; attempt < MaxPacketRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            int n = pipe.BulkRead(buffer, offset, count, timeoutMs);
            if (n > 0) return n;
            if (n < 0) throw new IOException($"MTP bulk read failed with status {n}.");
            // n == 0 可能是上一笔事务的 ZLP，继续重试读取。
        }
        throw new IOException("MTP bulk read returned empty packets repeatedly.");
    }

    private static PtpResponse ParseResponseFromContainer(ushort code, uint txId, byte[] paramBytes)
    {
        int paramCount = paramBytes.Length / 4;
        var parms = new uint[paramCount];
        for (int i = 0; i < paramCount; i++)
            parms[i] = BinaryPrimitives.ReadUInt32LittleEndian(paramBytes.AsSpan(i * 4, 4));
        return new PtpResponse(code, txId, parms);
    }

    private static byte[] BuildObjectInfo(string fileName, uint byteLength)
    {
        byte[] nameBytes = EncodeMtpString(fileName);
        var buf = new byte[52 + nameBytes.Length + 3];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), FormatUndefined);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), byteLength);
        Buffer.BlockCopy(nameBytes, 0, buf, 52, nameBytes.Length);
        // 末尾 3 个空 MTP 字符串（CaptureDate, ModificationDate, Keywords）均已默认为 0。
        return buf;
    }

    internal static byte[] EncodeMtpString(string text)
    {
        if (string.IsNullOrEmpty(text)) return [0];
        if (text.Length > 254)
            throw new ArgumentOutOfRangeException(nameof(text), "MTP string exceeds 254 characters.");
        int charCount = text.Length + 1;
        var buf = new byte[1 + charCount * 2];
        buf[0] = (byte)charCount;
        Encoding.Unicode.GetBytes(text, 0, text.Length, buf, 1);
        return buf;
    }

    internal static string ReadMtpString(byte[] data, ref int pos)
    {
        if (pos >= data.Length) return "";
        int count = data[pos++];
        if (count == 0) return "";
        int bytes = count * 2;
        if (pos + bytes > data.Length)
            throw new IOException("Truncated MTP UTF-16LE string.");
        string s = Encoding.Unicode.GetString(data, pos, bytes).TrimEnd('\0');
        pos += bytes;
        return s;
    }

    private static ushort ReadU16(byte[] data, ref int pos)
    {
        ushort v = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
        pos += 2;
        return v;
    }

    private static uint ReadU32(byte[] data, ref int pos)
    {
        uint v = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
        pos += 4;
        return v;
    }

    private static ulong ReadU64(byte[] data, ref int pos)
    {
        ulong v = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos, 8));
        pos += 8;
        return v;
    }

    private static uint[] ReadU32Array(byte[] data)
    {
        if (data.Length < 4) return [];
        int pos = 0;
        uint count = ReadU32(data, ref pos);
        var arr = new uint[count];
        for (int i = 0; i < count && pos + 4 <= data.Length; i++)
            arr[i] = ReadU32(data, ref pos);
        return arr;
    }

    private static void SkipU16Array(byte[] data, ref int pos)
    {
        if (pos + 4 > data.Length) { pos = data.Length; return; }
        uint count = ReadU32(data, ref pos);
        pos = Math.Min(data.Length, pos + checked((int)count * 2));
    }

    private readonly record struct PtpResponse(ushort Code, uint TransactionId, uint[] Params);
}
