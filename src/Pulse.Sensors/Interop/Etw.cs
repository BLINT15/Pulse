using System.Runtime.InteropServices;

namespace Pulse.Sensors.Interop;

/// <summary>
/// The few ETW calls a real-time trace session needs. Structures are filled by offset (x64 layouts,
/// checked against the Windows SDK headers): EVENT_TRACE_PROPERTIES 120 bytes, ENABLE_TRACE_PARAMETERS
/// 48, EVENT_TRACE_LOGFILEW 448, EVENT_RECORD 112.
/// </summary>
internal static unsafe partial class Etw
{
    public const int ERROR_SUCCESS = 0;
    public const int ERROR_ALREADY_EXISTS = 183;
    public const int ERROR_WMI_INSTANCE_NOT_FOUND = 4201;
    public const int ERROR_ACCESS_DENIED = 5;

    public const uint EVENT_TRACE_REAL_TIME_MODE = 0x100;
    public const uint WNODE_FLAG_TRACED_GUID = 0x20000;
    public const uint EVENT_TRACE_CONTROL_STOP = 1;
    public const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
    public const uint EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0 = 0x10;
    public const uint EVENT_FILTER_TYPE_EVENT_ID = 0x80000200;
    public const uint PROCESS_TRACE_MODE_REAL_TIME = 0x100;
    public const uint PROCESS_TRACE_MODE_RAW_TIMESTAMP = 0x1000;
    public const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
    public const byte TRACE_LEVEL_VERBOSE = 5;
    public static readonly ulong INVALID_PROCESSTRACE_HANDLE = ulong.MaxValue;

    public const int PropertiesSize = 120;
    public const int LogFileSize = 448;

    // EVENT_RECORD / EVENT_HEADER offsets.
    public const int RecordProcessId = 12;
    public const int RecordTimeStamp = 16;
    public const int RecordProviderId = 24;
    public const int RecordEventId = 40;
    public const int RecordUserContext = 104;

    /// <summary>EVENT_TRACE_PROPERTIES followed by room for the session name; zeroed. Free with <see cref="NativeMemory.Free"/>.</summary>
    public static byte* NewProperties(string sessionName, out uint size)
    {
        size = (uint)(PropertiesSize + (sessionName.Length + 1) * 2);
        var p = (byte*)NativeMemory.AllocZeroed(size);
        *(uint*)(p + 0) = size;                       // Wnode.BufferSize
        *(uint*)(p + 40) = 1;                         // Wnode.ClientContext: QueryPerformanceCounter time stamps
        *(uint*)(p + 44) = WNODE_FLAG_TRACED_GUID;    // Wnode.Flags
        *(uint*)(p + 116) = PropertiesSize;           // LoggerNameOffset
        return p;
    }

    public static void SetBuffers(byte* properties, uint bufferKb, uint min, uint max, uint flushSeconds)
    {
        *(uint*)(properties + 48) = bufferKb;          // BufferSize (KB)
        *(uint*)(properties + 52) = min;               // MinimumBuffers
        *(uint*)(properties + 56) = max;               // MaximumBuffers
        *(uint*)(properties + 64) = EVENT_TRACE_REAL_TIME_MODE; // LogFileMode
        *(uint*)(properties + 68) = flushSeconds;      // FlushTimer
    }

    public static uint EventsLost(byte* properties) => *(uint*)(properties + 88);

    /// <summary>Enables one provider for the session, delivering only the given event ids.</summary>
    public static int EnableProvider(ulong session, Guid provider, ulong matchAny, ushort[] eventIds)
    {
        int filterSize = 4 + 2 * eventIds.Length;
        byte* filter = stackalloc byte[filterSize];
        filter[0] = 1;                                 // FilterIn
        filter[1] = 0;
        *(ushort*)(filter + 2) = (ushort)eventIds.Length;
        for (int i = 0; i < eventIds.Length; i++) *(ushort*)(filter + 4 + 2 * i) = eventIds[i];

        // EVENT_FILTER_DESCRIPTOR { ULONGLONG Ptr; ULONG Size; ULONG Type; }
        byte* descriptor = stackalloc byte[16];
        *(ulong*)descriptor = (ulong)filter;
        *(uint*)(descriptor + 8) = (uint)filterSize;
        *(uint*)(descriptor + 12) = EVENT_FILTER_TYPE_EVENT_ID;

        // ENABLE_TRACE_PARAMETERS
        byte* parameters = stackalloc byte[48];
        new Span<byte>(parameters, 48).Clear();
        *(uint*)(parameters + 0) = 2;                 // ENABLE_TRACE_PARAMETERS_VERSION_2
        *(uint*)(parameters + 4) = EVENT_ENABLE_PROPERTY_IGNORE_KEYWORD_0;
        *(ulong*)(parameters + 32) = (ulong)descriptor;
        *(uint*)(parameters + 40) = 1;                // FilterDescCount

        return EnableTraceEx2(session, &provider, EVENT_CONTROL_CODE_ENABLE_PROVIDER, TRACE_LEVEL_VERBOSE, matchAny, 0, 0, parameters);
    }

    /// <summary>EVENT_TRACE_LOGFILEW for a real-time consumer with an EVENT_RECORD callback; zeroed. Free with <see cref="NativeMemory.Free"/>.</summary>
    public static byte* NewLogFile(char* sessionName, delegate* unmanaged<byte*, void> callback, nint context)
    {
        var p = (byte*)NativeMemory.AllocZeroed(LogFileSize);
        *(char**)(p + 8) = sessionName;               // LoggerName
        *(uint*)(p + 28) = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD | PROCESS_TRACE_MODE_RAW_TIMESTAMP;
        *(nint*)(p + 424) = (nint)callback;           // EventRecordCallback
        *(nint*)(p + 440) = context;                  // Context (arrives as EVENT_RECORD.UserContext)
        return p;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "StartTraceW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int StartTrace(out ulong session, string name, byte* properties);

    [LibraryImport("advapi32.dll", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int ControlTrace(ulong session, string? name, byte* properties, uint controlCode);

    [LibraryImport("advapi32.dll")]
    private static partial int EnableTraceEx2(ulong session, Guid* provider, uint controlCode, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, byte* parameters);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)]
    public static partial ulong OpenTrace(byte* logFile);

    [LibraryImport("advapi32.dll")]
    public static partial int ProcessTrace(ulong* handles, uint count, nint startTime, nint endTime);

    [LibraryImport("advapi32.dll")]
    public static partial int CloseTrace(ulong handle);
}
