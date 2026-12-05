using System.Runtime.InteropServices;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Interop;

/// <summary>A UI Automation element's id and bounding rectangle (physical pixels), read in one batch.</summary>
internal readonly record struct UiaChild(string? AutomationId, RectPx Bounds);

/// <summary>
/// A minimal client of the COM UI Automation API (IUIAutomation), called through vtable slots.
/// It replaces System.Windows.Automation, whose managed client leaked 5-7 KB of native memory per
/// taskbar probe even with full garbage collections: with three taskbars probed every 2 seconds
/// that was ~27 MB an hour. This one holds no wrappers and leaves nothing to a finalizer: every
/// COM reference is released at once. Slot numbers count IUnknown's three methods and follow
/// UIAutomationClient.idl. For thread-pool (MTA) threads only.
/// </summary>
internal sealed unsafe partial class UiaElement : IDisposable
{
    private static readonly Guid ClsidCUIAutomation8 = new("E22AD333-B25F-460C-83D0-0581107395C9");
    private static readonly Guid ClsidCUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid IidIUIAutomation = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");

    private const int AutomationIdPropertyId = 30011;     // UIA_AutomationIdPropertyId
    private const int BoundingRectanglePropertyId = 30001; // UIA_BoundingRectanglePropertyId
    private const int TreeScopeChildren = 2;
    private const int TreeScopeDescendants = 4;
    private const ushort VT_BSTR = 8;

    // IUIAutomation
    private const int ElementFromHandleSlot = 6;
    private const int ControlViewConditionSlot = 18;
    private const int CreateCacheRequestSlot = 20;
    private const int CreatePropertyConditionSlot = 23;
    // IUIAutomationElement
    private const int FindFirstSlot = 5;
    private const int FindAllBuildCacheSlot = 8;
    private const int CachedAutomationIdSlot = 61;
    private const int CachedBoundingRectangleSlot = 75;
    // IUIAutomationElementArray
    private const int LengthSlot = 3;
    private const int GetElementSlot = 4;
    // IUIAutomationCacheRequest
    private const int AddPropertySlot = 3;

    private static readonly object Gate = new();
    private static nint _automation;
    private static nint _controlView;

    private nint _element;

    private UiaElement(nint element) => _element = element;

    /// <summary>The element of a window, e.g. the taskbar's XAML input site.</summary>
    public static UiaElement FromHandle(nint hwnd)
    {
        nint automation = Automation();
        nint element = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(automation, ElementFromHandleSlot))(automation, hwnd, &element));
        return new UiaElement(element);
    }

    /// <summary>
    /// The control-view children with their id and rectangle, fetched in one cross-process call.
    /// The first child whose id is <paramref name="keepId"/> is also handed back as an element.
    /// </summary>
    public List<UiaChild> Children(string? keepId, out UiaElement? kept)
    {
        kept = null;
        nint automation = Automation();
        nint cache = 0, array = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(automation, CreateCacheRequestSlot))(automation, &cache));
            var addProperty = (delegate* unmanaged[Stdcall]<nint, int, int>)Slot(cache, AddPropertySlot);
            Check(addProperty(cache, AutomationIdPropertyId));
            Check(addProperty(cache, BoundingRectanglePropertyId));
            Check(((delegate* unmanaged[Stdcall]<nint, int, nint, nint, nint*, int>)Slot(_element, FindAllBuildCacheSlot))(
                _element, TreeScopeChildren, _controlView, cache, &array));

            var children = new List<UiaChild>();
            if (array == 0) return children;
            var r = stackalloc int[4]; // RECT
            int length = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(array, LengthSlot))(array, &length));
            for (int i = 0; i < length; i++)
            {
                nint child = 0;
                Check(((delegate* unmanaged[Stdcall]<nint, int, nint*, int>)Slot(array, GetElementSlot))(array, i, &child));
                try
                {
                    string? id = CachedAutomationId(child);
                    if (((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(child, CachedBoundingRectangleSlot))(child, r) < 0)
                        r[0] = r[1] = r[2] = r[3] = 0;
                    children.Add(new UiaChild(id, new RectPx(r[0], r[1], r[2], r[3])));
                    if (kept is null && keepId is not null && id == keepId)
                    {
                        kept = new UiaElement(child);
                        child = 0; // now owned by kept
                    }
                }
                finally
                {
                    Release(child);
                }
            }
            return children;
        }
        catch
        {
            kept?.Dispose();
            kept = null;
            throw;
        }
        finally
        {
            Release(array);
            Release(cache);
        }
    }

    /// <summary>The first descendant with this AutomationId, or null.</summary>
    public UiaElement? FindDescendant(string automationId)
    {
        nint automation = Automation();
        nint condition = 0, found = 0;
        var value = new Variant { Vt = VT_BSTR, Value = Marshal.StringToBSTR(automationId) };
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, int, Variant, nint*, int>)Slot(automation, CreatePropertyConditionSlot))(
                automation, AutomationIdPropertyId, value, &condition));
            Check(((delegate* unmanaged[Stdcall]<nint, int, nint, nint*, int>)Slot(_element, FindFirstSlot))(
                _element, TreeScopeDescendants, condition, &found));
            return found == 0 ? null : new UiaElement(found);
        }
        finally
        {
            Release(condition);
            Marshal.FreeBSTR(value.Value);
        }
    }

    public void Dispose()
    {
        Release(_element);
        _element = 0;
    }

    private static string? CachedAutomationId(nint element)
    {
        nint bstr = 0;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(element, CachedAutomationIdSlot))(element, &bstr) < 0 || bstr == 0)
            return null;
        try { return Marshal.PtrToStringBSTR(bstr); }
        finally { Marshal.FreeBSTR(bstr); }
    }

    /// <summary>
    /// The shared IUIAutomation object and its control-view condition, made on first use. The UIA
    /// client is free-threaded, so one object serves every probe thread. A failure is retried on the
    /// next call.
    /// </summary>
    private static nint Automation()
    {
        CoInitializeEx(0, COINIT_MULTITHREADED); // S_FALSE when already done; the probe threads are MTA
        if (Volatile.Read(ref _automation) is var ready and not 0) return ready;
        lock (Gate)
        {
            if (_automation != 0) return _automation;
            var iid = IidIUIAutomation;
            var clsid = ClsidCUIAutomation8;
            int hr = CoCreateInstance(&clsid, 0, CLSCTX_INPROC_SERVER, &iid, out nint automation);
            if (hr < 0)
            {
                clsid = ClsidCUIAutomation; // before Windows 8
                Check(CoCreateInstance(&clsid, 0, CLSCTX_INPROC_SERVER, &iid, out automation));
            }
            nint condition;
            int conditionHr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(automation, ControlViewConditionSlot))(automation, &condition);
            if (conditionHr < 0)
            {
                Release(automation);
                Check(conditionHr);
            }
            _controlView = condition;
            Volatile.Write(ref _automation, automation);
            return automation;
        }
    }

    private static nint Slot(nint comObject, int index) => (*(nint**)comObject)[index];

    private static void Release(nint comObject)
    {
        if (comObject != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(comObject, 2))(comObject);
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>VARIANT (24 bytes on x64); only the BSTR case is used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Variant
    {
        public ushort Vt, Reserved1, Reserved2, Reserved3;
        public nint Value, Record;
    }

    private const int COINIT_MULTITHREADED = 0;
    private const int CLSCTX_INPROC_SERVER = 1;

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, int coInit);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, int context, Guid* iid, out nint instance);
}
