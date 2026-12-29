using System.Runtime.InteropServices;

namespace ChisFlash.Preview.Libretro;

internal static class LibretroAbi
{
    public const uint RetroApiVersion = 1;

    public const uint RetroDeviceJoypad = 1;
    public const uint RetroDeviceIdJoypadMask = 256;

    public const uint RetroDeviceIdJoypadB = 0;
    public const uint RetroDeviceIdJoypadY = 1;
    public const uint RetroDeviceIdJoypadSelect = 2;
    public const uint RetroDeviceIdJoypadStart = 3;
    public const uint RetroDeviceIdJoypadUp = 4;
    public const uint RetroDeviceIdJoypadDown = 5;
    public const uint RetroDeviceIdJoypadLeft = 6;
    public const uint RetroDeviceIdJoypadRight = 7;
    public const uint RetroDeviceIdJoypadA = 8;
    public const uint RetroDeviceIdJoypadX = 9;
    public const uint RetroDeviceIdJoypadL = 10;
    public const uint RetroDeviceIdJoypadR = 11;

    public const uint RetroEnvironmentExperimental = 0x10000;
    public const uint RetroEnvironmentSetRotation = 1;
    public const uint RetroEnvironmentGetCanDupe = 3;
    public const uint RetroEnvironmentSetMessage = 6;
    public const uint RetroEnvironmentShutdown = 7;
    public const uint RetroEnvironmentSetPerformanceLevel = 8;
    public const uint RetroEnvironmentGetSystemDirectory = 9;
    public const uint RetroEnvironmentSetPixelFormat = 10;
    public const uint RetroEnvironmentSetInputDescriptors = 11;
    public const uint RetroEnvironmentSetKeyboardCallback = 12;
    public const uint RetroEnvironmentSetHwRender = 14;
    public const uint RetroEnvironmentGetVariable = 15;
    public const uint RetroEnvironmentSetVariables = 16;
    public const uint RetroEnvironmentGetVariableUpdate = 17;
    public const uint RetroEnvironmentSetSupportNoGame = 18;
    public const uint RetroEnvironmentGetLibretroPath = 19;
    public const uint RetroEnvironmentSetFrameTimeCallback = 21;
    public const uint RetroEnvironmentGetLogInterface = 27;
    public const uint RetroEnvironmentGetCoreAssetsDirectory = 30;
    public const uint RetroEnvironmentGetSaveDirectory = 31;
    public const uint RetroEnvironmentSetSystemAvInfo = 32;
    public const uint RetroEnvironmentSetControllerInfo = 35;
    public const uint RetroEnvironmentSetMemoryMaps = 36 | RetroEnvironmentExperimental;
    public const uint RetroEnvironmentSetGeometry = 37;
    public const uint RetroEnvironmentGetLanguage = 39;
    public const uint RetroEnvironmentSetSerializationQuirks = 44;
    public const uint RetroEnvironmentGetVfsInterface = 45 | RetroEnvironmentExperimental;
    public const uint RetroEnvironmentGetAudioVideoEnable = 47 | RetroEnvironmentExperimental;
    public const uint RetroEnvironmentGetInputBitmasks = 51 | RetroEnvironmentExperimental;
    public const uint RetroEnvironmentGetCoreOptionsVersion = 52;
    public const uint RetroEnvironmentSetCoreOptions = 53;
    public const uint RetroEnvironmentSetCoreOptionsDisplay = 55;
    public const uint RetroEnvironmentGetCoreOptionsUpdateDisplayCallback = 56;
    public const uint RetroEnvironmentSetCoreOptionsV2 = 67;
    public const uint RetroEnvironmentSetAudioBufferStatusCallback = 62;
    public const uint RetroEnvironmentSetMinimumAudioLatency = 63;

    public const uint RetroLanguageEnglish = 0;

    // 全部结构体使用 Sequential 自然对齐，严禁 Pack=1，以匹配 64 位 libretro.h ABI。
    [StructLayout(LayoutKind.Sequential)]
    internal struct RetroSystemInfo
    {
        public nint LibraryName;
        public nint LibraryVersion;
        public nint ValidExtensions;
        public byte NeedFullpath;
        public byte BlockExtract;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RetroGameInfo
    {
        public nint Path;
        public nint Data;
        public nuint Size;
        public nint Meta;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RetroGameGeometry
    {
        public uint BaseWidth;
        public uint BaseHeight;
        public uint MaxWidth;
        public uint MaxHeight;
        public float AspectRatio;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RetroSystemTiming
    {
        public double Fps;
        public double SampleRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RetroSystemAvInfo
    {
        public RetroGameGeometry Geometry;
        public RetroSystemTiming Timing;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RetroVariable
    {
        public nint Key;
        public nint Value;
    }
}
