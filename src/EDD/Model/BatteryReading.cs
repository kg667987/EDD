namespace EDD.Model;

/// <summary>一次电量读取结果。</summary>
public sealed class BatteryReading
{
    public bool Valid { get; init; }
    public int Percent { get; init; }
    public bool? Charging { get; init; }
    public string Detail { get; init; } = "";
    public string? Error { get; init; }

    /// <summary>true 表示协议明确不可用（如固定占位帧），应清除旧缓存而非保留 stale 读数。</summary>
    public bool ClearCache { get; init; }

    public static BatteryReading Ok(int percent, bool? charging, string detail) => new()
    {
        Valid = true,
        Percent = Math.Clamp(percent, 0, 100),
        Charging = charging,
        Detail = detail,
    };

    public static BatteryReading Fail(string error) => new() { Valid = false, Error = error };

    public static BatteryReading Unsupported(string error) => new()
    {
        Valid = false,
        ClearCache = true,
        Error = error,
    };
}
