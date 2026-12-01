using EDD.Hid;
using EDD.Model;
using EDD.Providers;

namespace EDD;

/// <summary>命令行自检：EDD.exe --selftest，打印每个设备的协议、读数和原始报文。</summary>
internal static class SelfTest
{
    public static int Run()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var config = AppConfig.Load();
        var hidInterfaces = HidEnumerator.Enumerate();

        Console.WriteLine($"配置文件：{AppConfig.ConfigPath}");
        Console.WriteLine($"HID 接口总数：{hidInterfaces.Count}");
        Console.WriteLine();

        var total = 0;
        var passed = 0;

        foreach (var device in config.Devices)
        {
            if (!device.Enabled)
            {
                Console.WriteLine($"── {device.Name} [已禁用]");
                Console.WriteLine();
                continue;
            }

            total++;
            var provider = ProviderRegistry.Find(device.Protocol);

            Console.WriteLine($"── {device.Name}");
            Console.WriteLine($"   协议：{device.Protocol}（{provider?.DisplayName ?? "未注册"}）");

            if (provider == null)
            {
                Console.WriteLine("   结果：❌ 未知协议");
                Console.WriteLine();
                continue;
            }

            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var reading = provider.Read(device, hidInterfaces);
                sw.Stop();

                if (reading.Valid)
                {
                    passed++;
                    var state = reading.Charging switch
                    {
                        true => " · 充电中",
                        false => " · 放电中",
                        null => "",
                    };
                    Console.WriteLine($"   结果：✅ {reading.Percent}%{state}  ({sw.ElapsedMilliseconds} ms)");
                    Console.WriteLine($"   细节：{reading.Detail}");
                }
                else
                {
                    Console.WriteLine($"   结果：❌ {reading.Error}  ({sw.ElapsedMilliseconds} ms)");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"   结果：💥 {ex.GetType().Name}: {ex.Message}");
            }

            Console.WriteLine();
        }

        Console.WriteLine($"汇总：{passed}/{total} 台启用设备读取成功");
        return total == 0 || passed == total ? 0 : 1;
    }
}
