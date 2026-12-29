using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ChisFlash.Preview.Distribution;

public static class NativeBinaryInspector
{
    public static bool ValidateForCurrentPlatform(ReadOnlySpan<byte> binary, out string reason)
    {
        if (binary.Length < 64)
        {
            reason = "File is too small to be a valid native library.";
            return false;
        }

        Architecture arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
            return ValidatePe(binary, arch, out reason);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
            return ValidateElf(binary, arch, out reason);
        if (OperatingSystem.IsMacOS())
            return ValidateMachO(binary, arch, out reason);

        reason = "Native library validation is not supported for the current OS.";
        return false;
    }

    public static bool ValidatePe(ReadOnlySpan<byte> data, Architecture expectedArch, out string reason)
    {
        if (data.Length < 0x40 || data[0] != (byte)'M' || data[1] != (byte)'Z')
        {
            reason = "Not a valid Windows DLL (missing MZ header).";
            return false;
        }
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(0x3C, 4));
        if (peOffset < 0 || peOffset + 6 > data.Length)
        {
            reason = "PE header offset is out of range.";
            return false;
        }
        if (data[peOffset] != (byte)'P' || data[peOffset + 1] != (byte)'E' ||
            data[peOffset + 2] != 0 || data[peOffset + 3] != 0)
        {
            reason = "Missing valid PE signature.";
            return false;
        }
        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(peOffset + 4, 2));
        bool match = expectedArch switch
        {
            Architecture.X64 => machine == 0x8664,
            Architecture.Arm64 => machine == 0xAA64,
            Architecture.X86 => machine == 0x014C,
            _ => false,
        };
        if (!match)
        {
            reason = $"DLL architecture mismatch: file is 0x{machine:X4}, process requires {expectedArch}.";
            return false;
        }
        reason = "OK";
        return true;
    }

    public static bool ValidateElf(ReadOnlySpan<byte> data, Architecture expectedArch, out string reason)
    {
        if (data.Length < 20 || data[0] != 0x7F || data[1] != (byte)'E' || data[2] != (byte)'L' || data[3] != (byte)'F')
        {
            reason = "Not a valid ELF shared library (.so).";
            return false;
        }
        byte elfClass = data[4]; // 1 = ELF32, 2 = ELF64
        bool classOk = expectedArch switch
        {
            Architecture.Arm64 or Architecture.X64 => elfClass == 2,
            Architecture.Arm => elfClass == 1,
            _ => false,
        };
        if (!classOk)
        {
            reason = $"SO bitness mismatch: ELF class={elfClass}, process requires {expectedArch}.";
            return false;
        }
        bool littleEndian = data[5] == 1;
        ushort machine = littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(18, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(18, 2));
        bool match = expectedArch switch
        {
            Architecture.Arm64 => machine == 0x00B7,
            Architecture.X64 => machine == 0x003E,
            Architecture.Arm => machine == 0x0028,
            _ => false,
        };
        if (!match)
        {
            reason = $"SO architecture mismatch: ELF e_machine=0x{machine:X4}, process requires {expectedArch}.";
            return false;
        }
        reason = "OK";
        return true;
    }

    public static bool ValidateMachO(ReadOnlySpan<byte> data, Architecture expectedArch, out string reason)
    {
        if (data.Length < 8)
        {
            reason = "Not a valid Mach-O shared library (.dylib).";
            return false;
        }
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data[..4]);
        // 支持 64 位单架构与 Universal/Fat 二进制
        if (magic == 0xFEEDFACF)
        {
            uint cpuType = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
            bool ok = expectedArch switch
            {
                Architecture.Arm64 => cpuType == 0x0100000Cu,
                Architecture.X64 => cpuType == 0x01000007u,
                _ => false,
            };
            if (!ok)
            {
                reason = $"dylib architecture mismatch: cputype=0x{cpuType:X8}, process requires {expectedArch}.";
                return false;
            }
            reason = "OK";
            return true;
        }
        if (magic is 0xCAFEBABE or 0xBEBAFECA)
        {
            uint nfat = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
            if (nfat == 0 || nfat > 16 || data.Length < 8 + nfat * 20)
            {
                reason = "Universal dylib header is corrupted or has an invalid slice count.";
                return false;
            }
            uint expectedCpu = expectedArch switch
            {
                Architecture.Arm64 => 0x0100000Cu,
                Architecture.X64 => 0x01000007u,
                _ => 0u,
            };
            for (int i = 0; i < (int)nfat; i++)
            {
                uint cpu = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8 + i * 20, 4));
                if (expectedCpu != 0 && cpu == expectedCpu)
                {
                    reason = "OK";
                    return true;
                }
            }
            reason = $"Universal dylib does not contain the required architecture ({expectedArch}).";
            return false;
        }
        reason = "Not a valid Mach-O shared library signature.";
        return false;
    }
}
