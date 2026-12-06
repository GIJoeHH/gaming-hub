using System.Runtime.InteropServices;

namespace GamingHub.Service;

/// <summary>
/// Minimaler Windows-Dienst über die Windows-API (ohne Zusatzpaket).
/// Wird mit „GamingHub.exe --service“ vom Dienst-Manager gestartet.
/// </summary>
internal static class ServiceHost
{
    private const int SERVICE_WIN32_OWN_PROCESS = 0x10;
    private const int SERVICE_STOPPED = 1, SERVICE_START_PENDING = 2, SERVICE_STOP_PENDING = 3, SERVICE_RUNNING = 4;
    private const int SERVICE_ACCEPT_STOP = 0x1, SERVICE_ACCEPT_SHUTDOWN = 0x4;
    private const int SERVICE_CONTROL_STOP = 1, SERVICE_CONTROL_INTERROGATE = 4, SERVICE_CONTROL_SHUTDOWN = 5;
    private const int NO_ERROR = 0, ERROR_CALL_NOT_IMPLEMENTED = 120;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainProc(int argc, IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int HandlerExProc(int control, int eventType, IntPtr eventData, IntPtr context);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRY
    {
        public string? lpServiceName;
        public IntPtr lpServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public int dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode,
                   dwServiceSpecificExitCode, dwCheckPoint, dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW([In] SERVICE_TABLE_ENTRY[] table);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string name, HandlerExProc handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr handle, ref SERVICE_STATUS status);

    // Delegates statisch halten, sonst räumt der Garbage Collector sie weg
    private static ServiceMainProc? _main;
    private static HandlerExProc? _handler;
    private static IntPtr _statusHandle;
    private static readonly ManualResetEventSlim Stop = new(false);

    /// <summary>Blockiert, bis der Dienst beendet wird. Gibt false zurück, wenn nicht vom Dienst-Manager gestartet.</summary>
    public static bool Run()
    {
        _main = ServiceMain;
        _handler = Handler;
        var table = new[]
        {
            new SERVICE_TABLE_ENTRY { lpServiceName = ServiceInfo.ServiceName, lpServiceProc = Marshal.GetFunctionPointerForDelegate(_main) },
            new SERVICE_TABLE_ENTRY { lpServiceName = null, lpServiceProc = IntPtr.Zero }
        };
        return StartServiceCtrlDispatcherW(table);
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _statusHandle = RegisterServiceCtrlHandlerExW(ServiceInfo.ServiceName, _handler!, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero) return;

        Report(SERVICE_START_PENDING, 0, 3000);
        PipeServer? server = null;
        int exitCode = NO_ERROR;
        try
        {
            server = new PipeServer();
            server.Start();
            Report(SERVICE_RUNNING, SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN, 0);
            Stop.Wait();
        }
        catch (Exception ex)
        {
            PipeServer.Log("Dienstfehler: " + ex);
            exitCode = 1064; // ERROR_EXCEPTION_IN_SERVICE
        }
        finally
        {
            Report(SERVICE_STOP_PENDING, 0, 5000);
            try { server?.Dispose(); } catch { /* beim Beenden egal */ }
            Report(SERVICE_STOPPED, 0, 0, exitCode);
        }
    }

    private static int Handler(int control, int eventType, IntPtr eventData, IntPtr context)
    {
        switch (control)
        {
            case SERVICE_CONTROL_STOP:
            case SERVICE_CONTROL_SHUTDOWN:
                Report(SERVICE_STOP_PENDING, 0, 5000);
                Stop.Set();
                return NO_ERROR;
            case SERVICE_CONTROL_INTERROGATE:
                return NO_ERROR;
            default:
                return ERROR_CALL_NOT_IMPLEMENTED;
        }
    }

    private static int _checkPoint;

    private static void Report(int state, int accepted, int waitHint, int exitCode = NO_ERROR)
    {
        var status = new SERVICE_STATUS
        {
            dwServiceType = SERVICE_WIN32_OWN_PROCESS,
            dwCurrentState = state,
            dwControlsAccepted = accepted,
            dwWin32ExitCode = exitCode,
            dwWaitHint = waitHint,
            dwCheckPoint = state is SERVICE_RUNNING or SERVICE_STOPPED ? 0 : Interlocked.Increment(ref _checkPoint)
        };
        SetServiceStatus(_statusHandle, ref status);
    }
}
