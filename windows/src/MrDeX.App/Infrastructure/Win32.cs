using System.Runtime.InteropServices;

namespace MrDeX.App.Infrastructure;

/// <summary>The few window operations needed to minimize, restore and bring forward the scrcpy windows that MrDeX started.</summary>
internal static class Win32
{
    private const int SwMinimize = 6;
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    public static bool Exists(IntPtr handle) => handle != IntPtr.Zero && IsWindow(handle);

    public static bool IsMinimized(IntPtr handle) => Exists(handle) && IsIconic(handle);

    public static void Minimize(IntPtr handle)
    {
        if (Exists(handle))
        {
            ShowWindow(handle, SwMinimize);
        }
    }

    public static void RestoreAndFocus(IntPtr handle)
    {
        if (Exists(handle))
        {
            ShowWindow(handle, SwRestore);
            SetForegroundWindow(handle);
        }
    }
}
