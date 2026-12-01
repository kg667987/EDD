namespace EDD.Providers;

/// <summary>全局协议注册表，供采集服务与命令行自检共用。</summary>
internal static class ProviderRegistry
{
    public static IReadOnlyList<IBatteryProvider> All { get; } = new IBatteryProvider[]
    {
        new RazerProvider(),
        new LeobogProvider(),
        new MchoseProvider(),
        new BluetoothBatteryProvider(),
    };

    public static IBatteryProvider? Find(string protocol) =>
        All.FirstOrDefault(p => string.Equals(p.Id, protocol, StringComparison.OrdinalIgnoreCase));
}
