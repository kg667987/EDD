using System.Text.Json;
using System.Text.Json.Serialization;

namespace EDD.Model;

/// <summary>单条外设定义。用户在 devices.json 里增删改。</summary>
public sealed class DeviceConfig
{
    /// <summary>显示名称，例如「鼠标 · 毒蝰 V3 极速版」。</summary>
    public string Name { get; set; } = "";

    /// <summary>产品名（用于与系统里的 HID 设备路径/产品字符串匹配）。</summary>
    public string ProductMatch { get; set; } = "";

    /// <summary>类别：mouse / keyboard / headset / gamepad / other。决定图标。</summary>
    public string Kind { get; set; } = "other";

    /// <summary>读数协议：razer-hid / leobog-hid / mchose-hid / bluetooth-pnp / none。</summary>
    public string Protocol { get; set; } = "none";

    public int VendorId { get; set; }
    public int ProductId { get; set; }

    /// <summary>协议附加参数（例如 usage page 过滤）。</summary>
    public int UsagePage { get; set; }

    /// <summary>读不到电量时显示的一句提示（可选）。</summary>
    public string Hint { get; set; } = "";

    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class AppConfig
{
    public int RefreshSeconds { get; set; } = 60;
    public bool RefreshOnDeviceActivity { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    /// <summary>低电量提醒阈值（百分比，0 表示关闭提醒）。</summary>
    public int LowBatteryThreshold { get; set; } = 15;
    public List<DeviceConfig> Devices { get; set; } = new();

    [JsonIgnore]
    public static string ConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EDD");

    [JsonIgnore]
    public static string ConfigPath => Path.Combine(ConfigDirectory, "devices.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppConfig Load()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            try
            {
                return Parse(File.ReadAllText(ConfigPath));
            }
            catch (FileNotFoundException)
            {
                var fresh = Default();
                try { fresh.Write(overwrite: false); }
                catch (IOException) when (File.Exists(ConfigPath))
                {
                    // 自检与主程序同时首次启动时，采用先创建成功的配置。
                    return Parse(File.ReadAllText(ConfigPath));
                }
                return fresh;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"无法加载 {ConfigPath}。{ex.Message}", ex);
        }
    }

    internal static AppConfig Parse(string json)
    {
        var config = JsonSerializer.Deserialize<AppConfig>(json, Options);
        if (config?.Devices == null) throw new InvalidDataException("缺少设备列表。");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in config.Devices)
        {
            if (string.IsNullOrWhiteSpace(device?.Name))
                throw new InvalidDataException("设备名称不能为空。");
            if (!names.Add(device.Name))
                throw new InvalidDataException($"设备名称重复：{device.Name}");
        }
        return config;
    }

    public void Save() => Write(overwrite: true);

    private void Write(bool overwrite)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var tmp = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, ConfigPath, overwrite);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    /// <summary>首次运行写入的默认配置（毒蝰 V3 极速版 + 迈从 X9）。</summary>
    public static AppConfig Default() => new()
    {
        RefreshSeconds = 60,
        RefreshOnDeviceActivity = true,
        Devices =
        {
            new DeviceConfig
            {
                Name = "鼠标 · 毒蝰 V3 极速版",
                ProductMatch = "Razer Viper V3 HyperSpeed",
                Kind = "mouse",
                Protocol = "razer-hid",
                VendorId = 0x1532,
                ProductId = 0x00B8,
                UsagePage = 0x0001,
            },
            new DeviceConfig
            {
                Name = "耳机 · 迈从 X9",
                ProductMatch = "MCHOSE X9",
                Kind = "headset",
                Protocol = "mchose-hid",
                VendorId = 0x3837,
                ProductId = 0x6045,
                UsagePage = 0xFF90,
            },
        },
    };
}
