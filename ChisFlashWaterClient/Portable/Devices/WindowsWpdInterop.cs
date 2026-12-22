using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ChisFlashWaterClient;

internal sealed partial class WindowsWpdMtpClient
{
    // 对应 Windows SDK 的 PortableDeviceApi.h 和 PortableDeviceTypes.h。
    // 未调用的方法仍需占据原来的虚表槽位，仅声明到最后一个使用的方法。
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct Key(string guid, uint id)
    {
        public readonly Guid Format = new(guid);
        public readonly uint Id = id;
    }

    // PROPVARIANT 的联合体在 32/64 位下分别占 8/16 字节。
    [StructLayout(LayoutKind.Sequential)]
    private struct Variant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public IntPtr Pointer, Padding;
    }

    [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager
    {
        void GetDevices([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[]? ids, ref uint count);
        void RefreshDeviceList();
        [PreserveSig] int FriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buffer, ref uint chars);
        [PreserveSig] int Description([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buffer, ref uint chars);
        [PreserveSig] int Manufacturer([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buffer, ref uint chars);
    }

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, IValues options);
        void SendCommand();
        void Content(out IContent content);
        void Capabilities();
        void Cancel();
        void Close();
    }

    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, IntPtr filter, out IIds items);
        void Properties(out IProperties properties);
        void Transfer(out IResources resources);
        void CreateObjectWithPropertiesOnly();
        void CreateObjectWithPropertiesAndData(IValues values, out IStream stream, out uint optimal, IntPtr cookie);
        [PreserveSig] int Delete(uint flags, IVariants ids, out IVariants results);
    }

    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IIds
    {
        [PreserveSig] int Next(uint count, out IntPtr id, out uint fetched);
    }

    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProperties
    {
        void GetSupportedProperties();
        void GetPropertyAttributes();
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr keys, out IValues values);
        void SetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IValues values, out IValues results);
    }

    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IResources
    {
        void GetSupportedResources();
        void GetResourceAttributes();
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, uint mode, out uint optimal, out IStream stream);
    }

    [ComImport, Guid("88e04db3-1012-4d64-9996-f703a950d3f4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataStream
    {
        void Read(); void Write(); void Seek(); void SetSize(); void CopyTo();
        void Commit(); void Revert(); void LockRegion(); void UnlockRegion(); void Stat(); void Clone();
        void GetObjectID([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void Cancel();
    }

    [ComImport, Guid("89b2e422-4f1b-4316-bcef-a44afea83eb3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVariants
    {
        void GetCount();
        void GetAt();
        void Add(in Variant item);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IValues
    {
        void GetCount(); void GetAt(); void SetValue(); void GetValue();
        void SetString(in Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetString(in Key key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
        void SetUInt(in Key key, uint value);
        void GetUInt(); void SetInt(); void GetInt();
        void SetULong(in Key key, ulong value);
        [PreserveSig] int GetULong(in Key key, out ulong value);
        void SetLong(); void GetLong(); void SetFloat(); void GetFloat(); void SetError();
        void GetError(in Key key, out int error);
        void SetKey(); void GetKey(); void SetBool(); void GetBool(); void SetUnknown(); void GetUnknown();
        void SetGuid(in Key key, in Guid value);
        [PreserveSig] int GetGuid(in Key key, out Guid value);
    }
}
