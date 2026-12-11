using CntlmGUI;
using CntlmGUI.Models;

internal static class Program
{
    private const string SingleInstanceMutexName = "CntlmGUI_SingleInstance";
    private const string ActivateEventName = @"Local\CntlmGUI_ActivateWindow";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            if (!TrySignalExistingInstance())
            {
                MessageBox.Show("CntlmGUI 已经在运行。", "CntlmGUI",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        using var activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var settings = GuiSettings.Load();
        Application.Run(new MainForm(settings, activateEvent));

        GC.KeepAlive(mutex);
    }

    private static bool TrySignalExistingInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
            ev.Set();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
