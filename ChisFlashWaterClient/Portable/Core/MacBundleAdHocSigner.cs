using System.Buffers.Binary;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace ChisFlashWaterClient.Services;

/// <summary>
/// 跨平台 macOS <c>.app</c> 包 Ad-hoc 封签器（兼容 Windows 交叉发布与 macOS 原生校验）：
/// 1. 按 Apple <c>bundlediskrep.cpp</c> V1/V2 规范生成 <c>Contents/_CodeSignature/CodeResources</c>（SHA-1 <c>files</c> + SHA-256 <c>files2</c>）。
/// 2. 更新主 Mach-O 可执行文件末尾 <c>LC_CODE_SIGNATURE</c> 的 <c>CS_CodeDirectory</c>：
///    写入 <c>CFBundleIdentifier</c>、特殊槽 <c>-1</c>（<c>Info.plist</c>）、<c>-2</c>（Requirements）、<c>-3</c>（<c>CodeResources</c>），
///    同步修正 <c>__LINKEDIT</c> 段大小并重算全部代码页 SHA-256 哈希，保留 .NET JIT 所需的 <c>execSegFlags</c>。
/// </summary>
public static class MacBundleAdHocSigner
{
    private const uint MachOMagic64Le = 0xFEEDFACFu;
    private const uint LcSegment64 = 0x19u;
    private const uint LcCodeSignature = 0x1Du;
    private const uint CsMagicEmbeddedSignature = 0xFADE0CC0u;
    private const uint CsMagicCodeDirectory = 0xFADE0C02u;
    private const uint CsSlotCodeDirectory = 0u;
    private const uint CsSlotRequirements = 2u;
    private const uint CsAdhocFlag = 0x00000002u;

