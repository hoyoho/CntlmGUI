using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using CntlmGUI.Models;
using CntlmGUI.Services;

namespace CntlmGUI;

public sealed class MainForm : Form
{
    private const int LogLimit = 256 * 1024;
    private const int LogKeep = 32 * 1024;

    private readonly GuiSettings _settings;
    private readonly CntlmController _controller;
    private readonly Icon _appIcon;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _trayToggle;
    private readonly ToolStripMenuItem _trayCopyProxy;
    private readonly ToolStripMenuItem _trayExit;
    private readonly ManualResetEvent _activateStopEvent = new(false);

    private readonly ConcurrentQueue<string> _guiQueue = new();
    private readonly ConcurrentQueue<string> _cntlmQueue = new();
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 2000 };
    private readonly System.Windows.Forms.Timer _flushTimer = new() { Interval = 150 };

    private readonly Button _btnStartStop;
    private readonly Button _btnSettings;
    private readonly Button _btnRefresh;
    private readonly SelectableLabel _statusLabel;
    private readonly SelectableLabel _chainLabel;
    private readonly RichTextBox _guiLog;
    private readonly RichTextBox _cntlmLog;
    private readonly TextBox _configBox;

    private bool _busy;
    private bool _refreshing;
    private bool _exiting;
    private bool _lastRunning;
    private bool _shown;

    public MainForm(GuiSettings settings, EventWaitHandle? activateEvent = null)
    {
        _settings = settings;
        _appIcon = LoadAppIcon();

        Text = "CntlmGUI - Cntlm 代理管理前端";
        Font = AppTheme.Ui;
        BackColor = Color.White;
        ClientSize = new Size(900, 620);
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = _appIcon;
        MinimumSize = new Size(760, 520);

        _controller = new CntlmController(_settings);
        _controller.Log += message => _guiQueue.Enqueue($"[{DateTime.Now:HH:mm:ss}] {message}");
        _controller.CntlmLog += message => _cntlmQueue.Enqueue(message);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.White,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        // 工具栏
        var toolbar = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0) };
        toolbar.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.Line);
            e.Graphics.DrawLine(pen, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1);
        };
        root.Controls.Add(toolbar, 0, 0);

        _btnStartStop = AppTheme.CreateButton("启动", selectable: false);
        _btnStartStop.AutoSize = false;
        _btnStartStop.Size = new Size(104, 34);
        _btnStartStop.Location = new Point(16, 9);
        _btnStartStop.Click += OnStartStopClick;
        toolbar.Controls.Add(_btnStartStop);

        _btnSettings = AppTheme.CreateButton("设置", selectable: false);
        _btnSettings.AutoSize = false;
        _btnSettings.Size = new Size(104, 34);
        _btnSettings.Location = new Point(132, 9);
        _btnSettings.Click += OnSettingsClick;
        toolbar.Controls.Add(_btnSettings);

        _btnRefresh = AppTheme.CreateButton("刷新", selectable: false);
        _btnRefresh.AutoSize = false;
        _btnRefresh.Size = new Size(104, 34);
        _btnRefresh.Location = new Point(248, 9);
        _btnRefresh.Click += OnRefreshClick;
        toolbar.Controls.Add(_btnRefresh);

        // 状态区
        var statusPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0) };
        statusPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.Line);
            e.Graphics.DrawLine(pen, 0, statusPanel.Height - 1, statusPanel.Width, statusPanel.Height - 1);
        };
        root.Controls.Add(statusPanel, 0, 1);

        _statusLabel = new SelectableLabel
        {
            Location = new Point(16, 12),
            Size = new Size(868, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new Font("Microsoft YaHei UI", 12.5F, FontStyle.Bold),
            ForeColor = AppTheme.Danger,
            Text = "○ 未运行（进程） —— 正在读取状态…",
        };
        statusPanel.Controls.Add(_statusLabel);

        _chainLabel = new SelectableLabel
        {
            Location = new Point(16, 48),
            Size = new Size(868, 22),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = AppTheme.Ui,
            ForeColor = AppTheme.Muted,
        };
        statusPanel.Controls.Add(_chainLabel);

        // 页签
        var tabHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(12, 8, 12, 12),
            Margin = new Padding(0),
        };
        root.Controls.Add(tabHost, 0, 2);

        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = AppTheme.Ui,
        };
        tabHost.Controls.Add(tabs);

        var logPage = new TabPage("运行日志") { BackColor = Color.White, Padding = new Padding(8) };
        var configPage = new TabPage("生成的 cntlm 配置") { BackColor = Color.White, Padding = new Padding(8) };
        tabs.TabPages.Add(logPage);
        tabs.TabPages.Add(configPage);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
            BackColor = AppTheme.Line,
        };
        logPage.Controls.Add(split);

        _guiLog = CreateLogBox(_guiQueue);
        _cntlmLog = CreateLogBox(_cntlmQueue);
        split.Panel1.Controls.Add(BuildLogPanel("CntlmGUI 日志", _guiLog));
        split.Panel2.Controls.Add(BuildLogPanel("Cntlm 日志", _cntlmLog));

        _configBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = AppTheme.Mono,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.White,
            ForeColor = AppTheme.Text,
        };
        configPage.Controls.Add(_configBox);

        // 托盘
        _tray = new NotifyIcon
        {
            Icon = _appIcon,
            Text = "CntlmGUI - 未运行",
            Visible = true,
        };
        var trayMenu = new ContextMenuStrip { Font = AppTheme.Ui };
        _trayToggle = new ToolStripMenuItem("启动");
        _trayToggle.Click += async (_, _) => await StartStopCoreAsync();
        _trayCopyProxy = new ToolStripMenuItem("复制代理地址");
        _trayCopyProxy.Click += (_, _) => CopyProxyToClipboard();
        _trayExit = new ToolStripMenuItem("退出");
        _trayExit.Click += OnTrayExitClick;
        trayMenu.Items.Add(_trayToggle);
        trayMenu.Items.Add(_trayCopyProxy);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(_trayExit);
        _tray.ContextMenuStrip = trayMenu;
        _tray.DoubleClick += (_, _) => RestoreAndActivate();

        if (activateEvent != null) StartActivateListener(activateEvent);

        _statusTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _flushTimer.Tick += (_, _) => FlushLogs();
        _statusTimer.Start();
        _flushTimer.Start();

        RefreshPreview();
        UpdateChainLabel();
        UpdateButtons();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_shown) return;
        _shown = true;
        ActiveControl = null;

        Log("CntlmGUI 已启动。");
        await RefreshStatusAsync();

        if (!_settings.AutoStart) return;
        await Task.Delay(300);
        var status = await Task.Run(() => _controller.GetStatus());
        if (status.Running)
        {
            Log("检测到已在运行，跳过自动启动。");
            return;
        }

        await StartStopCoreAsync();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && _settings.CloseToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(1500, "CntlmGUI", "已最小化到托盘。", ToolTipIcon.Info);
            return;
        }

        if (!_exiting)
        {
            _exiting = true;
            try
            {
                _controller.StopOnExit();
            }
            catch
            {
                // 忽略
            }
        }

        _statusTimer.Stop();
        _flushTimer.Stop();
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try
        {
            _activateStopEvent.Set();
        }
        catch
        {
            // 忽略
        }
        _activateStopEvent.Dispose();
        _statusTimer.Dispose();
        _flushTimer.Dispose();
        _tray.Dispose();
        _appIcon.Dispose();
        base.OnFormClosed(e);
    }

    private void StartActivateListener(EventWaitHandle activateEvent)
    {
        var handles = new WaitHandle[] { activateEvent, _activateStopEvent };
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    var index = WaitHandle.WaitAny(handles);
                    if (index != 0) break;
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke(RestoreAndActivate);
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
    }

    private void RestoreAndActivate()
    {
        if (IsDisposed) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_QUERYENDSESSION = 0x0011;
        const int WM_ENDSESSION = 0x0016;

        if (m.Msg == WM_QUERYENDSESSION)
        {
            _exiting = true;
            try
            {
                _controller.StopOnExit();
            }
            catch
            {
                // 忽略
            }
            m.Result = (IntPtr)1;
            return;
        }

        if (m.Msg == WM_ENDSESSION)
        {
            _exiting = true;
            try
            {
                _controller.StopOnExit();
            }
            catch
            {
                // 忽略
            }
        }

        base.WndProc(ref m);
    }

    private static Panel BuildLogPanel(string title, RichTextBox box)
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var label = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Text = title,
            Font = AppTheme.UiBold,
            ForeColor = AppTheme.Text,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
        };
        panel.Controls.Add(box);
        panel.Controls.Add(label);
        return panel;
    }

    private RichTextBox CreateLogBox(ConcurrentQueue<string> queue)
    {
        var box = new LogTextBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(30, 30, 30),
            ForeColor = Color.FromArgb(240, 240, 240),
            Font = AppTheme.Mono,
            BorderStyle = BorderStyle.None,
            ReadOnly = true,
            HideSelection = false,
            WordWrap = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
        };

        var menu = new ContextMenuStrip { Font = AppTheme.Ui };
        var copy = new ToolStripMenuItem("复制");
        copy.Click += (_, _) =>
        {
            if (box.SelectionLength > 0) box.Copy();
        };
        var clear = new ToolStripMenuItem("清空");
        clear.Click += (_, _) =>
        {
            box.Clear();
            while (queue.TryDequeue(out _)) { }
        };
        var selectAll = new ToolStripMenuItem("全选");
        selectAll.Click += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        menu.Items.Add(copy);
        menu.Items.Add(selectAll);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(clear);
        box.ContextMenuStrip = menu;
        return box;
    }

    private void UpdateButtons()
    {
        _btnStartStop.Enabled = !_busy;
        _btnRefresh.Enabled = !_busy;
        _btnSettings.Enabled = !_busy;
    }

    private async void OnStartStopClick(object? sender, EventArgs e) => await StartStopCoreAsync();

    private async void OnSettingsClick(object? sender, EventArgs e)
    {
        using var form = new SettingsForm(_settings);
        if (form.ShowDialog(this) != DialogResult.OK) return;

        _controller.Settings = _settings;
        RefreshPreview();
        UpdateChainLabel();
        Log("配置已保存。");

        if (_lastRunning)
        {
            var answer = MessageBox.Show(
                this,
                "配置已保存。cntlm 当前正在运行，是否立即重启以应用新配置？",
                "CntlmGUI",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (answer == DialogResult.Yes)
            {
                await RestartCoreAsync();
                return;
            }
        }

        _ = RefreshStatusAsync();
    }

    private void OnRefreshClick(object? sender, EventArgs e)
    {
        RefreshPreview();
        UpdateChainLabel();
        _ = RefreshStatusAsync();
    }

    private async void OnTrayExitClick(object? sender, EventArgs e)
    {
        _exiting = true;
        _tray.Visible = false;
        try
        {
            await Task.Run(() => _controller.StopOnExit());
        }
        catch
        {
            // 忽略
        }
        Close();
    }

    private async Task StartStopCoreAsync()
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();

        try
        {
            var status = await Task.Run(() => _controller.GetStatus());
            if (status.Running)
            {
                Log("正在停止 cntlm…");
                await _controller.StopAsync();
                Log("已发送停止请求。");
            }
            else
            {
                Log("正在启动 cntlm…");
                await _controller.StartAsync();
            }
        }
        catch (Exception ex)
        {
            Log("操作失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            await RefreshStatusAsync();
            await Task.Delay(1200);
            await RefreshStatusAsync();
            UpdateButtons();
        }
    }

    private async Task RestartCoreAsync()
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();

        try
        {
            Log("正在重启 cntlm…");
            await _controller.StopAsync();
            await Task.Delay(300);
            await _controller.StartAsync();
        }
        catch (Exception ex)
        {
            Log("重启失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            await RefreshStatusAsync();
            await Task.Delay(1200);
            await RefreshStatusAsync();
            UpdateButtons();
        }
    }

    private void CopyProxyToClipboard()
    {
        var (host, port) = GuiSettings.ParseListen(_settings.Listen);
        var url = $"http://{host}:{port}";
        try
        {
            Clipboard.SetText(url);
            Log($"已复制代理地址：{url}");
        }
        catch (Exception ex)
        {
            Log($"复制代理地址失败：{ex.Message}");
        }
    }

    private async Task RefreshStatusAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var status = await Task.Run(() => _controller.GetStatus());
            ApplyStatus(status);
        }
        catch
        {
            // 状态读取失败时保持现有显示
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyStatus(StatusInfo status)
    {
        _lastRunning = status.Running;
        _statusLabel.Text = status.Running
            ? $"● 运行中（{status.Mode}） —— {status.Detail}"
            : $"○ 未运行（{status.Mode}） —— {status.Detail}";
        _statusLabel.ForeColor = status.Running ? AppTheme.Success : AppTheme.Danger;

        _btnStartStop.Text = status.Running ? "停止" : "启动";
        _trayToggle.Text = status.Running ? "停止" : "启动";
        _tray.Text = status.Running ? "CntlmGUI - 运行中" : "CntlmGUI - 未运行";
        UpdateButtons();
    }

    private void RefreshPreview()
    {
        try
        {
            _configBox.Text = CntlmConfigGenerator.Generate(_settings, maskSecrets: true);
        }
        catch (Exception ex)
        {
            _configBox.Text = "生成配置失败：" + ex.Message;
        }
    }

    private void UpdateChainLabel()
    {
        var (host, port) = GuiSettings.SplitListen(_settings.Listen);
        var listen = $"{host}:{port}";
        var proxies = TextLines.Split(_settings.ProxyList);

        if (!_settings.UseProxy || proxies.Length == 0)
        {
            _chainLabel.Text = $"一级（本机 {listen}） → 直连（未启用二级）";
            return;
        }

        var extra = proxies.Length - 1;
        _chainLabel.Text = $"一级（本机 {listen}） → 二级 {proxies[0]}" + (extra > 0 ? $"（备用 {extra}）" : "");
    }

    private void Log(string message) => _guiQueue.Enqueue($"[{DateTime.Now:HH:mm:ss}] {message}");

    private void FlushLogs()
    {
        AppendQueued(_guiLog, _guiQueue);
        AppendQueued(_cntlmLog, _cntlmQueue);
    }

    private static void AppendQueued(RichTextBox box, ConcurrentQueue<string> queue)
    {
        if (queue.IsEmpty || box.IsDisposed) return;

        var sb = new StringBuilder();
        while (queue.TryDequeue(out var line))
        {
            sb.Append(line);
            sb.Append("\r\n");
        }

        if (sb.Length == 0) return;
        AppendText(box, sb.ToString());
    }

    private static void AppendText(RichTextBox box, string text)
    {
        box.AppendText(text);

        if (box.TextLength > LogLimit)
        {
            try
            {
                var content = box.Text;
                var start = Math.Max(0, content.Length - LogKeep);
                var newline = content.IndexOf('\n', start);
                if (newline >= 0) start = newline + 1;
                box.Text = content[start..];
            }
            catch
            {
                // 忽略
            }
        }

        if (box.SelectionLength > 0) return;

        box.SelectionStart = box.TextLength;
        box.ScrollToCaret();
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("CntlmGUI.App.ico");
            if (stream != null) return new Icon(stream);
        }
        catch
        {
            // 回退到自绘图标
        }

        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(AppTheme.Accent);
            g.FillEllipse(brush, 1, 1, 30, 30);
            using var pen = new Pen(Color.White, 3.5f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, new[]
            {
                new PointF(9, 17),
                new PointF(14, 22),
                new PointF(24, 10),
            });
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern bool HideCaret(IntPtr hWnd);

    private sealed class SelectableLabel : TextBox
    {
        public SelectableLabel()
        {
            ReadOnly = true;
            BorderStyle = BorderStyle.None;
            BackColor = Color.White;
            TabStop = false;
            ShortcutsEnabled = true;
            HideSelection = true;
            Cursor = Cursors.IBeam;
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (IsHandleCreated) HideCaret(Handle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (IsHandleCreated) HideCaret(Handle);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (IsHandleCreated) HideCaret(Handle);
        }
    }

    private sealed class LogTextBox : RichTextBox
    {
        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (IsHandleCreated) HideCaret(Handle);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (IsHandleCreated) HideCaret(Handle);
        }

        protected override void OnSelectionChanged(EventArgs e)
        {
            base.OnSelectionChanged(e);
            if (IsHandleCreated) HideCaret(Handle);
        }
    }
}
