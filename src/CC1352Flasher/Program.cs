namespace CC1352Flasher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show(e.Exception.Message, "未处理的错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        if (args.Length == 2 && args[0] == "--test-install")
        {
            // 调试用：模拟安装更新（替换程序目录并重启）
            UpdateService.LaunchInstaller(args[1]);
            return;
        }
        var form = new MainForm();
        if (args.Length == 2 && args[0] == "--screenshot")
            form.Shown += async (_, _) => await form.SaveScreenshotsAsync(args[1]);
        Application.Run(form);
    }
}
