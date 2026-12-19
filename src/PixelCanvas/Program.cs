using System;
using System.Threading;
using System.Windows.Forms;

namespace PixelCanvas;

internal static class Program
{
    /// <summary>程序入口：启用 PerMonitorV2 高 DPI 后启动主窗口。</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        // 只作为“程序正在运行”的标记供安装器检测；不阻止同用户启动多个编辑窗口。
        using var appMutex = new Mutex(true, @"Local\PixelCanvas.Running", out _);

        try
        {
            if (args is ["--actor-worker"]) { ActorQueue.Drain(ActorPipeline.Process); return; }
            ActorQueue.Resume(true);
            UiText.ReloadFromSettings();
            int width = 32, height = 32;
            string? initialProjectPath = null;
            if (args.Length == 1 && args[0].EndsWith(".pxproj", StringComparison.OrdinalIgnoreCase))
            {
                initialProjectPath = Path.GetFullPath(args[0]);
            }
            else if (args.Length != 0 && (args.Length != 2 || !int.TryParse(args[0], out width) || !int.TryParse(args[1], out height) || width is < 4 or > 512 || height is < 4 or > 512))
            {
                MessageBox.Show(UiText.InvalidStartupSizeError, "PixelCanvas", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            CrashHandler.Install();
            Application.Run(new MainForm(width, height, initialProjectPath, AppPaths.SettingsRoot));
        }
        catch (Exception exception)
        {
            CrashHandler.Handle(exception, "Program.Main", terminate: true, showDialog: args is not ["--actor-worker"]);
        }
    }
}
