using System.Windows;

namespace RemoteControl;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "LanRemoteControl", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("程式已經在執行中,請看右下角系統匣。", "區網遠端操作");
            return;
        }
        new Application { ShutdownMode = ShutdownMode.OnMainWindowClose }.Run(new MainWindow());
    }
}
