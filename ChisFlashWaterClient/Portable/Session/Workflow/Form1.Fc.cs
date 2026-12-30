using GbaMultiMenuBuilder.Fc;

namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private sealed class FcIo : IFcCardIo
    {
        private readonly Form1 owner;
        private readonly WaterDeviceProtocol protocol;
        private readonly WaterCartScanResult device;
        private int selectedRomBank=-1;
        public string DeviceId {get;}
        // 盖中盖口径：读数失败不设失败状态。几何读到 0 时用卡型固定值作为地址运算基准，
        // 这是防越界的算术前提，不是按 ID 猜容量；读写照跑。
        public int Capacity=>device.Geometry.DeviceSizeBytes>0?device.Geometry.DeviceSizeBytes:FcMbcxCodec.CapacityBytes;
        public int SectorBytes=>device.Geometry.SectorSizeBytes>0?device.Geometry.SectorSizeBytes:128*1024;
        public bool Writable=>true;
        public FcIo(Form1 owner,string port,CancellationToken ct)
        {
            this.owner=owner;ct.ThrowIfCancellationRequested();protocol=new WaterDeviceProtocol(port,owner.ReportTransferredBytes);
            try
            {
                owner.OpenProgrammerProtocol(protocol,ProgrammerKind.BeggarLegacy);
                // 每次操作都在设备侧现场重读；probe 读失败照样继续，不抛异常、不拒绝读写。
                _=WaterCartScanner.TryScanBeggarMaxGbc(protocol,owner.AppendLog,out var detected,scanContent:false);
                device=detected;DeviceId=port+"|"+detected.RawNorIdHex;
                owner.UpdateFcHardwareInfo(device);
            }
            catch{protocol.Dispose();throw;}
        }
        public void EnsureNorPresent()
        {
            if (!owner.HasWritableNor(device, out string reason)) throw new InvalidOperationException(reason);
        }

        public byte[] Read(int address,int length,CancellationToken ct)
        {
            if(address<0||length<0||address>Math.Min(Capacity,FcMbcxCodec.CapacityBytes)-length)throw new ArgumentOutOfRangeException(nameof(address));
            var data=new byte[length];
            for(int offset=0;offset<length;)
            {
                ct.ThrowIfCancellationRequested();int absolute=address+offset,bank=absolute>>14,within=absolute&0x3fff;
                int size=Math.Min(4096,Math.Min(length-offset,16384-within));var chunk=new byte[size];
                if(selectedRomBank!=bank){if(!TrySwitchBeggarMaxRomBank(protocol,bank))throw new IOException("MIX ROM bank selection failed.");selectedRomBank=bank;}
                if(!protocol.TryReadGbc((uint)(GetBeggarMaxBankBaseAddress(protocol,bank)+within),chunk, Timeout.Infinite))throw new IOException("MIX MBCX read failed.");
                chunk.CopyTo(data,offset);offset+=size;
            }
            return data;
        }
        public void RewriteSector(int address,byte[] data,CancellationToken ct)
        {
            if(!Writable||address<0||address%SectorBytes!=0||data.Length!=SectorBytes||address>Math.Min(Capacity,FcMbcxCodec.CapacityBytes)-SectorBytes)
                throw new InvalidOperationException("Invalid/protected NES sector write.");
            // 盖中盖标准：设备等待不设超时，只保留用户主动取消。
            selectedRomBank=-1;
            try{owner.RewriteBeggarMaxSector(protocol,address,data,device.Geometry,"NES MBCX",ct);}
            finally {selectedRomBank=-1;}
        }
        public byte[] ReadSave(int start,int size,CancellationToken ct)
        {
            if(start<0||size<0||start>524288-size)throw new InvalidDataException("Invalid MIX SRAM read range.");
            byte[] data=new byte[size];
            selectedRomBank=-1;
            if(!TrySetBeggarMaxRamEnabled(protocol,true))throw new IOException("SRAM enable failed.");
            int selectedRamBank = -1;
            try {
                for(int offset=0;offset<size;){
                    ct.ThrowIfCancellationRequested();int address=start+offset,bytes=Math.Min(4096,Math.Min(size-offset,8192-(address&8191)));byte[] chunk=new byte[bytes];
                    int bank = address >> 13;
                    if (bank != selectedRamBank)
                    {
                        if (!TrySwitchBeggarMaxRamBank(protocol, bank)) throw new IOException("SRAM bank failed.");
                        selectedRamBank = bank;
                    }
                    if (!protocol.TryReadGbc((uint)(0xa000 + (address & 8191)), chunk, Timeout.Infinite))
                        throw new IOException("MIX SRAM read failed.");
                    chunk.CopyTo(data,offset);offset+=bytes;
                }
            } finally {TrySetBeggarMaxRamEnabled(protocol,false);}
            return data;
        }
        public void WriteSave(int start,byte[] data,CancellationToken ct)
        {
            if(!Writable||start<0||start>60*8192-data.Length)throw new InvalidDataException("Invalid/protected MIX save range.");
            selectedRomBank=-1;
            if(!TrySetBeggarMaxRamEnabled(protocol,true))throw new IOException("SRAM enable failed.");
            int selectedRamBank = -1;
            try {
                for(int offset=0;offset<data.Length;){
                    ct.ThrowIfCancellationRequested();int address=start+offset,bytes=Math.Min(4096,Math.Min(data.Length-offset,8192-(address&8191)));var chunk=data.AsSpan(offset,bytes).ToArray();
                    int bank = address >> 13;
                    if (bank != selectedRamBank)
                    {
                        if (!TrySwitchBeggarMaxRamBank(protocol, bank)) throw new IOException("SRAM bank failed.");
                        selectedRamBank = bank;
                    }
                    uint bus = (uint)(0xa000 + (address & 8191));
                    if (!protocol.TryWriteGbc(bus, chunk, Timeout.Infinite))
                        throw new IOException("MIX SRAM write failed.");
                    offset+=bytes;
                }
            } finally {TrySetBeggarMaxRamEnabled(protocol,false);}
        }
        public void InitializeSave(int start,int size,byte fill,CancellationToken ct)
        {
            if(start<0||size<0||start>60*8192-size)throw new InvalidDataException("Invalid MIX save range.");
            selectedRomBank=-1;
            if(!TrySetBeggarMaxRamEnabled(protocol,true))throw new IOException("SRAM enable failed.");
            int selectedRamBank = -1;
            try {
                for(int address=start;address<start+size;){
                    ct.ThrowIfCancellationRequested();int n=Math.Min(4096,Math.Min(start+size-address,8192-(address&8191)));
                    int bank = address >> 13;
                    if (bank != selectedRamBank)
                    {
                        if (!TrySwitchBeggarMaxRamBank(protocol, bank)) throw new IOException("SRAM bank failed.");
                        selectedRamBank = bank;
                    }
                    byte[] bytes = new byte[n];
                    Array.Fill(bytes, fill);
                    uint bus = (uint)(0xa000 + (address & 8191));
                    if (!protocol.TryWriteGbc(bus, bytes, Timeout.Infinite))
                        throw new IOException("MIX SRAM write failed.");
                    address+=n;
                }
            } finally {TrySetBeggarMaxRamEnabled(protocol,false);}
        }
        public void Dispose()=>protocol.Dispose();
    }
}
