using System.Runtime.InteropServices;

namespace HuiYi;

/// Keeps the macOS display awake while a meeting is active using an IOKit power assertion
/// (`PreventUserIdleDisplaySleep`). Thread-safe and automatically released on disable or exit.
public static class MacScreenAwake
{
    private const string IoKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint KCFStringEncodingUTF8 = 0x08000100;
    private const uint KIOPMAssertionLevelOn = 255;
    private const string PreventDisplaySleepType = "PreventUserIdleDisplaySleep";

    private static readonly object Gate = new();
    private static bool active;
    private static uint assertionId;

    [DllImport(CoreFoundation)]
    private static extern IntPtr CFStringCreateWithCString(IntPtr alloc, [MarshalAs(UnmanagedType.LPUTF8Str)] string cStr, uint encoding);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr cf);

    [DllImport(IoKit)]
    private static extern int IOPMAssertionCreateWithName(IntPtr assertionType, uint assertionLevel, IntPtr assertionName, out uint assertionID);

    [DllImport(IoKit)]
    private static extern int IOPMAssertionRelease(uint assertionID);

    public static void SetActive(bool on)
    {
        if (!OperatingSystem.IsMacOS()) return;
        lock (Gate)
        {
            if (active == on) return;
            if (on)
            {
                var typeRef = IntPtr.Zero;
                var nameRef = IntPtr.Zero;
                try
                {
                    typeRef = CFStringCreateWithCString(IntPtr.Zero, PreventDisplaySleepType, KCFStringEncodingUTF8);
                    nameRef = CFStringCreateWithCString(IntPtr.Zero, "HuiYi active meeting", KCFStringEncodingUTF8);
                    if (typeRef == IntPtr.Zero || nameRef == IntPtr.Zero) return;
                    var rc = IOPMAssertionCreateWithName(typeRef, KIOPMAssertionLevelOn, nameRef, out var id);
                    if (rc == 0)
                    {
                        assertionId = id;
                        active = true;
                        Log.Debug("screen: keep-on enabled");
                    }
                    else Log.Debug($"screen: IOPMAssertionCreateWithName failed ({rc})");
                }
                catch (Exception e) { Log.Debug($"screen: keep-on failed ({e.GetType().Name})"); }
                finally
                {
                    if (nameRef != IntPtr.Zero) CFRelease(nameRef);
                    if (typeRef != IntPtr.Zero) CFRelease(typeRef);
                }
            }
            else
            {
                try { _ = IOPMAssertionRelease(assertionId); }
                catch (Exception e) { Log.Debug($"screen: release failed ({e.GetType().Name})"); }
                finally
                {
                    assertionId = 0;
                    active = false;
                    Log.Debug("screen: keep-on cleared");
                }
            }
        }
    }
}