    public static string BuildCodeResourcesXml(string contentsDirectory, string mainExecutableName = "ChisFlash.Desktop")
    {
        string fullContents = Path.GetFullPath(contentsDirectory);
        var entries = new List<(string RelPath, string Sha1Base64, string Sha256Base64)>();

        foreach (string file in Directory.EnumerateFiles(fullContents, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(fullContents, file).Replace('\\', '/');
            if (string.Equals(rel, "Info.plist", StringComparison.Ordinal) ||
                string.Equals(rel, "PkgInfo", StringComparison.Ordinal) ||
                rel.StartsWith("_CodeSignature/", StringComparison.Ordinal) ||
                string.Equals(rel, "MacOS/" + mainExecutableName, StringComparison.Ordinal))
            {
                continue;
            }

            byte[] data = File.ReadAllBytes(file);
            string sha1 = Convert.ToBase64String(SHA1.HashData(data));
            string sha256 = Convert.ToBase64String(SHA256.HashData(data));
            entries.Add((rel, sha1, sha256));
        }

        entries.Sort(static (a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));

        var sb = new StringBuilder(4096);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n");
        sb.Append("<plist version=\"1.0\">\n<dict>\n");

        sb.Append("\t<key>files</key>\n\t<dict>\n");
        foreach (var (rel, sha1, _) in entries)
        {
            sb.Append("\t\t<key>").Append(SecurityElement.Escape(rel)).Append("</key>\n");
            sb.Append("\t\t<data>\n\t\t").Append(sha1).Append("\n\t\t</data>\n");
        }
        sb.Append("\t</dict>\n");

        sb.Append("\t<key>files2</key>\n\t<dict>\n");
        foreach (var (rel, _, sha256) in entries)
        {
            sb.Append("\t\t<key>").Append(SecurityElement.Escape(rel)).Append("</key>\n");
            sb.Append("\t\t<dict>\n\t\t\t<key>hash2</key>\n\t\t\t<data>\n\t\t\t").Append(sha256).Append("\n\t\t\t</data>\n\t\t</dict>\n");
        }
        sb.Append("\t</dict>\n");

        sb.Append(
            "\t<key>rules</key>\n" +
            "\t<dict>\n" +
            "\t\t<key>^Resources/</key>\n" +
            "\t\t<true/>\n" +
            "\t\t<key>^Resources/.*\\.lproj/</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>optional</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>1000</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^Resources/.*\\.lproj/locversion.plist$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>omit</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>1100</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^Resources/Base\\.lproj/</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>1010</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^version.plist$</key>\n" +
            "\t\t<true/>\n" +
            "\t</dict>\n" +
            "\t<key>rules2</key>\n" +
            "\t<dict>\n" +
            "\t\t<key>.*\\.dSYM($|/)</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>11</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^(.*/)?\\.DS_Store$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>omit</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>2000</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^(Frameworks|SharedFrameworks|PlugIns|Plug-ins|XPCServices|Helpers|MacOS|Library/(Automator|Spotlight|LoginItems))/</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>nested</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>10</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^.*</key>\n" +
            "\t\t<true/>\n" +
            "\t\t<key>^Info\\.plist$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>omit</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>20</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^PkgInfo$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>omit</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>20</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^Resources/</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>20</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^Resources/.*\\.lproj/</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>optional</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>1000</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^Resources/.*\\.lproj/locversion.plist$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>omit</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>1100</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^Resources/Base\\.lproj/</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>1010</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^[^/]+$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>nested</key>\n" +
            "\t\t\t<true/>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>10</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^embedded\\.provisionprofile$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>20</real>\n" +
            "\t\t</dict>\n" +
            "\t\t<key>^version\\.plist$</key>\n" +
            "\t\t<dict>\n" +
            "\t\t\t<key>weight</key>\n" +
            "\t\t\t<real>20</real>\n" +
            "\t\t</dict>\n" +
            "\t</dict>\n" +
            "</dict>\n</plist>\n");
        return sb.ToString();
    }

    public static string SignAppBundle(
        string appBundleDirectory,
        string bundleIdentifier = "org.chisflash.water.desktop",
        string mainExecutableName = "ChisFlash.Desktop")
    {
        string contentsDir = Path.Combine(appBundleDirectory, "Contents");
        string infoPlistPath = Path.Combine(contentsDir, "Info.plist");
        string exePath = Path.Combine(contentsDir, "MacOS", mainExecutableName);
        if (!File.Exists(infoPlistPath))
            throw new FileNotFoundException("Missing Contents/Info.plist", infoPlistPath);
        if (!File.Exists(exePath))
            throw new FileNotFoundException("Missing main Mach-O executable", exePath);

        string codeSigDir = Path.Combine(contentsDir, "_CodeSignature");
        Directory.CreateDirectory(codeSigDir);
        string codeResourcesPath = Path.Combine(codeSigDir, "CodeResources");
        string xml = BuildCodeResourcesXml(contentsDir, mainExecutableName);
        byte[] codeResourcesBytes = Encoding.UTF8.GetBytes(xml);
        File.WriteAllBytes(codeResourcesPath, codeResourcesBytes);

        byte[] infoPlistBytes = File.ReadAllBytes(infoPlistPath);
        byte[] macho = File.ReadAllBytes(exePath);
        byte[] signedMacho = SignMachOBinaryWithBundleResources(
            macho,
            bundleIdentifier,
            SHA256.HashData(infoPlistBytes),
            SHA256.HashData(codeResourcesBytes));
        File.WriteAllBytes(exePath, signedMacho);
        return codeResourcesPath;
    }

    public static byte[] SignMachOBinaryWithBundleResources(
        byte[] macho,
        string bundleIdentifier,
        byte[] infoPlistSha256,
        byte[] codeResourcesSha256)
    {
        ArgumentNullException.ThrowIfNull(macho);
        if (infoPlistSha256 is not { Length: 32 }) throw new ArgumentException("Info.plist SHA-256 must be 32 bytes.");
        if (codeResourcesSha256 is not { Length: 32 }) throw new ArgumentException("CodeResources SHA-256 must be 32 bytes.");
        if (macho.Length < 64 || BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(0, 4)) != MachOMagic64Le)
            throw new InvalidDataException("Not a 64-bit little-endian Mach-O binary.");

        uint ncmds = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(16, 4));
        int linkeditCmdPos = -1;
        ulong linkeditFileOff = 0;
        ulong linkeditFileSize = 0;
        int sigCmdPos = -1;
        uint sigDataOff = 0;
        uint sigDataSize = 0;

