using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;

namespace ModbusLampSimulator;

sealed record Config(string Host = "127.0.0.1", int Port = 502, int UnitId = 1, int GreenCoil = 0, int RedCoil = 1);

public sealed class MainForm : Form
{
    static readonly string ConfigPath = Path.Combine(AppContext.BaseDirectory, "simulator.config.json");
    const int MaxCoil = ModbusTcpServer.RelayCount - 1;

    readonly ModbusTcpServer _server = new();
    readonly TextBox _host = new() { Width = 110 };
    readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, Width = 70 };
    readonly NumericUpDown _unitId = new() { Minimum = 0, Maximum = 255, Width = 55 };
    readonly NumericUpDown _greenCoil = new() { Maximum = MaxCoil, Width = 50 };
    readonly NumericUpDown _redCoil = new() { Maximum = MaxCoil, Width = 50 };
    readonly Button _startStop = new() { Text = "Start", Width = 90 };
    readonly NumericUpDown _delay = new() { Maximum = 10000, Increment = 500, Width = 70 };
    readonly CheckBox _hang = new() { Text = "Module hang (no reply)", AutoSize = true, Margin = new Padding(10, 5, 0, 0) };
    readonly Button _dropConnections = new() { Text = "Drop all connections", AutoSize = true };
    readonly Button _reset = new() { Text = "Reset relays (all OFF)", AutoSize = true };
    readonly Lamp _greenLamp = new() { OnColor = Color.LimeGreen, OffColor = Color.FromArgb(25, 60, 25) };
    readonly Lamp _redLamp = new() { OnColor = Color.Red, OffColor = Color.FromArgb(70, 25, 25) };
    readonly Lamp[] _relays = new Lamp[ModbusTcpServer.RelayCount];
    readonly Label _status = new() { AutoSize = true, Margin = new Padding(6) };
    readonly ListBox _log = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly Label _footer = new() { Text = FooterText(), AutoSize = true, Anchor = AnchorStyles.None, ForeColor = Color.Gray, Font = new Font("Segoe UI", 7.5f) };

    public MainForm()
    {
        Text = "Modbus Lamp Simulator (8-Channel Relay Module)";
        ClientSize = new Size(520, 700);
        MinimumSize = new Size(536, 600);
        StartPosition = FormStartPosition.CenterScreen;

        var config = Group("Server configuration");
        config.Controls.AddRange([Caption("Host"), _host, Caption("Port"), _port, Caption("Unit ID"), _unitId]);
        config.SetFlowBreak(_unitId, true);
        config.Controls.AddRange([Caption("Green lamp on coil"), _greenCoil, Caption("Red lamp on coil"), _redCoil, _startStop]);

        var faults = Group("Fault simulation");
        faults.Controls.AddRange([Caption("Response delay (ms)"), _delay, _hang]);
        faults.SetFlowBreak(_hang, true);
        faults.Controls.AddRange([_dropConnections, _reset]);

        var lamps = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.None };
        lamps.Controls.AddRange([_greenLamp, _redLamp]);

        var relays = Group($"Relays (R1 = coil 0 ... R{ModbusTcpServer.RelayCount} = coil {MaxCoil})");
        for (int i = 0; i < _relays.Length; i++)
        {
            _relays[i] = new Lamp { Text = $"R{i + 1}", Size = new Size(52, 66), OnColor = Color.Orange, OffColor = Color.FromArgb(60, 60, 60) };
            relays.Controls.Add(_relays[i]);
        }

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(6) };
        for (int i = 0; i < 5; i++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(config.Parent!);
        layout.Controls.Add(faults.Parent!);
        layout.Controls.Add(lamps);
        layout.Controls.Add(relays.Parent!);
        layout.Controls.Add(_status);
        layout.Controls.Add(_log);
        layout.Controls.Add(_footer);
        Controls.Add(layout);

        LoadConfig();

        _startStop.Click += (_, _) => ToggleServer();
        _greenCoil.ValueChanged += (_, _) => RefreshLamps();
        _redCoil.ValueChanged += (_, _) => RefreshLamps();
        _delay.ValueChanged += (_, _) =>
        {
            _server.ResponseDelayMs = (int)_delay.Value;
            AddLog($"Response delay = {_delay.Value} ms");
        };
        _hang.CheckedChanged += (_, _) =>
        {
            _server.Hang = _hang.Checked;
            AddLog(_hang.Checked ? "Hang mode ON: requests will not be answered" : "Hang mode OFF");
        };
        _dropConnections.Click += (_, _) => AddLog($"Dropping {_server.DisconnectAll()} client connection(s)");
        _reset.Click += (_, _) =>
        {
            _server.ResetRelays();
            AddLog("All relays reset to OFF");
        };
        _server.Log += msg => OnUiThread(() => AddLog(msg));
        _server.CoilsChanged += () => OnUiThread(RefreshLamps);
        Shown += (_, _) => ToggleServer(); // start right away with the last config
        FormClosing += (_, _) =>
        {
            _server.Stop();
            SaveConfig();
        };

        UpdateUi();
    }

    void ToggleServer()
    {
        if (_server.IsRunning)
        {
            _server.Stop();
            AddLog("Server stopped");
        }
        else
        {
            if (!IPAddress.TryParse(_host.Text.Trim(), out var ip))
            {
                MessageBox.Show(this, "Host must be an IP address, e.g. 127.0.0.1 or 0.0.0.0", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _server.UnitId = (byte)_unitId.Value;
            try
            {
                _server.Start(ip, (int)_port.Value);
            }
            catch (SocketException ex)
            {
                MessageBox.Show(this, $"Failed to listen on {ip}:{_port.Value}\n{ex.Message}", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            SaveConfig();
            AddLog($"Listening on {ip}:{_port.Value}, Unit ID {_unitId.Value}");
        }
        UpdateUi();
    }

    void UpdateUi()
    {
        bool running = _server.IsRunning;
        _host.Enabled = _port.Enabled = _unitId.Enabled = !running;
        _startStop.Text = running ? "Stop" : "Start";
        _status.Text = running
            ? $"● Running  |  {_host.Text.Trim()}:{_port.Value}  |  Unit ID {_unitId.Value}"
            : "○ Stopped";
        _status.ForeColor = running ? Color.Green : Color.Gray;
    }

    void RefreshLamps()
    {
        int green = (int)_greenCoil.Value, red = (int)_redCoil.Value;
        _greenLamp.Text = $"GREEN (R{green + 1} / coil {green})";
        _redLamp.Text = $"RED (R{red + 1} / coil {red})";
        _greenLamp.On = _server.GetCoil(green);
        _redLamp.On = _server.GetCoil(red);
        _greenLamp.Invalidate();
        _redLamp.Invalidate();
        for (int i = 0; i < _relays.Length; i++)
        {
            _relays[i].On = _server.GetCoil(i);
            _relays[i].Invalidate();
        }
    }

    void AddLog(string msg)
    {
        _log.Items.Add($"{DateTime.Now:HH:mm:ss}  {msg}");
        if (_log.Items.Count > 1000) _log.Items.RemoveAt(0);
        _log.TopIndex = _log.Items.Count - 1;
    }

    void OnUiThread(Action action)
    {
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke(action);
    }

    void LoadConfig()
    {
        Config c;
        try { c = JsonSerializer.Deserialize<Config>(File.ReadAllText(ConfigPath)) ?? new Config(); }
        catch { c = new Config(); }
        _host.Text = c.Host;
        _port.Value = Math.Clamp(c.Port, 1, 65535);
        _unitId.Value = Math.Clamp(c.UnitId, 0, 255);
        _greenCoil.Value = Math.Clamp(c.GreenCoil, 0, MaxCoil);
        _redCoil.Value = Math.Clamp(c.RedCoil, 0, MaxCoil);
        RefreshLamps();
    }

    void SaveConfig()
    {
        var c = new Config(_host.Text.Trim(), (int)_port.Value, (int)_unitId.Value,
            (int)_greenCoil.Value, (int)_redCoil.Value);
        try { File.WriteAllText(ConfigPath, JsonSerializer.Serialize(c, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { AddLog($"Failed to save config: {ex.Message}"); }
    }

    static FlowLayoutPanel Group(string title)
    {
        var box = new GroupBox { Text = title, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(6) };
        var flow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        box.Controls.Add(flow);
        return flow;
    }

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(6, 7, 0, 0) };

    static string FooterText()
    {
        var assembly = typeof(MainForm).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "dev";
        string copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";
        return $"{copyright}  ·  MIT License  ·  v{version}";
    }
}

sealed class Lamp : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color OnColor { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color OffColor { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool On { get; set; }

    public Lamp()
    {
        Size = new Size(190, 160);
        DoubleBuffered = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Math.Min(Width, Height - 24) - 8;
        var circle = new Rectangle((Width - d) / 2, 4, d, d);
        using (var brush = new SolidBrush(On ? OnColor : OffColor))
            e.Graphics.FillEllipse(brush, circle);
        using (var pen = new Pen(Color.DimGray, d > 60 ? 3 : 2))
            e.Graphics.DrawEllipse(pen, circle);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, Height - 22, Width, 20), ForeColor,
            TextFormatFlags.HorizontalCenter);
    }
}
