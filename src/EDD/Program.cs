namespace EDD;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        EDD.Services.Log.Write("=== 启动: " + string.Join(" ", args) + " ===");

        if (args.Contains("--selftest-k98", StringComparer.OrdinalIgnoreCase))
        {
            var reading = new Providers.LeobogProvider().Read(new Model.DeviceConfig { VendorId = 0x3554, ProductId = 0xfa09 });
            Console.WriteLine(reading.Valid ? $"K98 {reading.Percent}% · {reading.Detail}" : reading.Error);
            Environment.ExitCode = reading.Valid ? 0 : 1;
            return;
        }

        if (args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            try { Environment.ExitCode = SelfTest.Run(); }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                Environment.ExitCode = 1;
            }
            return;
        }

        using var singleInstance = new Mutex(true, @"Global\EDD.PeripheralBattery", out var isFirst);
        if (!isFirst)
        {
            EDD.Services.Log.Write("已有实例在运行，退出");
            return;
        }

        ApplicationConfiguration.Initialize();

        // 托盘程序没有控制台，任何未捕获异常都必须落盘，
        // 否则表现就是「进程在跑但什么都不显示」。
        Application.ThreadException += (_, e) => EDD.Services.Log.Error("ThreadException", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            EDD.Services.Log.Error("UnhandledException",
                e.ExceptionObject as Exception ?? new Exception("unknown"));

        try
        {
            var config = EDD.Model.AppConfig.Load();
            using var host = new TrayHost(config);
            host.Start();

            // --panel：启动后直接把电量面板摆出来
            if (args.Contains("--panel", StringComparer.OrdinalIgnoreCase))
            {
                host.ShowPanelForDebug();
            }

            Application.Run();
        }
        catch (InvalidDataException ex)
        {
            EDD.Services.Log.Error("加载配置", ex);
            MessageBox.Show(ex.Message, "EDD 配置错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            EDD.Services.Log.Error("Main", ex);
            throw;
        }
    }
}
