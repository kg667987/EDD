# EDD · 外设电量

EDD 是一款 Windows 任务栏外设电量显示工具。它在通知区域旁显示无线鼠标和耳机的剩余电量，点击电量条可以查看充电状态和上次成功读取的时间。

## 设备兼容性

| 设备 | 连接方式 | 支持情况 |
| --- | --- | --- |
| 雷蛇毒蝰 V3 极速版（Viper V3 HyperSpeed） | 2.4 GHz USB 接收器 | 支持电量百分比，默认启用。 |
| 迈从 X9 耳机 | 2.4 GHz USB 接收器 | 支持电量和充电状态，默认启用。耳机需开机并连接接收器。 |
| 蓝牙外设 | 蓝牙 | 可手动配置 `bluetooth-pnp`，从 Windows 设备属性读取电量。可用性取决于设备和驱动。 |
| 凌豹 K98 键盘 | 2.4 GHz USB 接收器 | 实验性支持，默认关闭。已验证型号识别，接收器上报的 100% 尚未证实与实际电量一致，EDD 会将其显示为「—」。 |

## 从源码运行

在 Windows x64 上安装 .NET 9 SDK，下载或克隆本仓库，在仓库根目录打开 PowerShell。执行下面的命令即可启动 EDD 并打开电量面板。

```powershell
dotnet run --project .\src\EDD\EDD.csproj -c Release -- --panel
```

如需生成可单独启动的 `EDD.exe`，执行以下命令。此发布方式依赖框架，在其他电脑运行时需要安装 x64 版 .NET 9 桌面运行时。

```powershell
dotnet publish .\src\EDD\EDD.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o .\dist
.\dist\EDD.exe
```

## 使用

- **查看电量**：点击任务栏电量条打开面板。
- **刷新读数**：默认每 60 秒轮询一次，也可以右键选择「立即刷新」。外设休眠时可能暂停应答；有缓存时，面板会标注「上次读数」及其时间。
- **低电量提醒**：默认阈值为 15%。连续两次有效读数达到或低于阈值时提醒一次。充电或电量恢复至阈值以上超过 5 个百分点后，可再次触发提醒。
- **开机启动或退出**：右键电量条可切换开机启动，或选择「退出 EDD」。

## 配置

首次运行会生成 `%APPDATA%\EDD\devices.json`。右键选择「打开配置文件」，保存修改后选择「重新加载配置」。设备名称必须唯一。重载失败时，EDD 会提示原因并继续使用当前配置。

| 字段 | 默认值 | 用途 |
| --- | --- | --- |
| `RefreshSeconds` | `60` | 轮询间隔，单位为秒，实际范围为 5–3600。 |
| `RefreshOnDeviceActivity` | `true` | 检测到已配置外设的活动后触发刷新。 |
| `LowBatteryThreshold` | `15` | 低电量提醒阈值，设为 `0` 可关闭提醒。 |
| `StartWithWindows` | `false` | 登录 Windows 时启动 EDD。 |
| `Devices` | 鼠标、耳机各一项 | 将某项的 `Enabled` 设为 `false` 可暂停监控该设备。 |

完整默认配置见 [AppConfig.cs](src/EDD/Model/AppConfig.cs)。

## 故障排查

**设备显示「—」或一直停留在上次读数。** 确认接收器已插入，唤醒外设并选择「立即刷新」。如果仍然没有更新，在仓库根目录运行自检，查看每台启用设备使用的协议、读取结果和错误原因。

```powershell
dotnet run --project .\src\EDD\EDD.csproj -c Release -- --selftest
```

**单独检查 K98。** 将键盘切换至 2.4 GHz 模式并唤醒，然后把上述参数换成 `--selftest-k98`。这项检查可以独立于设备列表运行。

**查看日志。** 右键选择「打开日志」，或打开 `%APPDATA%\EDD\edd.log`。最近一次有效电量保存在同目录的 `last-readings.json`，供重启后显示。
