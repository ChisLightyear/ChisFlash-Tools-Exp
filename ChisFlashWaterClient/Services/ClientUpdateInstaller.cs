using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;

namespace ChisFlashWaterClient.Services;

internal static class ClientUpdateInstaller
{
    private const string Prefix = ".chisflash-update-";
    private const string Payload = "client.new";
    private const string Apply = "--apply-client-update";
    private const string Cleanup = "--finish-client-update";

    internal static async Task<string> PrepareAsync(string executable, Func<Stream, CancellationToken, Task> download,
        CancellationToken token)
    {
        // 与目标位于同一卷，退出旧进程后可用一次移动替换 EXE。
        string stage = Path.Combine(Path.GetDirectoryName(executable)!, Prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            await using (var zip = new FileStream(Path.Combine(stage, "package.zip"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
            {
                await download(zip, token).ConfigureAwait(false);
                zip.Position = 0;
                using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
                var entry = archive.GetEntry("ChisFlashWaterClient.exe");
                if (entry is null || entry.Length == 0)
                    throw new InvalidDataException(LocalizedText.T("updates", "missing_exe", "The update package does not contain the client executable."));
                await using var output = new FileStream(Path.Combine(stage, Payload), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using var content = entry.Open();
                await content.CopyToAsync(output, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Copy(executable, Path.Combine(stage, Path.GetFileName(executable)));
            return stage;
        }
        catch
        {
            RemoveStage(stage, Path.GetFileName(executable));
            throw;
        }
    }

    internal static void StartInstaller(string executable, string stage)
    {
        Start(Path.Combine(stage, Path.GetFileName(executable)), Apply, Environment.ProcessId.ToString());
    }

    internal static void RemoveStage(string stage, string executableName)
    {
        File.Delete(Path.Combine(stage, Payload));
        File.Delete(Path.Combine(stage, executableName));
        Directory.Delete(stage);
    }

    internal static bool HandleStartup(string[] args)
    {
        string executable = Environment.ProcessPath!;
        string directory = Path.GetDirectoryName(executable)!;
        string name = Path.GetFileName(executable);
        if (args is [Cleanup, var stageId, var helper] && Guid.TryParseExact(stageId, "N", out var id) &&
            int.TryParse(helper, out int helperPid))
        {
            string stage = Path.Combine(directory, Prefix + id.ToString("N"));
            if (Directory.Exists(stage))
            {
                WaitForExit(helperPid, Path.Combine(stage, name));
                RemoveStage(stage, name);
            }
            return false;
        }
        if (args is not [Apply, var parent] || !int.TryParse(parent, out int parentPid)) return false;
        string folder = Path.GetFileName(directory);
        if (!folder.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(folder[Prefix.Length..], "N", out var stageGuid))
            throw new InvalidOperationException("Invalid client update directory.");

        string target = Path.Combine(Path.GetDirectoryName(directory)!, name);
        WaitForExit(parentPid, target);
        try
        {
            File.Move(Path.Combine(directory, Payload), target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(LocalizedText.Tf("updates", "replace_failed", "Could not replace the client executable.\n{0}", ex.Message),
                LocalizedText.T("updates", "title", "Client Updates"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        Start(target, Cleanup, stageGuid.ToString("N"), Environment.ProcessId.ToString());
        return true;
    }

    private static void WaitForExit(int pid, string expectedPath)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (string.Equals(process.MainModule?.FileName, expectedPath, StringComparison.OrdinalIgnoreCase))
                process.WaitForExit();
        }
        catch (ArgumentException) { } // 进程已经退出。
        catch (InvalidOperationException) { }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 299) { } // 进程正在退出，模块已卸载。
    }

    private static void Start(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info);
    }
}
