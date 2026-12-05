using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SmpHairAuto;

/// <summary>One hair baked into an NPC's face (no mesh of it exists anywhere), as a row of the Include / Exclude lists.</summary>
public sealed class BakedItem : INotifyPropertyChanged
{
    public string Key { get; init; } = "";
    public string Npc { get; init; } = "";
    public string Hair { get; init; } = "";
    public string Origin { get; init; } = "";
    public string Model { get; init; } = "";
    public string Status { get; init; } = "";
    public bool Locked { get; init; }
    public bool DefaultInclude { get; init; }

    private string _result = "";
    /// <summary>Outcome of the last run (converted / skipped / error ...).</summary>
    public string Result { get => _result; set { _result = value; PropertyChanged?.Invoke(this, new(nameof(Result))); } }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>One row of the engine's baked-scan report.</summary>
public sealed class BakedScanRow
{
    public string Key { get; set; } = "";
    public string Npc { get; set; } = "";
    public string Hair { get; set; } = "";
    public string Origin { get; set; } = "";
    public string Model { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Locked { get; set; }
    public bool DefaultInclude { get; set; }
}

/// <summary>
/// The window for hair that is baked into an NPC's face but exists as no mesh anywhere (the main scan cannot see it). Same Include / Exclude lists as
/// the main window: Scan finds the baked hairs, Convert cuts the included ones out of their NPCs' faces, converts them to SMP and bakes them back,
/// and writes SMPHairAutoBakedOverrides.esp into the output mod. Everything is done by smp-hair-tool.exe, as in the main window.
/// </summary>
public sealed class BakedWindow : Window
{
    private readonly Settings _settings;
    private readonly Func<List<string>> _sourceArgs;
    private readonly Func<List<string>> _convertArgs;
    private readonly string _engine;
    private readonly string _reports;
    private readonly ObservableCollection<BakedItem> _include = [];
    private readonly ObservableCollection<BakedItem> _exclude = [];
    private readonly DataGrid _includeGrid = NewGrid(), _excludeGrid = NewGrid();
    private readonly TextBox _search = new() { Width = 320 };
    private readonly TextBlock _counts = new() { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.DimGray };
    private readonly CheckBox _short = new() { Content = "Convert short hairs", Margin = new Thickness(0, 0, 16, 0), ToolTip = "Off: short hair (under 30 units, rigged strand by strand) is skipped, except hairs you moved to Include by hand. Short-hair results may need the weights fine-tuned in Outfit Studio." };
    private readonly CheckBox _stress = new() { Content = "Run stress test (short hair)", Margin = new Thickness(0, 0, 16, 0) };
    private readonly CheckBox _cores = new() { Content = "Use all CPU cores (parallel)", Margin = new Thickness(0, 0, 16, 0), ToolTip = "Converts one hair per CPU core at the same time. The PC can become sluggish until it finishes." };
    private readonly Button _scanButton = new() { Content = "Scan for baked hairs", FontWeight = FontWeights.SemiBold };
    private readonly Button _convertButton = new() { Content = "Convert included", FontWeight = FontWeights.SemiBold, IsEnabled = false };
    private readonly Button _cancelButton = new() { Content = "Cancel", IsEnabled = false };
    private readonly ProgressBar _progress = new() { Height = 18, Minimum = 0, Maximum = 1 };
    private readonly TextBlock _progressText = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
    private readonly TextBox _log = new() { IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0) };
    private Process? _running;

