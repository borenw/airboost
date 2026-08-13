using System.Runtime.InteropServices;

namespace AirBoost;

/// <summary>
/// Keeps one AirBoost per user session. A second launch (from the Start menu, or the login entry
/// firing after the user already opened it) pokes the running one to the front and quits.
/// </summary>
public static class SingleInstance
{
    private const string MutexName = @"Local\AirBoost.SingleInstance.6d1f2a";
    private static Mutex? _mutex;

    /// <summary>Broadcast message the running instance listens for.</summary>
    public static readonly int ShowMessage = unchecked((int)RegisterWindowMessage("AirBoost.ShowWindow.6d1f2a"));

    private static readonly IntPtr HwndBroadcast = new(0xffff);

    public static bool TryAcquire()
    {
        try
        {
            _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            return createdNew;
        }
        catch (Exception)
        {
            // If the mutex cannot be created, running anyway beats refusing to start.
            return true;
        }
    }

    public static void SignalExisting()
    {
        if (ShowMessage != 0) PostMessage(HwndBroadcast, (uint)ShowMessage, IntPtr.Zero, IntPtr.Zero);
    }

    public static void Release()
    {
        try { _mutex?.ReleaseMutex(); } catch (Exception) { /* never owned it */ }
        _mutex?.Dispose();
        _mutex = null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
