using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SunDrive;

internal static class Program
{
    private const string MutexName = "SunDrive.SingleInstance";
    private const string WakeEventName = "SunDrive.ShowWindowEvent";

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest")
        {
            AttachConsole(-1);
            return SelfTest.Run();
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var mutex = new Mutex(true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            // Wake up the already-running instance (even if minimized to tray)
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                wake.Set();
                return 0;
            }
            catch
            {
                MessageBox.Show("SunDrive 已经在运行（可能在系统托盘里）。", "SunDrive",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            MessageBox.Show("发生未处理的界面错误：\n" + e.Exception.Message, "SunDrive",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        };

        bool startMinimized = args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        using var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        using var form = new MainForm(startMinimized);

        using var cts = new CancellationTokenSource();
        var listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { wakeEvent, cts.Token.WaitHandle };
            while (WaitHandle.WaitAny(handles) == 0)
            {
                form.ShowWindow();
            }
        })
        { IsBackground = true, Name = "SunDrive.WakeListener" };
        listener.Start();

        try
        {
            Application.Run(form);
        }
        finally
        {
            cts.Cancel();
        }
        return 0;
    }
}
