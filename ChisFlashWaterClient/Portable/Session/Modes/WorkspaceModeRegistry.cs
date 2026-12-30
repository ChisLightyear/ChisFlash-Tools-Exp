namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private WorkspaceModeRegistry? workspaceModes;

    internal WorkspaceModeRegistry WorkspaceModes => workspaceModes ??= new WorkspaceModeRegistry(this);

    internal IWorkspaceMode ActiveWorkspace => WorkspaceModes.Resolve();

    // 沿用已有会话优先级。未选 GB 卡型仍可浏览工作区，但没有烧录策略。
    internal BurnPolicy? ActiveBurnPolicy
    {
        get
        {
            var policies = BurnPolicyCatalog.Current;
            if (IsFlashGbxSession) return policies.ForSession(BurnEngine.FlashGbx);
            bool superChis = IsSuperChisSession;
            if (!superChis && IsMtpSession) return policies.ForSession(BurnEngine.Mtp);
            var mode = superChis ? BurnProfileMode.SuperChis : Profile;
            if (mode == BurnProfileMode.GbcUnselected) return null;
            var card = FindCartridge(mode) ?? throw new InvalidDataException($"Unknown cartridge: {mode}");
            return policies.ForCard(card);
        }
    }

    internal sealed class WorkspaceModeRegistry
    {
        private readonly Form1 s;

        internal FlashGbxWorkspaceMode FlashGbx { get; }
        internal SuperChisWorkspaceMode SuperChis { get; }
        internal MtpWorkspaceMode Mtp { get; }
        internal MixWorkspaceMode Mix { get; }
        internal Mbc5FixedWorkspaceMode Mbc5Fixed { get; }
        internal GbcRtcSingleWorkspaceMode GbcRtcSingle { get; }
        internal VfhramWorkspaceMode Vfhram { get; }
        internal ChdrWorkspaceMode Chdr { get; }
        internal GbcFreeWorkspaceMode GbcFree { get; }
        internal GbaSingleWorkspaceMode GbaSingle { get; }
        internal GbaMulticartWorkspaceMode GbaMulticart { get; }

        internal IReadOnlyList<IWorkspaceMode> All { get; }

        internal WorkspaceModeRegistry(Form1 session)
        {
            s = session;
            FlashGbx = new FlashGbxWorkspaceMode(session);
            SuperChis = new SuperChisWorkspaceMode(session);
            Mtp = new MtpWorkspaceMode(session);
            Mix = new MixWorkspaceMode(session);
            Mbc5Fixed = new Mbc5FixedWorkspaceMode(session);
            GbcRtcSingle = new GbcRtcSingleWorkspaceMode(session);
            Vfhram = new VfhramWorkspaceMode(session);
            Chdr = new ChdrWorkspaceMode(session);
            GbcFree = new GbcFreeWorkspaceMode(session);
            GbaSingle = new GbaSingleWorkspaceMode(session);
            GbaMulticart = new GbaMulticartWorkspaceMode(session);
            All =
            [
                FlashGbx,
                SuperChis,
                Mtp,
                Mix,
                Mbc5Fixed,
                GbcRtcSingle,
                Vfhram,
                Chdr,
                GbcFree,
                GbaSingle,
                GbaMulticart,
            ];
        }

        internal IWorkspaceMode Resolve() => s.ActiveBurnPolicy?.Engine switch
        {
            BurnEngine.FlashGbx => FlashGbx,
            BurnEngine.SuperChis => SuperChis,
            BurnEngine.Mtp => Mtp,
            BurnEngine.Mix => Mix,
            BurnEngine.GbcFixed => Mbc5Fixed,
            BurnEngine.GbcRtc => GbcRtcSingle,
            BurnEngine.Vfhram => Vfhram,
            BurnEngine.GbcFree or null => GbcFree,
            BurnEngine.ReadOnly when s.IsGb => GbcFree,
            BurnEngine.ReadOnly or BurnEngine.GbaSingle or BurnEngine.LegacyGba => GbaSingle,
            BurnEngine.Chdr => Chdr,
            BurnEngine.GbaMulticart => GbaMulticart,
            _ => throw new InvalidOperationException("Unsupported burn engine."),
        };

        internal IWorkspaceMode Get(WorkspaceModeKind kind) =>
            All.FirstOrDefault(mode => mode.Kind == kind) ?? throw new ArgumentOutOfRangeException(nameof(kind));
    }
}
