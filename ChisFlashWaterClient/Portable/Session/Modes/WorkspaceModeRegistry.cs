namespace ChisFlashWaterClient;

internal sealed partial class Form1
{
    private WorkspaceModeRegistry? workspaceModes;

    internal WorkspaceModeRegistry WorkspaceModes => workspaceModes ??= new WorkspaceModeRegistry(this);

    internal IWorkspaceMode ActiveWorkspace => WorkspaceModes.Resolve();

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

        internal IWorkspaceMode Resolve()
        {
            if (s.IsFlashGbxSession) return FlashGbx;
            if (s.IsSuperChisSession) return SuperChis;
            if (s.IsMtpSession) return Mtp;
            if (s.IsMix) return Mix;
            if (s.IsFixed) return Mbc5Fixed;
            if (s.IsRtc) return GbcRtcSingle;
            if (s.IsGb && s.Profile == BurnProfileMode.Vfhram) return Vfhram;
            if (s.IsGb) return GbcFree;
            if (s.Profile == BurnProfileMode.WaterLinkChdr) return Chdr;
            if (s.IsSingle) return GbaSingle;
            return GbaMulticart;
        }

        internal IWorkspaceMode Get(WorkspaceModeKind kind) =>
            All.FirstOrDefault(mode => mode.Kind == kind) ?? throw new ArgumentOutOfRangeException(nameof(kind));
    }
}
