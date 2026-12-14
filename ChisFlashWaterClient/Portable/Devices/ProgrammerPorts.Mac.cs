using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ChisFlashWaterClient.Programmers;

namespace ChisFlashWaterClient;

public static partial class ProgrammerPorts
{
    private static IEnumerable<ProgrammerPort> EnumerateMac(string[] names)
    {
        var identified = new Dictionary<string, ProgrammerPort>(StringComparer.Ordinal);
        try
        {
            using var process = Process.Start(new ProcessStartInfo("/usr/sbin/ioreg", "-a -r -c IOUSBHostDevice")
            {
                UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
            });
            if (process is not null)
            {
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(5000)) process.Kill();
                else if (process.ExitCode == 0) identified = ReadMacUsbTree(output.GetAwaiter().GetResult());
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or XmlException or UnauthorizedAccessException)
        {
            // 系统工具不可用时仍提供手动串口选择。
        }
        // macOS 同一设备通常有 cu 和 tty 两个节点，主动打开时优先使用 cu。
        var available = names.ToHashSet(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (name.StartsWith("/dev/tty.", StringComparison.Ordinal) && available.Contains("/dev/cu." + name[9..])) continue;
            yield return identified.TryGetValue(name, out var port) ? port : new(name, "", "", name);
        }
    }

    internal static Dictionary<string, ProgrammerPort> ReadMacUsbTree(string xml)
    {
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        var plist = XDocument.Load(reader);
        var result = new Dictionary<string, ProgrammerPort>(StringComparer.Ordinal);
        foreach (var root in plist.Root?.Element("array")?.Elements("dict") ?? [])
            Visit(root, null, "", null);
        return result;

        void Visit(XElement node, string? device, string product, int? number)
        {
            var fields = node.Elements("key").ToDictionary(k => k.Value, k => k.ElementsAfterSelf().FirstOrDefault());
            string? Value(string key) => fields.GetValueOrDefault(key)?.Value;
            int? Integer(string key) => int.TryParse(Value(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
            if (Value("IOObjectClass") == "IOUSBHostDevice" || Value("USB Product Name") is not null || device is null)
            {
                if (Integer("idVendor") is int vid && Integer("idProduct") is int pid)
                {
                    device = $@"USB\VID_{vid:X4}&PID_{pid:X4}";
                    product = Value("USB Product Name") ?? Value("IORegistryEntryName") ?? "";
                    number = null;
                }
            }
            number = Integer("bInterfaceNumber") ?? number;
            if (device is not null && Value("IOCalloutDevice") is string callout)
            {
                string id = device + (number is null ? "" : $"&MI_{number:X2}") + "\\" + callout;
                var module = ProgrammerModules.Resolve(id, product);
                result[callout] = new(callout, id, product, callout) { Module = module };
                if (Value("IODialinDevice") is string dialin)
                    result[dialin] = new(dialin, id, product, dialin) { Module = module };
            }
            foreach (var child in fields.GetValueOrDefault("IORegistryEntryChildren")?.Elements("dict") ?? [])
                Visit(child, device, product, number);
        }
    }
}
