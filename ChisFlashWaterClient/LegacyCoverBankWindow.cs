namespace ChisFlashWaterClient;

// 菜单区编辑可继承旧协议的 bank 0，其他设备操作仍按原流程选页。
internal sealed class LegacyCoverBankWindow
{
    internal sealed class Edit(LegacyCoverBankWindow window, WaterDeviceProtocol protocol, CancellationToken token) : IDisposable
    {
        internal CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(token);
        internal WaterCartScanResult? CompletedMenu { get; set; }

        public void Dispose()
        {
            WaterCartScanResult? completed = null;
            try { protocol.Dispose(); completed = CompletedMenu; }
            finally { window.Finish(protocol, completed); Cancellation.Dispose(); }
        }
    }

    private readonly object sync = new();
    private object? owner;
    private string? port;
    private object? deviceIdentity;
    private WaterCartScanResult? knownMenu;
    private CancellationTokenSource? activeCover;
    private bool canRemember;

    internal int Begin(object connection, string portName, object? device, WaterCartScanResult? editing,
        CancellationTokenSource? cancellation)
    {
        lock (sync)
        {
            bool knownZero = editing is not null && ReferenceEquals(editing, knownMenu) &&
                Equals(device, deviceIdentity) && string.Equals(portName, port, StringComparison.OrdinalIgnoreCase);
            activeCover?.Cancel();
            owner = connection;
            port = portName;
            deviceIdentity = device;
            knownMenu = null;
            activeCover = cancellation;
            canRemember = true;
            return knownZero ? 0 : -1;
        }
    }

    internal void Finish(object connection, WaterCartScanResult? menu)
    {
        lock (sync)
        {
            if (!ReferenceEquals(owner, connection)) return;
            // 两个分区出现同名菜单头时，重新打开串口后不能凭菜单外观区分窗口。
            knownMenu = canRemember && menu?.Games.FirstOrDefault(game => game.StartBucket == 0 && game.IsMenu) is { } head &&
                !menu.Games.Any(game => game.StartBucket != 0 && game.Title == head.Title) ? menu : null;
            activeCover = null;
            owner = null;
        }
    }

    internal void Invalidate(bool cancelActiveCover = true)
    {
        lock (sync)
        {
            if (cancelActiveCover) activeCover?.Cancel();
            knownMenu = null;
            canRemember = false;
        }
    }
}