    private static DataGrid NewGrid() => new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.None, AlternatingRowBackground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF6, 0xF7, 0xF9)),
    };

    public BakedWindow(Settings settings, Func<List<string>> sourceArgs, Func<List<string>> convertArgs, string engine, string reportsDir)
    {
        _settings = settings; _sourceArgs = sourceArgs; _convertArgs = convertArgs; _engine = engine; _reports = reportsDir;
        Title = $"SMP Hair Auto {MainWindow.Version} - baked hairs";
        Width = 1200; Height = 820; MinWidth = 900; MinHeight = 560;
        _short.IsChecked = settings.BakedConvertShort; _stress.IsChecked = settings.BakedStress; _cores.IsChecked = settings.BakedParallel;

        var root = new DockPanel { Margin = new Thickness(10) };
        var head = new TextBlock
        {
            Text = "Some NPC hair is baked into the NPC's face file and has no hair mesh anywhere (the head part points at a NIF that is in no mod, no archive and no game folder), so " +
                   "the main scan never finds it. Scan finds those hairs through the NPCs' head parts and faces. Convert cuts each included hair out of its own NPC's face, " +
                   "converts it to SMP and bakes it back into that face (every NPC gets its own copy), and writes SMPHairAutoBakedOverrides.esp. " +
                   "Put the output mod BELOW your NPC and hair mods, and enable SMPHairAutoBakedOverrides.esp last in the load order.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        };
        var warn = new TextBlock
        {
            Text = "WARNING: THIS FEATURE IS VERY EXPERIMENTAL AND MAY HAVE UNPREDICTABLE RESULTS.",
            FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
        };
        DockPanel.SetDock(warn, Dock.Top); root.Children.Add(warn);
        DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _scanButton, _convertButton, _cancelButton }) { b.Padding = new Thickness(10, 3, 10, 3); b.Margin = new Thickness(4, 0, 0, 0); buttons.Children.Add(b); }
        DockPanel.SetDock(buttons, Dock.Right); bar.Children.Add(buttons);
        var options = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        options.Children.Add(_short); options.Children.Add(_stress); options.Children.Add(_cores);
        bar.Children.Add(options);
        DockPanel.SetDock(bar, Dock.Top); root.Children.Add(bar);

        var progress = new Grid { Height = 190 };
        progress.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        progress.RowDefinitions.Add(new RowDefinition());
        var pg = new Grid(); pg.Children.Add(_progress); pg.Children.Add(_progressText);
        progress.Children.Add(pg);
        Grid.SetRow(_log, 1); progress.Children.Add(_log);
        DockPanel.SetDock(progress, Dock.Bottom); root.Children.Add(progress);

        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        searchRow.Children.Add(new TextBlock { Text = "Search", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        searchRow.Children.Add(_search); searchRow.Children.Add(_counts);
        DockPanel.SetDock(searchRow, Dock.Top); root.Children.Add(searchRow);

        var lists = new Grid();
        lists.ColumnDefinitions.Add(new ColumnDefinition()); lists.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); lists.ColumnDefinitions.Add(new ColumnDefinition());
        lists.Children.Add(ListPanel("Include (will be converted)", _includeGrid, "Status"));
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var toExclude = new Button { Content = "Exclude →", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 8) };
        var toInclude = new Button { Content = "← Include", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 0, 24) };
        var reset = new Button { Content = "Reset to defaults", FontSize = 11, Padding = new Thickness(10, 3, 10, 3) };
        mid.Children.Add(toExclude); mid.Children.Add(toInclude); mid.Children.Add(reset);
        Grid.SetColumn(mid, 1); lists.Children.Add(mid);
        var right = ListPanel("Exclude (left alone)", _excludeGrid, "Why");
        Grid.SetColumn(right, 2); lists.Children.Add(right);
        root.Children.Add(lists);
        Content = root;

        _includeGrid.ItemsSource = _include; _excludeGrid.ItemsSource = _exclude;
        CollectionViewSource.GetDefaultView(_include).Filter = Matches;
        CollectionViewSource.GetDefaultView(_exclude).Filter = Matches;
        _search.TextChanged += (_, _) => { CollectionViewSource.GetDefaultView(_include).Refresh(); CollectionViewSource.GetDefaultView(_exclude).Refresh(); };
        toExclude.Click += (_, _) => Move(_includeGrid.SelectedItems.Cast<BakedItem>(), include: false);
        toInclude.Click += (_, _) => Move(_excludeGrid.SelectedItems.Cast<BakedItem>(), include: true);
        _includeGrid.MouseDoubleClick += (_, _) => Move(_includeGrid.SelectedItems.Cast<BakedItem>(), include: false);
        _excludeGrid.MouseDoubleClick += (_, _) => Move(_excludeGrid.SelectedItems.Cast<BakedItem>(), include: true);
        reset.Click += (_, _) => Reset();
        _scanButton.Click += async (_, _) => await Scan();
        _convertButton.Click += async (_, _) => await ConvertIncluded();
        _cancelButton.Click += (_, _) =>
        {
            try { _running?.StandardInput.WriteLine("cancel"); Append("Cancelling after the current hair..."); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        };
        _short.Click += (_, _) =>
        {
            if (_short.IsChecked != true) return;
            if (MessageBox.Show(this, "Short hairs (under 30 units, rigged strand by strand) will be converted too.\n\nShort hairs are a known weak spot: their results may need the weights fine-tuned by hand in Outfit Studio.\n\nConvert short hairs?",
                    "SMP Hair Auto", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) _short.IsChecked = false;
        };
        _cores.Click += (_, _) =>
        {
            if (_cores.IsChecked != true) return;
            if (MessageBox.Show(this, $"Parallel conversion uses all {Environment.ProcessorCount} CPU cores, one hair per core.\n\nWARNING: your PC can become sluggish or unusable until the conversion finishes.\n\nUse all CPU cores?",
                    "SMP Hair Auto", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) _cores.IsChecked = false;
        };
        Closing += Window_Closing;
        UpdateCounts();
    }

    private static DockPanel ListPanel(string title, DataGrid grid, string statusHeader)
    {
        var p = new DockPanel();
        var t = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(t, Dock.Top); p.Children.Add(t);
        grid.Columns.Add(new DataGridTextColumn { Header = "NPC", Binding = new Binding(nameof(BakedItem.Npc)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Hair", Binding = new Binding(nameof(BakedItem.Hair)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Mod / plugin", Binding = new Binding(nameof(BakedItem.Origin)), Width = new DataGridLength(1.5, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = statusHeader, Binding = new Binding(nameof(BakedItem.Status)), Width = new DataGridLength(2.5, DataGridLengthUnitType.Star) });
        if (statusHeader == "Status") grid.Columns.Add(new DataGridTextColumn { Header = "Last run", Binding = new Binding(nameof(BakedItem.Result)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        p.Children.Add(grid);
        return p;
    }

    private bool Matches(object o)
    {
        string q = _search.Text.Trim();
        return q.Length == 0 || o is BakedItem h && (h.Npc.Contains(q, StringComparison.OrdinalIgnoreCase) || h.Hair.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                                      h.Origin.Contains(q, StringComparison.OrdinalIgnoreCase) || h.Status.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateCounts()
    {
        _counts.Text = $"{_include.Count} included, {_exclude.Count} excluded";
        _convertButton.IsEnabled = _running == null && _include.Count > 0;
    }

    private void Move(IEnumerable<BakedItem> items, bool include)
    {
        int locked = 0;
        foreach (var h in items.ToList())
        {
            if (include && h.Locked) { locked++; continue; }
            (include ? _exclude : _include).Remove(h);
            (include ? _include : _exclude).Add(h);
            if (include == h.DefaultInclude) _settings.BakedManual.Remove(h.Key); else _settings.BakedManual[h.Key] = include;
        }
        if (locked > 0) MessageBox.Show(this, $"{locked} hair(s) cannot be converted (see the reason in the Exclude list) and stay excluded.", "SMP Hair Auto");
        UpdateCounts();
    }

    private void Reset()
    {
        _settings.BakedManual.Clear();
        var all = _include.Concat(_exclude).ToList();
        _include.Clear(); _exclude.Clear();
        foreach (var h in all.OrderBy(h => h.Npc, StringComparer.OrdinalIgnoreCase).ThenBy(h => h.Hair, StringComparer.OrdinalIgnoreCase)) (h.DefaultInclude ? _include : _exclude).Add(h);
        UpdateCounts();
    }

    private async Task Scan()
    {
        Directory.CreateDirectory(_reports);
        string json = Path.Combine(_reports, "gui-baked-scan.json");
        var args = new List<string> { "baked-scan", "--progress" };
        args.AddRange(_sourceArgs());
        args.Add("--out"); args.Add(json);
        SetBusy(true, "Scanning for baked hairs...");
        _progress.IsIndeterminate = true;
        int code = await RunEngine(args, ev =>
        {
            if (Kind(ev) == "phase") _progressText.Text = ev.GetProperty("Text").GetString() ?? "";
        });
        _progress.IsIndeterminate = false;
        SetBusy(false, "");
        if (code != 0 || !File.Exists(json)) { Append($"Scan failed (exit code {code})."); return; }
        var rows = JsonSerializer.Deserialize<List<BakedScanRow>>(File.ReadAllText(json), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        _include.Clear(); _exclude.Clear();
        foreach (var r in rows.OrderBy(r => r.Npc, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Hair, StringComparer.OrdinalIgnoreCase))
        {
            var item = new BakedItem { Key = r.Key, Npc = r.Npc, Hair = r.Hair, Origin = r.Origin, Model = r.Model, Status = r.Status, Locked = r.Locked, DefaultInclude = r.DefaultInclude };
            bool inc = !r.Locked && _settings.BakedManual.TryGetValue(r.Key, out var m) ? m : r.DefaultInclude;
            (inc ? _include : _exclude).Add(item);
        }
        Append($"Scan: {_include.Count} baked hairs to convert, {_exclude.Count} left alone.");
        UpdateCounts();
    }

    private async Task ConvertIncluded()
    {
        if (_include.Count == 0) return;
        Directory.CreateDirectory(_reports);
        string list = Path.Combine(_reports, "gui-baked-list.txt");
        File.WriteAllLines(list, _include.Select(h => h.Key));
        foreach (var h in _include) h.Result = "queued";
        var args = new List<string> { "baked-convert", "--list", list, "--progress", "--stdin-cancel" };
        args.AddRange(_sourceArgs());
        args.AddRange(_convertArgs());
        if (_short.IsChecked != true)
        {
            string always = Path.Combine(_reports, "gui-baked-always-convert.txt");
            File.WriteAllLines(always, _settings.BakedManual.Where(kv => kv.Value).Select(kv => kv.Key));
            args.Add("--no-short-hair"); args.Add("--always-convert"); args.Add(always);
            Append("Short hairs are skipped (tick \"Convert short hairs\" to convert them); hairs you moved to Include by hand are converted.");
        }
        if (_stress.IsChecked == true) args.Add("--stress-test");
        if (_cores.IsChecked == true) { args.Add("--parallel"); Append($"Converting on all {Environment.ProcessorCount} CPU cores: the PC may be sluggish or unusable until the conversion finishes."); }
        _progress.Value = 0; _progress.Maximum = Math.Max(1, _include.Count);
        SetBusy(true, $"0 / {_include.Count}");
        int code = await RunEngine(args, OnEvent);
        SetBusy(false, code == 0 ? "Done" : $"Finished with errors (exit code {code})");
        Append("Enable the output mod and SMPHairAutoBakedOverrides.esp in MO2 (the plugin last, the output mod BELOW your NPC and hair mods), or install the output folder as a mod in Vortex.");
    }

    private static string Kind(JsonElement ev) => ev.TryGetProperty("Event", out var k) ? k.GetString() ?? "" : "";

    private BakedItem? Find(string? key) => _include.Concat(_exclude).FirstOrDefault(h => h.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    private void OnEvent(JsonElement ev)
    {
        switch (Kind(ev))
        {
            case "phase": _progressText.Text = ev.GetProperty("Text").GetString() ?? ""; break;
            case "baked-start": _progress.Value = 0; _progress.Maximum = Math.Max(1, ev.GetProperty("Total").GetInt32()); break;
            case "baked-hair":
                _progressText.Text = $"{ev.GetProperty("Index").GetInt32()} / {ev.GetProperty("Total").GetInt32()}  {ev.GetProperty("Hair").GetString()}";
                if (Find(ev.GetProperty("Hair").GetString()) is { } h) h.Result = "converting...";
                break;
            case "baked-result":
                _progress.Value = ev.GetProperty("Index").GetInt32();
                if (Find(ev.GetProperty("Hair").GetString()) is { } r)
                {
                    string status = ev.GetProperty("Status").GetString() ?? "", detail = ev.TryGetProperty("Detail", out var d) ? d.GetString() ?? "" : "";
                    r.Result = status == "converted" ? "converted, baking..." : $"{status}: {detail}";
                }
                break;
            case "npc-start": _progress.Value = 0; _progress.Maximum = Math.Max(1, ev.GetProperty("Total").GetInt32()); Append($"Baking into {ev.GetProperty("Total").GetInt32()} NPC face(s)."); break;
            case "npc": _progress.Value = ev.GetProperty("Index").GetInt32(); _progressText.Text = $"NPC {ev.GetProperty("Index").GetInt32()} / {ev.GetProperty("Total").GetInt32()}  {ev.GetProperty("Npc").GetString()}"; break;
            case "cancelled": Append("Cancelled: the hairs converted so far are baked into their faces; the plugin was written for them."); break;
            case "baked-done":
                Append($"Done: {ev.GetProperty("Converted").GetInt32()} converted, {ev.GetProperty("Skipped").GetInt32()} skipped, {ev.GetProperty("Errors").GetInt32()} errors." +
                       (ev.TryGetProperty("Report", out var rp) && rp.ValueKind == JsonValueKind.String ? $" Report: {rp.GetString()}" : ""));
                break;
        }
    }

    private Task<int> RunEngine(List<string> args, Action<JsonElement>? onEvent)
    {
        var psi = new ProcessStartInfo(_engine)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Append("> smp-hair-tool " + string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
        var tcs = new TaskCompletionSource<int>();
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void Line(string? l)
        {
            if (l == null) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (l.StartsWith("@@"))
                {
                    try { using var doc = JsonDocument.Parse(l[2..]); onEvent?.Invoke(doc.RootElement.Clone()); }
                    catch (JsonException) { Append(l); }
                }
                else if (!System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*\r?\s*\d+/\d+ NIFs")) Append(l);
            });
        }
        p.OutputDataReceived += (_, e) => Line(e.Data);
        p.ErrorDataReceived += (_, e) => Line(e.Data);
        p.Exited += (_, _) => Dispatcher.BeginInvoke(() => { _running = null; tcs.TrySetResult(p.ExitCode); });
        try
        {
            p.Start();
            _running = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Append($"Could not start the engine: {ex.Message}");
            tcs.TrySetResult(-1);
        }
        return tcs.Task;
    }

    private void SetBusy(bool busy, string text)
    {
        _scanButton.IsEnabled = !busy;
        _cancelButton.IsEnabled = busy;
        _progressText.Text = text;
        UpdateCounts();
        if (busy) _convertButton.IsEnabled = false;
    }

    private void Append(string line)
    {
        _log.AppendText(line + Environment.NewLine);
        _log.ScrollToEnd();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_running != null && MessageBox.Show(this, "A job is running. Cancel it and close?", "SMP Hair Auto", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        try { _running?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _settings.BakedConvertShort = _short.IsChecked == true; _settings.BakedStress = _stress.IsChecked == true; _settings.BakedParallel = _cores.IsChecked == true;
        try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
