using EDD.Interop;
using EDD.Model;
using EDD.Services;
using EDD.UI;

namespace EDD;

/// <summary>
/// 应用宿主：负责后台读数、任务栏电量条与电量面板的生命周期。
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private AppConfig _config;
    private readonly BatteryService _service;
    private DeviceActivityWatcher? _watcher;
    private TaskbarStrip? _strip;
    private BatteryPanel? _panel;
    private ContextMenuStrip? _menu;
    private Font? _menuFont;
    private ToolStripMenuItem? _autoStartItem;
    private MouseClickWatcher? _menuWatcher;
    private LowBatteryToast? _toast;

    public TrayHost(AppConfig config)
    {
        _config = config;
        _service = new BatteryService(config);
        _service.Updated += OnServiceUpdated;
        _service.LowBatteryAlert += OnLowBatteryAlert;

        if (_config.StartWithWindows)
        {
            AutoStartHelper.Sync(true);
        }
    }

    public void Start()
    {
        _service.Start();

        try
        {
            _strip = new TaskbarStrip(_service);
            _strip.ItemClicked += _ => ShowPanel();
            _strip.MenuRequested += ShowContextMenu;
            _strip.DeviceTopologyChanged += OnDeviceTopologyChanged;

            _service.RefreshNow(blocking: true);
            _strip.Show();
            _strip.FollowTaskbar(skipVisibilityCheck: true, forceRender: true);
            Services.Log.Write("电量条已显示: " + _strip.Bounds);
        }
        catch (Exception ex)
        {
            Services.Log.Error("TaskbarStrip", ex);
        }

        if (_config.RefreshOnDeviceActivity)
        {
            _watcher = new DeviceActivityWatcher(() => _service.Devices, () => _service.RefreshNow());
        }
    }

    private void OnDeviceTopologyChanged()
    {
        Services.Log.Write("检测到设备热插拔，触发重新发现与刷新");
        _watcher?.InvalidateDiscovery();
        _service.RefreshNow();
    }

    private void ShowContextMenu(Point screenPoint)
    {
        _menu ??= BuildMenu();

        if (_menu.Visible)
        {
            _menu.Close();
            return;
        }

        if (_autoStartItem != null)
            _autoStartItem.Checked = _config.StartWithWindows;

        var owner = _strip;
        if (owner != null)
            _menu.Show(owner, new Point(screenPoint.X - owner.Left, screenPoint.Y - owner.Top));
        else
            _menu.Show(screenPoint);

        _menuWatcher ??= new MouseClickWatcher(
            () => _menu is { Visible: true } && Native.GetWindowRect(_menu.Handle, out var r)
                ? r.ToRectangle()
                : null,
            point =>
            {
                Services.Log.Write("钩子: 外部点击 " + point + " 关闭菜单");
                _menu?.Close();
            });
        _menuWatcher.Start();
        Services.Log.Write("菜单已弹出 owner=" + (owner != null));
    }

    private ContextMenuStrip BuildMenu()
    {
        _menuFont ??= new Font("Microsoft YaHei UI", 9.5f);
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            ShowImageMargin = false,
            ShowCheckMargin = false,
            BackColor = Color.FromArgb(43, 43, 46),
            ForeColor = Color.FromArgb(237, 238, 240),
            Font = _menuFont,
            Padding = new Padding(4, 5, 4, 5),
            DropShadowEnabled = true,
        };

        menu.Opening += (_, _) => DarkMenuRenderer.ApplyRoundedRegion(menu);
        menu.SizeChanged += (_, _) => DarkMenuRenderer.ApplyRoundedRegion(menu);

        menu.Items.Add("显示电量面板", null, (_, _) => ShowPanel());
        menu.Items.Add("立即刷新", null, (_, _) => _service.RefreshNow());
        menu.Items.Add("重新加载配置", null, (_, _) => ReloadConfiguration());
        menu.Items.Add(new ToolStripSeparator());

        _autoStartItem = new ToolStripMenuItem("开机自启动")
        {
            Checked = _config.StartWithWindows,
        };
        _autoStartItem.Click += (_, _) => ToggleAutoStart();
        menu.Items.Add(_autoStartItem);

        menu.Items.Add("打开配置文件", null, (_, _) =>
        {
            try { System.Diagnostics.Process.Start("notepad.exe", AppConfig.ConfigPath); }
            catch (Exception ex) { Services.Log.Error("打开配置", ex); }
        });
        menu.Items.Add("打开日志", null, (_, _) =>
        {
            try
            {
                var logPath = Path.Combine(AppConfig.ConfigDirectory, "edd.log");
                if (File.Exists(logPath)) System.Diagnostics.Process.Start("notepad.exe", logPath);
            }
            catch (Exception ex) { Services.Log.Error("打开日志", ex); }
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出 EDD", null, (_, _) => Application.Exit());

        foreach (ToolStripItem item in menu.Items)
        {
            item.Padding = item == _autoStartItem
                ? new Padding(10, 5, 28, 5)
                : new Padding(10, 5, 14, 5);
            item.ForeColor = Color.FromArgb(237, 238, 240);
            if (item is ToolStripSeparator) item.Padding = new Padding(0, 3, 0, 3);
        }

        return menu;
    }

    private void ToggleAutoStart()
    {
        _config.StartWithWindows = !_config.StartWithWindows;
        AutoStartHelper.Sync(_config.StartWithWindows);
        try { _config.Save(); }
        catch (Exception ex) { Services.Log.Error("保存自启动配置", ex); }

        if (_autoStartItem != null)
            _autoStartItem.Checked = _config.StartWithWindows;
    }

    private void ReloadConfiguration()
    {
        try { _config = AppConfig.Load(); }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(ex.Message, "配置重载失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _service.ReloadConfig(_config);

        if (_config.RefreshOnDeviceActivity)
        {
            if (_watcher == null)
                _watcher = new DeviceActivityWatcher(() => _service.Devices, () => _service.RefreshNow());
            else
                _watcher.InvalidateDiscovery();
        }
        else
        {
            _watcher?.Dispose();
            _watcher = null;
        }

        AutoStartHelper.Sync(_config.StartWithWindows);
        _strip?.Sync();
        if (_panel is { Visible: true }) _panel.UpdateFromService();
        Services.Log.Write("配置已重载");
    }

    /// <summary>调试用：启动时直接居中显示面板。</summary>
    public void ShowPanelForDebug()
    {
        _service.RefreshNow(blocking: true);
        _panel = new BatteryPanel(_service);
        _panel.UpdateFromService();
        _panel.ShowCentered();

        var rectPath = Path.Combine(AppConfig.ConfigDirectory, "panel-rect.txt");
        Directory.CreateDirectory(AppConfig.ConfigDirectory);
        File.WriteAllText(rectPath,
            $"{_panel.Left},{_panel.Top},{_panel.Width},{_panel.Height}");
    }

    private void ShowPanel()
    {
        try
        {
            _panel ??= new BatteryPanel(_service);
            _panel.UpdateFromService();
            Point? anchor = _strip is { Visible: true }
                ? new Point(_strip.Left + _strip.Width / 2, _strip.Top + _strip.Height / 2)
                : null;
            _panel.ShowNearTray(anchor);

            _service.RefreshNow(blocking: false);
        }
        catch (Exception ex)
        {
            Services.Log.Error("ShowPanel", ex);
        }
    }

    private void OnServiceUpdated()
    {
        Control? marshaler = _strip is { IsHandleCreated: true } ? _strip
            : _panel is { IsHandleCreated: true } ? _panel
            : null;

        if (marshaler != null && marshaler.InvokeRequired)
        {
            marshaler.BeginInvoke(ApplyReadings);
            return;
        }

        ApplyReadings();
    }

    private void OnLowBatteryAlert(DeviceConfig device, int percent)
    {
        Control? marshaler = _strip is { IsHandleCreated: true } ? _strip
            : _panel is { IsHandleCreated: true } ? _panel
            : null;

        void ShowToast()
        {
            if (_panel is { Visible: true }) return;
            _toast?.Close();
            _toast?.Dispose();

            Point? anchor = _strip is { Visible: true }
                ? new Point(_strip.Left + _strip.Width / 2, _strip.Top + _strip.Height / 2)
                : null;
            _toast = new LowBatteryToast(device, percent, anchor);
            _toast.FormClosed += (_, _) => _toast = null;
            _toast.ShowPopup();
        }

        if (marshaler != null && marshaler.InvokeRequired)
            marshaler.BeginInvoke(ShowToast);
        else
            ShowToast();
    }

    private void ApplyReadings()
    {
        _strip?.Sync();
        if (_panel is { Visible: true }) _panel.UpdateFromService();
    }

    public void Dispose()
    {
        _service.Updated -= OnServiceUpdated;
        _service.LowBatteryAlert -= OnLowBatteryAlert;
        _watcher?.Dispose();
        _strip?.Dispose();
        _menuWatcher?.Dispose();
        _menu?.Dispose();
        _menuFont?.Dispose();
        _toast?.Dispose();
        _service.Dispose();
        _panel?.Dispose();
    }
}
