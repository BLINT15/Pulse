using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Pulse.Sensors.Interop;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct HIDP_CAPS
{
    public ushort Usage;
    public ushort UsagePage;
    public ushort InputReportByteLength;
    public ushort OutputReportByteLength;
    public ushort FeatureReportByteLength;
    public fixed ushort Reserved[17];
    public ushort NumberLinkCollectionNodes;
    public ushort NumberInputButtonCaps;
    public ushort NumberInputValueCaps;
    public ushort NumberInputDataIndices;
    public ushort NumberOutputButtonCaps;
    public ushort NumberOutputValueCaps;
    public ushort NumberOutputDataIndices;
    public ushort NumberFeatureButtonCaps;
    public ushort NumberFeatureValueCaps;
    public ushort NumberFeatureDataIndices;
}

/// <summary>HID class driver, configuration manager and overlapped file I/O.</summary>
internal static unsafe partial class HidNative
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ_WRITE = 3;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    public const int ERROR_IO_PENDING = 997;
    public const int HIDP_STATUS_SUCCESS = 0x00110000;
    public const int CR_SUCCESS = 0;

    /// <summary>HID_OUT_CTL_CODE(104): an input report on request (a GET_REPORT control transfer).</summary>
    public const uint IOCTL_HID_GET_INPUT_REPORT = 0x000B01A2;

    /// <summary>GUID_DEVINTERFACE_HID.</summary>
    public static readonly Guid HidInterface = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string fileName, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(SafeFileHandle file, byte* buffer, int length, int* read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WriteFile(SafeFileHandle file, byte* buffer, int length, int* written, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetOverlappedResult(SafeFileHandle file, NativeOverlapped* overlapped, out int transferred, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CancelIoEx(SafeFileHandle file, NativeOverlapped* overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle device, uint code, byte* input, int inputLength, byte* output, int outputLength, int* returned, NativeOverlapped* overlapped);

    [LibraryImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetPreparsedData(SafeFileHandle device, out nint preparsed);

    [LibraryImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_FreePreparsedData(nint preparsed);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetCaps(nint preparsed, HIDP_CAPS* caps);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    public static partial int CM_Get_Device_Interface_List_Size(out int length, Guid* interfaceClass, char* deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW")]
    public static partial int CM_Get_Device_Interface_List(Guid* interfaceClass, char* deviceId, char* buffer, int length, uint flags);

    /// <summary>The paths of the present devices with the given interface class.</summary>
    public static List<string> InterfacePaths(Guid interfaceClass)
    {
        // The list can grow between the two calls (a device arrives): try again with the new size.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_Interface_List_Size(out int length, &interfaceClass, null, 0) != CR_SUCCESS || length <= 1) return [];
            var buffer = new char[length];
            fixed (char* p = buffer)
            {
                if (CM_Get_Device_Interface_List(&interfaceClass, null, p, length, 0) != CR_SUCCESS) continue;
            }
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return [];
    }

    /// <summary>The product id in a device path ("...&amp;PID_4B19&amp;..."), or -1.</summary>
    public static int ProductId(string path)
    {
        int i = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
        if (i < 0 || i + 8 > path.Length) return -1;
        return int.TryParse(path.AsSpan(i + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out int id) ? id : -1;
    }

    /// <summary>Usage page, usage and report lengths of an open HID collection.</summary>
    public static HIDP_CAPS? Caps(SafeFileHandle device)
    {
        if (!HidD_GetPreparsedData(device, out nint preparsed)) return null;
        try
        {
            HIDP_CAPS caps;
            return HidP_GetCaps(preparsed, &caps) == HIDP_STATUS_SUCCESS ? caps : null;
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }
}