        int pos = 32;
        for (uint i = 0; i < ncmds; i++)
        {
            uint cmd = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos, 4));
            uint cmdSize = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos + 4, 4));
            if (cmd == LcSegment64)
            {
                string segName = Encoding.ASCII.GetString(macho.AsSpan(pos + 8, 16)).TrimEnd('\0');
                if (segName == "__LINKEDIT")
                {
                    linkeditCmdPos = pos;
                    linkeditFileOff = BinaryPrimitives.ReadUInt64LittleEndian(macho.AsSpan(pos + 40, 8));
                    linkeditFileSize = BinaryPrimitives.ReadUInt64LittleEndian(macho.AsSpan(pos + 48, 8));
                }
            }
            else if (cmd == LcCodeSignature)
            {
                sigCmdPos = pos;
                sigDataOff = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos + 8, 4));
                sigDataSize = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos + 12, 4));
            }
            pos += (int)cmdSize;
        }

        if (linkeditCmdPos < 0 || sigCmdPos < 0)
            throw new InvalidDataException("Mach-O binary is missing __LINKEDIT or LC_CODE_SIGNATURE.");
        if (sigDataOff + sigDataSize != (uint)macho.Length || linkeditFileOff + linkeditFileSize != (ulong)macho.Length)
            throw new InvalidDataException("LC_CODE_SIGNATURE is not located at the end of __LINKEDIT.");

        ReadOnlySpan<byte> oldSuper = macho.AsSpan((int)sigDataOff, (int)sigDataSize);
        if (BinaryPrimitives.ReadUInt32BigEndian(oldSuper[..4]) != CsMagicEmbeddedSignature)
            throw new InvalidDataException("Invalid CS_SuperBlob magic.");

        uint blobCount = BinaryPrimitives.ReadUInt32BigEndian(oldSuper.Slice(8, 4));
        byte[]? oldCodeDir = null;
        var otherBlobs = new List<(uint Type, byte[] Data)>();
        byte[]? requirementsBlob = null;

        for (int i = 0; i < blobCount; i++)
        {
            uint bType = BinaryPrimitives.ReadUInt32BigEndian(oldSuper.Slice(12 + i * 8, 4));
            uint bOff = BinaryPrimitives.ReadUInt32BigEndian(oldSuper.Slice(16 + i * 8, 4));
            uint bLen = BinaryPrimitives.ReadUInt32BigEndian(oldSuper.Slice((int)bOff + 4, 4));
            byte[] blobBytes = oldSuper.Slice((int)bOff, (int)bLen).ToArray();
            if (bType == CsSlotCodeDirectory)
                oldCodeDir = blobBytes;
            else
            {
                otherBlobs.Add((bType, blobBytes));
                if (bType == CsSlotRequirements)
                    requirementsBlob = blobBytes;
            }
        }

        if (oldCodeDir is null || BinaryPrimitives.ReadUInt32BigEndian(oldCodeDir.AsSpan(0, 4)) != CsMagicCodeDirectory)
            throw new InvalidDataException("Missing CS_CodeDirectory blob.");

        uint oldIdentOffset = BinaryPrimitives.ReadUInt32BigEndian(oldCodeDir.AsSpan(20, 4));
        byte hashSize = oldCodeDir[36];
        byte hashType = oldCodeDir[37];
        byte pageSizeShift = oldCodeDir[39];
        if (hashSize != 32 || hashType != 2)
            throw new InvalidDataException($"Unsupported CodeDirectory hash format (size={hashSize}, type={hashType}).");

        int pageSize = 1 << pageSizeShift;
        int codeLimit = (int)sigDataOff;
        int nCodeSlots = (codeLimit + pageSize - 1) / pageSize;
        const int nSpecialSlots = 3;

        byte[] identBytes = Encoding.UTF8.GetBytes(bundleIdentifier + "\0");
        int afterIdent = (int)oldIdentOffset + identBytes.Length;
        int alignedHashesStart = (afterIdent + 3) & ~3;
        int newHashOffset = alignedHashesStart + nSpecialSlots * 32;
        int newCodeDirLen = newHashOffset + nCodeSlots * 32;

        byte[] newCodeDir = new byte[newCodeDirLen];
        // 完整保留原有 CodeDirectory 固定头（含 version 0x20400 的 execSegBase / execSegLimit / execSegFlags）。
        oldCodeDir.AsSpan(0, (int)oldIdentOffset).CopyTo(newCodeDir);
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(4, 4), (uint)newCodeDirLen);
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(newCodeDir.AsSpan(12, 4)) | CsAdhocFlag;
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(12, 4), flags);
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(16, 4), (uint)newHashOffset);
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(20, 4), oldIdentOffset);
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(24, 4), nSpecialSlots);
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(28, 4), (uint)nCodeSlots);
        BinaryPrimitives.WriteUInt32BigEndian(newCodeDir.AsSpan(32, 4), (uint)codeLimit);
        identBytes.CopyTo(newCodeDir.AsSpan((int)oldIdentOffset));

        // Special slots: [-3] = CodeResources, [-2] = Requirements (or 0s), [-1] = Info.plist
        codeResourcesSha256.CopyTo(newCodeDir.AsSpan(newHashOffset - 3 * 32, 32));
        if (requirementsBlob is not null)
            SHA256.HashData(requirementsBlob).CopyTo(newCodeDir.AsSpan(newHashOffset - 2 * 32, 32));
        infoPlistSha256.CopyTo(newCodeDir.AsSpan(newHashOffset - 1 * 32, 32));

        int totalBlobs = 1 + otherBlobs.Count;
        int superHeaderLen = 12 + totalBlobs * 8;
        int newSuperLen = superHeaderLen + newCodeDir.Length + otherBlobs.Sum(static b => b.Data.Length);

        byte[] output = new byte[codeLimit + newSuperLen];
        macho.AsSpan(0, codeLimit).CopyTo(output);

        // 先写回更新后的 __LINKEDIT 与 LC_CODE_SIGNATURE 长度，再对 0..codeLimit 计算所有代码页哈希！
        ulong newLinkeditFileSize = ((ulong)codeLimit - linkeditFileOff) + (ulong)newSuperLen;
        ulong vmAlign = (ulong)Math.Max(pageSize, 0x4000);
        ulong newLinkeditVmSize = (newLinkeditFileSize + vmAlign - 1UL) & ~(vmAlign - 1UL);
        ulong oldLinkeditVmSize = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(linkeditCmdPos + 32, 8));
        if (newLinkeditVmSize < oldLinkeditVmSize)
            newLinkeditVmSize = oldLinkeditVmSize;

        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(linkeditCmdPos + 32, 8), newLinkeditVmSize);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(linkeditCmdPos + 48, 8), newLinkeditFileSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(sigCmdPos + 12, 4), (uint)newSuperLen);

        for (int slot = 0; slot < nCodeSlots; slot++)
        {
            int pageStart = slot * pageSize;
            int pageLen = Math.Min(pageSize, codeLimit - pageStart);
            SHA256.HashData(output.AsSpan(pageStart, pageLen), newCodeDir.AsSpan(newHashOffset + slot * 32, 32));
        }

        Span<byte> superOut = output.AsSpan(codeLimit, newSuperLen);
        BinaryPrimitives.WriteUInt32BigEndian(superOut[..4], CsMagicEmbeddedSignature);
        BinaryPrimitives.WriteUInt32BigEndian(superOut.Slice(4, 4), (uint)newSuperLen);
        BinaryPrimitives.WriteUInt32BigEndian(superOut.Slice(8, 4), (uint)totalBlobs);

        int blobCursor = superHeaderLen;
        BinaryPrimitives.WriteUInt32BigEndian(superOut.Slice(12, 4), CsSlotCodeDirectory);
        BinaryPrimitives.WriteUInt32BigEndian(superOut.Slice(16, 4), (uint)blobCursor);
        newCodeDir.CopyTo(superOut.Slice(blobCursor, newCodeDir.Length));
        blobCursor += newCodeDir.Length;

        for (int i = 0; i < otherBlobs.Count; i++)
        {
            var (bType, bData) = otherBlobs[i];
            BinaryPrimitives.WriteUInt32BigEndian(superOut.Slice(12 + (i + 1) * 8, 4), bType);
            BinaryPrimitives.WriteUInt32BigEndian(superOut.Slice(16 + (i + 1) * 8, 4), (uint)blobCursor);
            bData.CopyTo(superOut.Slice(blobCursor, bData.Length));
            blobCursor += bData.Length;
        }

        return output;
    }

    public static void VerifyAppBundle(string appBundleDirectory, string expectedIdentifier = "org.chisflash.water.desktop", string mainExecutableName = "ChisFlash.Desktop")
    {
        string contentsDir = Path.Combine(appBundleDirectory, "Contents");
        string infoPath = Path.Combine(contentsDir, "Info.plist");
        string codeResPath = Path.Combine(contentsDir, "_CodeSignature", "CodeResources");
        string exePath = Path.Combine(contentsDir, "MacOS", mainExecutableName);

        if (!File.Exists(infoPath)) throw new InvalidDataException("Missing Info.plist.");
        if (!File.Exists(codeResPath)) throw new InvalidDataException("Missing _CodeSignature/CodeResources.");
        if (!File.Exists(exePath)) throw new InvalidDataException("Missing main executable.");

        foreach (string macOsFile in Directory.EnumerateFiles(Path.Combine(contentsDir, "MacOS"), "*", SearchOption.AllDirectories))
        {
            if (!string.Equals(Path.GetFullPath(macOsFile), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Non-executable data file found inside Contents/MacOS (violates TN2206): {macOsFile}");
        }

        string expectedXml = BuildCodeResourcesXml(contentsDir, mainExecutableName);
        string actualXml = File.ReadAllText(codeResPath, Encoding.UTF8);
        if (!string.Equals(expectedXml, actualXml, StringComparison.Ordinal))
            throw new InvalidDataException("CodeResources manifest does not match actual Contents/Resources files.");

        byte[] infoHash = SHA256.HashData(File.ReadAllBytes(infoPath));
        byte[] resHash = SHA256.HashData(File.ReadAllBytes(codeResPath));
        byte[] macho = File.ReadAllBytes(exePath);

        uint ncmds = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(16, 4));
        uint sigOff = 0, sigSize = 0;
        ulong linkOff = 0, linkSize = 0;
        int pos = 32;
        for (uint i = 0; i < ncmds; i++)
        {
            uint cmd = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos, 4));
            uint cmdSize = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos + 4, 4));
            if (cmd == LcSegment64 && Encoding.ASCII.GetString(macho.AsSpan(pos + 8, 16)).TrimEnd('\0') == "__LINKEDIT")
            {
                linkOff = BinaryPrimitives.ReadUInt64LittleEndian(macho.AsSpan(pos + 40, 8));
                linkSize = BinaryPrimitives.ReadUInt64LittleEndian(macho.AsSpan(pos + 48, 8));
            }
            else if (cmd == LcCodeSignature)
            {
                sigOff = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos + 8, 4));
                sigSize = BinaryPrimitives.ReadUInt32LittleEndian(macho.AsSpan(pos + 12, 4));
            }
            pos += (int)cmdSize;
        }

        if (sigOff == 0 || sigOff + sigSize != (uint)macho.Length || linkOff + linkSize != (ulong)macho.Length)
            throw new InvalidDataException("Mach-O __LINKEDIT / LC_CODE_SIGNATURE bounds mismatch.");

        ReadOnlySpan<byte> super = macho.AsSpan((int)sigOff, (int)sigSize);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(super.Slice(8, 4));
        ReadOnlySpan<byte> cd = default;
        ReadOnlySpan<byte> req = default;
        for (int i = 0; i < count; i++)
        {
            uint t = BinaryPrimitives.ReadUInt32BigEndian(super.Slice(12 + i * 8, 4));
            uint o = BinaryPrimitives.ReadUInt32BigEndian(super.Slice(16 + i * 8, 4));
            uint l = BinaryPrimitives.ReadUInt32BigEndian(super.Slice((int)o + 4, 4));
            if (t == CsSlotCodeDirectory) cd = super.Slice((int)o, (int)l);
            else if (t == CsSlotRequirements) req = super.Slice((int)o, (int)l);
        }

        uint hashOff = BinaryPrimitives.ReadUInt32BigEndian(cd.Slice(16, 4));
        uint identOff = BinaryPrimitives.ReadUInt32BigEndian(cd.Slice(20, 4));
        uint nSpec = BinaryPrimitives.ReadUInt32BigEndian(cd.Slice(24, 4));
        uint nCode = BinaryPrimitives.ReadUInt32BigEndian(cd.Slice(28, 4));
        uint codeLimit = BinaryPrimitives.ReadUInt32BigEndian(cd.Slice(32, 4));
        int pageSize = 1 << cd[39];

        int nul = cd[(int)identOff..].IndexOf((byte)0);
        string ident = Encoding.UTF8.GetString(cd.Slice((int)identOff, nul));
        if (!string.Equals(ident, expectedIdentifier, StringComparison.Ordinal))
            throw new InvalidDataException($"Identifier mismatch: '{ident}' != '{expectedIdentifier}'.");
        if (nSpec < 3)
            throw new InvalidDataException($"Expected nSpecialSlots >= 3, got {nSpec}.");
        if (!cd.Slice((int)hashOff - 32, 32).SequenceEqual(infoHash))
            throw new InvalidDataException("SpecialSlot[-1] (Info.plist) SHA-256 mismatch.");
        if (req.Length > 0 && !cd.Slice((int)hashOff - 64, 32).SequenceEqual(SHA256.HashData(req)))
            throw new InvalidDataException("SpecialSlot[-2] (Requirements) SHA-256 mismatch.");
        if (!cd.Slice((int)hashOff - 96, 32).SequenceEqual(resHash))
            throw new InvalidDataException("SpecialSlot[-3] (CodeResources) SHA-256 mismatch.");

        Span<byte> pageDigest = stackalloc byte[32];
        for (int s = 0; s < nCode; s++)
        {
            int pStart = s * pageSize;
            int pLen = Math.Min(pageSize, (int)codeLimit - pStart);
            SHA256.HashData(macho.AsSpan(pStart, pLen), pageDigest);
            if (!cd.Slice((int)hashOff + s * 32, 32).SequenceEqual(pageDigest))
                throw new InvalidDataException($"Code page {s} SHA-256 mismatch.");
        }
    }
}
