using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace AirBoost;

public sealed class MainForm : Form
{
    private readonly AppSettings _settings;
    private readonly BoostEngine _engine = new();
    private readonly VolumeMaximizer _maximizer = new();
    private readonly System.Windows.Forms.Timer _meterTimer = new() { Interval = 150 };
    private readonly NotifyIcon _tray = new();

    private bool _reallyExit;
    private bool _suppressEvents;
    private List<EndpointInfo> _renderEndpoints = new();
    private List<EndpointInfo> _handsFreeEndpoints = new();

    // ---- status ----
    private readonly Label _statusDevice = new();
    private readonly Label _statusMaster = new();
    private readonly Label _statusAbsolute = new();
    private readonly Label _statusHandsFree = new();

    // ---- step 1 ----
    private readonly CheckBox _fixAbsoluteVolume = new();
    private readonly CheckBox _fixHandsFree = new();
    private readonly CheckBox _fixRestartServices = new();
    private readonly Button _applyFixes = new();
    private readonly Button _undoFixes = new();
    private readonly TextBox _fixLog = new();

    // ---- step 2 ----
    private readonly CheckBox _keepMaxed = new();
    private readonly CheckBox _includeSessions = new();

    // ---- step 3 ----
    private readonly ComboBox _sourceCombo = new();
    private readonly ComboBox _outputCombo = new();
    private readonly TrackBar _gainSlider = new();
    private readonly Label _gainLabel = new();
    private readonly CheckBox _limiter = new();
    private readonly NumericUpDown _latency = new();
    private readonly Button _boostButton = new();
    private readonly ProgressBar _meter = new();
    private readonly Label _meterLabel = new();
    private readonly Label _boostHint = new();

    // ---- footer ----
    private readonly CheckBox _runAtLogin = new();
    private readonly CheckBox _startMinimized = new();

    public MainForm(AppSettings settings, bool startHidden)
    {
        _settings = settings;

        Text = "AirBoost — Bluetooth volume fix for Windows";
        MinimumSize = new Size(800, 700);
        ClientSize = new Size(800, 900);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9f);
        Icon = LoadAppIcon();
        AutoScaleMode = AutoScaleMode.Dpi;

        BuildUi();
        SetupTray();

        _engine.Faulted += OnEngineFaulted;
        _maximizer.Reported += message => BeginInvoke(() => AppendLog(message));
        _meterTimer.Tick += (_, _) => UpdateMeters();
        _meterTimer.Start();

        LoadSettingsIntoUi();
        RefreshDevices();

        if (_settings.KeepVolumesMaxed) StartMaximizer();
        if (_settings.AutoStartBoost) BeginInvoke(() => ToggleBoost(start: true));

