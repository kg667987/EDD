using EDD.Hid;
using EDD.Model;

namespace EDD.Providers;

/// <summary>电量读取协议的统一接口。新增品牌 = 新增一个实现并注册。</summary>
public interface IBatteryProvider
{
    /// <summary>协议标识，对应 devices.json 里的 Protocol 字段。</summary>
    string Id { get; }

    /// <summary>人类可读的协议说明，显示在面板/诊断里。</summary>
    string DisplayName { get; }

    /// <summary>读取一次电量。失败时返回 BatteryReading.Fail，不抛异常。</summary>
    BatteryReading Read(DeviceConfig device);

    /// <summary>使用已枚举好的 HID 接口快照读取电量，避免多设备重复扫描设备树。</summary>
    BatteryReading Read(DeviceConfig device, IReadOnlyList<HidInterface> hidInterfaces) => Read(device);
}