        if (startHidden)
        {
            // ShowInTaskbar/WindowState are honoured only once the handle exists.
            BeginInvoke(HideToTray);
        }
    }

    // ------------------------------------------------------------------ UI construction

    private void BuildUi()
    {
        var root = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Padding = new Padding(14),
        };

        root.Controls.Add(BuildHeader());
        root.Controls.Add(BuildStatusBox());
        root.Controls.Add(BuildFixesBox());
        root.Controls.Add(BuildMaxBox());
        root.Controls.Add(BuildBoostBox());
        root.Controls.Add(BuildFooter());

        Controls.Add(root);
    }

    private Control BuildHeader()
    {
        var panel = new Panel { Width = 720, Height = 62, Margin = new Padding(0, 0, 0, 6) };

        panel.Controls.Add(new Label
        {
            Text = "AirPods too quiet on Windows?",
            Font = new Font("Segoe UI Semibold", 14f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(0, 0),
        });

        panel.Controls.Add(new Label
        {
            Text = "Work down the three steps. Step 1 fixes the cause and is usually enough on its own; "
                 + "step 3 is a real amplifier for when it is not.",
            AutoSize = false,
            Size = new Size(700, 34),
            Location = new Point(0, 26),
            ForeColor = SystemColors.GrayText,
        });

        return panel;
    }

    private Control BuildStatusBox()
    {
        var box = NewGroup("Current state", 150);

        _statusDevice.Location = new Point(14, 26);
        _statusMaster.Location = new Point(14, 50);
        _statusAbsolute.Location = new Point(14, 74);
        _statusHandsFree.Location = new Point(14, 98);

        foreach (var label in new[] { _statusDevice, _statusMaster, _statusAbsolute, _statusHandsFree })
        {
            label.AutoSize = false;
            label.Size = new Size(560, 22);
            box.Controls.Add(label);
        }

        var refresh = new Button { Text = "Refresh", Location = new Point(590, 24), Width = 110 };
        refresh.Click += (_, _) => RefreshDevices();
        box.Controls.Add(refresh);

        var sound = new Button { Text = "Sound panel", Location = new Point(590, 58), Width = 110 };
        sound.Click += (_, _) => BluetoothFixes.OpenSoundControlPanel();
        box.Controls.Add(sound);

        return box;
    }

    private Control BuildFixesBox()
    {
        var box = NewGroup("Step 1 · Windows Bluetooth fixes  (needs administrator, once)", 262);

        _fixAbsoluteVolume.Text = "Turn off Bluetooth absolute volume — the actual fix for the low ceiling";
        _fixAbsoluteVolume.Location = new Point(14, 26);
        _fixAbsoluteVolume.AutoSize = true;
        _fixAbsoluteVolume.Checked = true;

        var absoluteHelp = new Label
        {
            Text = "Windows maps its own slider onto the headset's AVRCP volume scale, and on AirPods the "
                 + "top of that scale lands well short of full output. With it off Windows sends full-scale "
                 + "audio and the AirPods stay at their own level.",
            Location = new Point(34, 48),
            Size = new Size(680, 46),
            ForeColor = SystemColors.GrayText,
        };

        _fixHandsFree.Text = "Disable the \"Hands-Free AG Audio\" endpoint — keeps the link on stereo A2DP";
        _fixHandsFree.Location = new Point(14, 98);
        _fixHandsFree.AutoSize = true;

        var handsFreeHelp = new Label
        {
            Text = "The moment anything opens the AirPods microphone, Windows drops to the headset profile: "
                 + "quiet, mono, and 8–16 kHz. Removing that endpoint stops the switch from happening.",
            Location = new Point(34, 120),
            Size = new Size(680, 34),
            ForeColor = SystemColors.GrayText,
        };

        _fixRestartServices.Text = "Restart the Bluetooth and audio services afterwards (otherwise reboot to apply)";
        _fixRestartServices.Location = new Point(14, 158);
        _fixRestartServices.AutoSize = true;
        _fixRestartServices.Checked = true;

        _applyFixes.Text = "Apply fixes";
        _applyFixes.Location = new Point(14, 186);
        _applyFixes.Size = new Size(140, 30);
        _applyFixes.Click += (_, _) => ApplyFixes(revert: false);

        _undoFixes.Text = "Undo fixes";
        _undoFixes.Location = new Point(164, 186);
        _undoFixes.Size = new Size(140, 30);
        _undoFixes.Click += (_, _) => ApplyFixes(revert: true);

        var shieldNote = new Label
        {
            Text = "🛡 Windows will ask for permission — AirBoost only elevates for this step.",
            Location = new Point(316, 193),
            Size = new Size(400, 20),
            ForeColor = SystemColors.GrayText,
        };

        _fixLog.Location = new Point(14, 222);
        _fixLog.Size = new Size(700, 28);
        _fixLog.Multiline = true;
        _fixLog.ReadOnly = true;
        _fixLog.ScrollBars = ScrollBars.Vertical;
        _fixLog.BackColor = SystemColors.Window;

        box.Controls.AddRange(new Control[]
        {
            _fixAbsoluteVolume, absoluteHelp, _fixHandsFree, handsFreeHelp,
            _fixRestartServices, _applyFixes, _undoFixes, shieldNote, _fixLog,
        });

        return box;
    }

    private Control BuildMaxBox()
    {
        var box = NewGroup("Step 2 · Stop anything from throwing away headroom", 112);

        _keepMaxed.Text = "Hold the master volume at 100% and unmute it";
        _keepMaxed.Location = new Point(14, 26);
        _keepMaxed.AutoSize = true;
        _keepMaxed.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.KeepVolumesMaxed = _keepMaxed.Checked;
            _includeSessions.Enabled = _keepMaxed.Checked;
            if (_keepMaxed.Checked) StartMaximizer(); else _maximizer.Stop();
            _settings.Save();
        };

        _includeSessions.Text = "…and every per-app volume in the volume mixer";
        _includeSessions.Location = new Point(34, 50);
        _includeSessions.AutoSize = true;
        _includeSessions.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.IncludeAppVolumes = _includeSessions.Checked;
            if (_keepMaxed.Checked) StartMaximizer();
            _settings.Save();
        };

        var now = new Button { Text = "Max out now", Location = new Point(14, 74), Size = new Size(140, 28) };
        now.Click += (_, _) =>
        {
            StartMaximizerOnce();
            AppendLog("Master and per-app volumes set to 100%.");
            RefreshStatusLabels();
        };

        box.Controls.AddRange(new Control[] { _keepMaxed, _includeSessions, now });
        return box;
    }

    private Control BuildBoostBox()
    {
        var box = NewGroup("Step 3 · Extra boost — a real amplifier in front of the headphones", 300);

        var explain = new Label
        {
            Text = "AirBoost captures what Windows plays into one device, amplifies it, and plays the result "
                 + "into another. The two must be different devices: Windows plays into the first one, you "
                 + "listen on the second. Set the first one's volume to 0 so nothing comes out of it.",
            Location = new Point(14, 24),
            Size = new Size(700, 46),
            ForeColor = SystemColors.GrayText,
        };

        box.Controls.Add(new Label { Text = "Windows plays into", Location = new Point(14, 76), AutoSize = true });
        _sourceCombo.Location = new Point(160, 72);
        _sourceCombo.Size = new Size(554, 24);
        _sourceCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _sourceCombo.SelectedIndexChanged += (_, _) => OnDeviceSelectionChanged();

        box.Controls.Add(new Label { Text = "You listen on", Location = new Point(14, 110), AutoSize = true });
        _outputCombo.Location = new Point(160, 106);
        _outputCombo.Size = new Size(554, 24);
        _outputCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _outputCombo.SelectedIndexChanged += (_, _) => OnDeviceSelectionChanged();

        _boostHint.Location = new Point(160, 134);
        _boostHint.Size = new Size(554, 34);
        _boostHint.ForeColor = SystemColors.GrayText;

        box.Controls.Add(new Label { Text = "Boost", Location = new Point(14, 176), AutoSize = true });
        _gainSlider.Location = new Point(160, 170);
        _gainSlider.Size = new Size(430, 45);
        _gainSlider.Minimum = 0;
        _gainSlider.Maximum = 240;      // 0.1 dB per step, 0 … +24 dB
        _gainSlider.TickFrequency = 30;
        _gainSlider.LargeChange = 10;
        _gainSlider.SmallChange = 5;
        _gainSlider.ValueChanged += (_, _) => OnGainChanged();

        _gainLabel.Location = new Point(600, 176);
        _gainLabel.Size = new Size(114, 22);
        _gainLabel.Font = new Font("Consolas", 11f, FontStyle.Bold);

        _limiter.Text = "Limiter (stops the extra gain from clipping — leave this on)";
        _limiter.Location = new Point(160, 208);
        _limiter.AutoSize = true;
        _limiter.Checked = true;
        _limiter.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.LimiterEnabled = _limiter.Checked;
            _engine.LimiterEnabled = _limiter.Checked;
            _settings.Save();
        };

        box.Controls.Add(new Label { Text = "Latency (ms)", Location = new Point(14, 236), AutoSize = true });
        _latency.Location = new Point(160, 232);
        _latency.Size = new Size(80, 24);
        _latency.Minimum = 30;
        _latency.Maximum = 400;
        _latency.Increment = 10;
        _latency.Value = 90;
        _latency.ValueChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.LatencyMs = (int)_latency.Value;
            _settings.Save();
        };

        _boostButton.Text = "Start boost";
        _boostButton.Location = new Point(260, 231);
        _boostButton.Size = new Size(140, 30);
        _boostButton.Click += (_, _) => ToggleBoost(!_engine.IsRunning);

        _meter.Location = new Point(414, 236);
        _meter.Size = new Size(180, 18);
        _meter.Maximum = 100;

        _meterLabel.Location = new Point(600, 236);
        _meterLabel.Size = new Size(114, 20);
        _meterLabel.ForeColor = SystemColors.GrayText;

        box.Controls.AddRange(new Control[]
        {
            explain, _sourceCombo, _outputCombo, _boostHint, _gainSlider, _gainLabel,
            _limiter, _latency, _boostButton, _meter, _meterLabel,
        });

        return box;
    }

    private Control BuildFooter()
    {
        var box = NewGroup("Options", 106);

        _runAtLogin.Text = "Start AirBoost when I sign in";
        _runAtLogin.Location = new Point(14, 24);
        _runAtLogin.AutoSize = true;
        _runAtLogin.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            AppSettings.RunAtLogin = _runAtLogin.Checked;
        };

        _startMinimized.Text = "Start minimised to the notification area";
        _startMinimized.Location = new Point(14, 48);
        _startMinimized.AutoSize = true;
        _startMinimized.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents) return;
            _settings.StartMinimized = _startMinimized.Checked;
            _settings.Save();
        };

        box.Controls.Add(new Label
        {
            Text = "Hotkeys: Ctrl+Alt+↑ / ↓ change the boost, Ctrl+Alt+B turns it on and off. "
                 + "Closing the window keeps AirBoost running in the tray.",
            Location = new Point(14, 74),
            Size = new Size(700, 20),
            ForeColor = SystemColors.GrayText,
        });

        box.Controls.AddRange(new Control[] { _runAtLogin, _startMinimized });
        return box;
    }

    private static GroupBox NewGroup(string title, int height) => new()
    {
        Text = title,
        Width = 730,
        Height = height,
        Margin = new Padding(0, 0, 0, 12),
    };

    // ------------------------------------------------------------------ state / refresh

    private void LoadSettingsIntoUi()
    {
        _suppressEvents = true;

        _gainSlider.Value = Math.Clamp((int)Math.Round(_settings.GainDb * 10), _gainSlider.Minimum, _gainSlider.Maximum);
        _limiter.Checked = _settings.LimiterEnabled;
        _latency.Value = Math.Clamp(_settings.LatencyMs, (int)_latency.Minimum, (int)_latency.Maximum);
        _keepMaxed.Checked = _settings.KeepVolumesMaxed;
        _includeSessions.Checked = _settings.IncludeAppVolumes;
        _includeSessions.Enabled = _keepMaxed.Checked;
        _startMinimized.Checked = _settings.StartMinimized;
        _runAtLogin.Checked = AppSettings.RunAtLogin;

        _suppressEvents = false;

        UpdateGainLabel();
    }

    private void RefreshDevices()
    {
        _renderEndpoints = AudioDevices.ListRenderEndpoints(includeInactive: true);

        var handsFree = new List<EndpointInfo>();
        handsFree.AddRange(_renderEndpoints.Where(e => e.IsHandsFree));
        try { handsFree.AddRange(AudioDevices.ListEndpoints(DataFlow.Capture, includeInactive: true).Where(e => e.IsHandsFree)); }
        catch (Exception) { /* capture side is optional */ }
        _handsFreeEndpoints = handsFree;

        var active = _renderEndpoints.Where(e => e.State == DeviceState.Active).ToList();

        _suppressEvents = true;
        FillCombo(_sourceCombo, active, _settings.SourceDeviceId, preferDefault: true);
        FillCombo(_outputCombo, active, _settings.OutputDeviceId, preferDefault: false);
        _suppressEvents = false;

        // Default the output to the headphones and the source to something else.
        if (_settings.OutputDeviceId is null)
        {
            var headphones = AudioDevices.GuessHeadphones(active);
            if (headphones is not null) SelectById(_outputCombo, headphones.Id);
        }
        if (_settings.SourceDeviceId is null)
        {
            var outputId = Selected(_outputCombo)?.Id;
            var cable = active.FirstOrDefault(e => e.IsVirtualCable && e.Id != outputId)
                     ?? active.FirstOrDefault(e => e.Id != outputId && !e.IsBluetooth);
            if (cable is not null) SelectById(_sourceCombo, cable.Id);
        }

        _fixHandsFree.Enabled = _handsFreeEndpoints.Count > 0;
        if (_handsFreeEndpoints.Count == 0) _fixHandsFree.Checked = false;

        RefreshStatusLabels();
        OnDeviceSelectionChanged();
    }

    private void RefreshStatusLabels()
    {
        var listening = Selected(_outputCombo)
            ?? AudioDevices.GuessHeadphones(_renderEndpoints.Where(e => e.State == DeviceState.Active));

        _statusDevice.Text = listening is null
            ? "Playback device:  none found"
            : $"Playback device:  {listening.Name}";

        int? master = listening is null ? null : VolumeMaximizer.ReadMasterPercent(listening.Id);
        _statusMaster.Text = master is null
            ? "Master volume:  unknown"
            : $"Master volume:  {master}%" + (master < 100 ? "   ← there is headroom left on the slider" : "");

        bool? absolute = BluetoothFixes.ReadAbsoluteVolumeDisabled();
        _statusAbsolute.Text = absolute switch
        {
            true => "Absolute volume:  disabled  ✔  (the fix is in place)",
            false => "Absolute volume:  enabled  ✖  (this is what caps the volume)",
            null => "Absolute volume:  not set  ✖  (Windows default — this is what caps the volume)",
        };

        int disabledHandsFree = _handsFreeEndpoints.Count(e => e.State != DeviceState.Active);
        _statusHandsFree.Text = _handsFreeEndpoints.Count == 0
            ? "Hands-free endpoint:  none present  ✔"
            : $"Hands-free endpoint:  {_handsFreeEndpoints.Count} found, {disabledHandsFree} disabled";
    }

    private void FillCombo(ComboBox combo, List<EndpointInfo> endpoints, string? preferredId, bool preferDefault)
    {
        string? keep = preferredId ?? Selected(combo)?.Id;

        combo.Items.Clear();
        foreach (var endpoint in endpoints) combo.Items.Add(endpoint);

        if (keep is not null && SelectById(combo, keep)) return;
        if (preferDefault)
        {
            var def = endpoints.FirstOrDefault(e => e.IsDefault);
            if (def is not null && SelectById(combo, def.Id)) return;
        }
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private static bool SelectById(ComboBox combo, string id)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is EndpointInfo e && e.Id == id)
            {
                combo.SelectedIndex = i;
                return true;
            }
        }
        return false;
    }

    private static EndpointInfo? Selected(ComboBox combo) => combo.SelectedItem as EndpointInfo;

    private void OnDeviceSelectionChanged()
    {
        var source = Selected(_sourceCombo);
        var output = Selected(_outputCombo);

        if (!_suppressEvents)
        {
            _settings.SourceDeviceId = source?.Id;
            _settings.OutputDeviceId = output?.Id;
            _settings.Save();
        }

        bool same = source is not null && output is not null && source.Id == output.Id;
        _boostButton.Enabled = source is not null && output is not null && !same;

        if (same)
        {
            _boostHint.Text = "⚠ Pick two different devices. Capturing and playing the same device feeds back on itself.";
        }
        else if (source is null || output is null)
        {
            _boostHint.Text = "Pick a device on each row.";
        }
        else if (source.IsVirtualCable)
        {
            _boostHint.Text = $"Good: \"{source.Name}\" is a virtual cable, so nothing plays out of it. "
                            + "Make it the Windows default output and listen on the row below.";
        }
        else
        {
            _boostHint.Text = $"Make \"{source.Name}\" the Windows default output and set its volume to 0, "
                            + $"then listen on \"{output.Name}\". A virtual audio cable does this cleanly — see the README.";
        }

        RefreshStatusLabels();
    }

    private void OnGainChanged()
    {
        UpdateGainLabel();
        _engine.GainDb = GainDb;
        if (_suppressEvents) return;
        _settings.GainDb = GainDb;
        _settings.Save();
    }

    private float GainDb => _gainSlider.Value / 10f;

    private void UpdateGainLabel() => _gainLabel.Text = $"+{GainDb:0.0} dB";

    // ------------------------------------------------------------------ actions

    private void ApplyFixes(bool revert)
    {
        var job = new FixJob
        {
            SetAbsoluteVolumeDisabled = _fixAbsoluteVolume.Checked ? !revert : null,
            RestartBluetoothService = _fixRestartServices.Checked,
            RestartAudioService = _fixRestartServices.Checked && _fixHandsFree.Checked,
        };

        if (_fixHandsFree.Checked)
        {
            foreach (var endpoint in _handsFreeEndpoints)
            {
                job.Endpoints.Add(new EndpointToggle
                {
                    Flow = FlowOf(endpoint),
                    Guid = AudioDevices.EndpointGuid(endpoint.Id),
                    Name = endpoint.Name,
                    Enable = revert,
                });
            }
        }

        if (job.SetAbsoluteVolumeDisabled is null && job.Endpoints.Count == 0)
        {
            AppendLog("Nothing selected — tick a fix first.");
            return;
        }

        UseWaitCursor = true;
        var result = BluetoothFixes.RunElevated(job);
        UseWaitCursor = false;

        if (result is null)
        {
            AppendLog("Cancelled at the Windows permission prompt — nothing was changed.");
            return;
        }

        foreach (var line in result.Log) AppendLog(line);
        foreach (var warning in result.Warnings) AppendLog("⚠ " + warning);
        if (!result.Success && result.Error is not null) AppendLog("✖ " + result.Error);

        if (result.Success)
        {
            AppendLog(revert
                ? "Reverted. Disconnect and reconnect your AirPods."
                : "Done. Disconnect and reconnect your AirPods, then play something — it should be much louder.");
        }

        if (result.Warnings.Count > 0)
        {
            MessageBox.Show(this,
                string.Join(Environment.NewLine + Environment.NewLine, result.Warnings)
                + Environment.NewLine + Environment.NewLine
                + "Everything else was applied.",
                "AirBoost — some changes need the Sound panel",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        RefreshDevices();
    }

    /// <summary>Endpoint ids carry the data flow in their device-path half: {0.0.0…} render, {0.0.1…} capture.</summary>
    private static string FlowOf(EndpointInfo endpoint)
        => endpoint.Id.StartsWith("{0.0.1", StringComparison.Ordinal) ? "Capture" : "Render";

    private void StartMaximizer()
    {
        var output = Selected(_outputCombo);
        if (output is null) return;
        _maximizer.Start(output.Id, _includeSessions.Checked);
    }

    private void StartMaximizerOnce()
    {
        var output = Selected(_outputCombo);
        if (output is null) return;
        if (!_maximizer.IsRunning) _maximizer.Start(output.Id, _includeSessions.Checked);
        else _maximizer.ApplyOnce();
        if (!_keepMaxed.Checked) _maximizer.Stop();
    }

    private void ToggleBoost(bool start)
    {
        if (!start)
        {
            _engine.Stop();
            _boostButton.Text = "Start boost";
            _meter.Value = 0;
            _meterLabel.Text = "";
            UpdateTrayText();
            return;
        }

        var source = Selected(_sourceCombo);
        var output = Selected(_outputCombo);
        if (source is null || output is null) return;

        try
        {
            _engine.Start(source.Id, output.Id, GainDb, _limiter.Checked, (int)_latency.Value);
            _boostButton.Text = "Stop boost";
            AppendLog($"Boosting {source.Name} → {output.Name} at +{GainDb:0.0} dB.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "AirBoost — could not start the boost",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _boostButton.Text = "Start boost";
        }

        UpdateTrayText();
    }

    private void OnEngineFaulted(string message)
    {
        BeginInvoke(() =>
        {
            _boostButton.Text = "Start boost";
            AppendLog("Boost stopped: " + message);
            UpdateTrayText();
        });
    }

    private void UpdateMeters()
    {
        if (!_engine.IsRunning) return;

        float peak = _engine.ReadPeak();
        double db = peak > 0 ? 20 * Math.Log10(peak) : -60;
        int percent = (int)Math.Clamp((db + 60) / 60 * 100, 0, 100);
        _meter.Value = percent;

        float reduction = _engine.GainReductionDb;
        _meterLabel.Text = reduction < -0.2f
            ? $"{db,5:0.0} dB · lim {reduction:0.0}"
            : $"{db,5:0.0} dBFS";
    }

    private void AppendLog(string message)
    {
        if (_fixLog.TextLength > 0) _fixLog.AppendText(Environment.NewLine);
        _fixLog.AppendText(message);
        _fixLog.SelectionStart = _fixLog.TextLength;
        _fixLog.ScrollToCaret();
    }

    // ------------------------------------------------------------------ tray + hotkeys

    private void SetupTray()
    {
        _tray.Icon = Icon;
        _tray.Visible = true;
        _tray.Text = "AirBoost";
        _tray.DoubleClick += (_, _) => ShowFromTray();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open AirBoost", null, (_, _) => ShowFromTray());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Boost on / off", null, (_, _) => ToggleBoost(!_engine.IsRunning));
        menu.Items.Add("Boost +1 dB", null, (_, _) => NudgeGain(+10));
        menu.Items.Add("Boost −1 dB", null, (_, _) => NudgeGain(-10));
        menu.Items.Add("Max out Windows volumes", null, (_, _) => StartMaximizerOnce());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => { _reallyExit = true; Close(); });
        _tray.ContextMenuStrip = menu;
    }

    private void UpdateTrayText()
        => _tray.Text = _engine.IsRunning ? $"AirBoost — +{GainDb:0.0} dB" : "AirBoost — idle";

    private void NudgeGain(int deltaTicks)
    {
        _gainSlider.Value = Math.Clamp(_gainSlider.Value + deltaTicks, _gainSlider.Minimum, _gainSlider.Maximum);
        UpdateTrayText();
        if (_engine.IsRunning) _tray.ShowBalloonTip(600, "AirBoost", $"Boost +{GainDb:0.0} dB", ToolTipIcon.None);
    }

    private void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
    }

    private void ShowFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            _tray.ShowBalloonTip(2500, "AirBoost is still running",
                "The boost keeps working. Right-click this icon to change it or exit.", ToolTipIcon.Info);
            return;
        }

        _settings.Save();
        _meterTimer.Stop();
        _engine.Stop();
        _maximizer.Stop();
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            UnregisterHotkeys();
            _meterTimer.Dispose();
            _engine.Dispose();
            _maximizer.Dispose();
            _tray.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotkeys();
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            string exe = Environment.ProcessPath ?? Application.ExecutablePath;
            return Icon.ExtractAssociatedIcon(exe) ?? SystemIcons.Application;
        }
        catch (Exception)
        {
            return SystemIcons.Application;
        }
    }

    // ---- global hotkeys ----

    private const int WmHotkey = 0x0312;
    private const int HotkeyGainUp = 0xA100;
    private const int HotkeyGainDown = 0xA101;
    private const int HotkeyToggle = 0xA102;
    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModNoRepeat = 0x4000;
    private const uint VkUp = 0x26, VkDown = 0x28, VkB = 0x42;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void RegisterHotkeys()
    {
        uint modifiers = ModControl | ModAlt | ModNoRepeat;
        RegisterHotKey(Handle, HotkeyGainUp, modifiers, VkUp);
        RegisterHotKey(Handle, HotkeyGainDown, modifiers, VkDown);
        RegisterHotKey(Handle, HotkeyToggle, modifiers, VkB);
    }

    private void UnregisterHotkeys()
    {
        if (!IsHandleCreated) return;
        UnregisterHotKey(Handle, HotkeyGainUp);
        UnregisterHotKey(Handle, HotkeyGainDown);
        UnregisterHotKey(Handle, HotkeyToggle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey)
        {
            switch (m.WParam.ToInt32())
            {
                case HotkeyGainUp: NudgeGain(+10); break;
                case HotkeyGainDown: NudgeGain(-10); break;
                case HotkeyToggle: ToggleBoost(!_engine.IsRunning); break;
            }
        }
        else if (m.Msg == SingleInstance.ShowMessage && SingleInstance.ShowMessage != 0)
        {
            ShowFromTray();
        }

        base.WndProc(ref m);
    }
}
