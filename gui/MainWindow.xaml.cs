using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace SmpHairAuto;

/// <summary>
/// Front end only: every scan and conversion is done by smp-hair-tool.exe (next to this exe), which this window starts and
/// reads. The window keeps the Include / Exclude lists and the settings.
/// </summary>
public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly ObservableCollection<HairItem> _include = [];
    private readonly ObservableCollection<HairItem> _exclude = [];
    private readonly Mo2.Instance? _mo2 = Mo2.Detect();
    private Process? _running;

    private static string Engine => Path.Combine(AppContext.BaseDirectory, "smp-hair-tool.exe");
    /// <summary>The app's version (1.0.0).</summary>
    public static string Version => (typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "").Split('+')[0];

    private static string ReportsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SMPHairAuto", "reports");

    public MainWindow()
    {
        InitializeComponent();
        IncludeGrid.ItemsSource = _include;
        ExcludeGrid.ItemsSource = _exclude;
        CollectionViewSource.GetDefaultView(_include).Filter = Matches;
        CollectionViewSource.GetDefaultView(_exclude).Filter = Matches;

        // Settings first; an MO2 instance this was started from fills whatever is still empty.
        ModsDir.Text = _settings.ModsDir ?? _mo2?.ModsDir ?? "";
        DataDir.Text = _settings.DataDir ?? "";
        DataMode.IsChecked = _settings.SourceMode == "data";
        ModsMode.IsChecked = _settings.SourceMode != "data";
        foreach (var p in _mo2?.Profiles ?? []) Profile.Items.Add(p);
        Profile.Text = _settings.Profile ?? _mo2?.SelectedProfile ?? "";
        OutputDir.Text = _settings.OutputDir ?? (ModsDir.Text.Length > 0 ? Path.Combine(ModsDir.Text, "SMP Hair Auto") : "");
        EnabledOnly.IsChecked = _settings.EnabledOnly;
        ReadBsa.IsChecked = _settings.ReadBsa;
        Overwrite.IsChecked = _settings.Overwrite;
        StressTest.IsChecked = _settings.StressTest;
        SkseXml.IsChecked = _settings.SkseXml;
        UseAllCores.IsChecked = _settings.UseAllCores;
        ConvertShort.IsChecked = _settings.ConvertShortHairs;
        DetectedText.Text = _mo2 != null
            ? $"Started from Mod Organizer 2 ({_mo2.BaseDir}). Hair is read from the mods folder (enabled mods of the profile) plus the game's BSA archives; nothing in your mods is changed. Put the output mod folder inside the mods folder and enable it in MO2 (and SMP Hair Auto.esp) after converting."
            : "Not started from MO2: pick your MO2 mods folder, or a Data folder (Vortex deploys into the game's Data folder).";
        if (!File.Exists(Engine)) Append($"ERROR: {Engine} not found. Keep SMPHairAuto.exe next to smp-hair-tool.exe.");
        Title = $"SMP Hair Auto {Version}";
        UpdateCounts();
        Loaded += (_, _) => CheckSetup(startup: true);
    }

    /// <summary>
    /// Setup checks that only speak up when something is wrong: started from MO2 without smp-hair-tool.exe on MO2's executables
    /// blacklist (MO2's virtual file system can crash long conversions), and SMP Hair Auto.esp not active in the profile.
    /// </summary>
    private void CheckSetup(bool startup)
    {
        if (startup && _mo2?.Ini is { } ini && Mo2.Hooked() && Mo2.Blacklist(ini) is { } bl
            && !bl.Contains("smp-hair-tool.exe", StringComparer.OrdinalIgnoreCase))
        {
            const string why = "SMP Hair Auto runs inside MO2's virtual file system, which can crash long conversions.";
            const string fix = "In MO2: Settings > Workarounds > Executables Blacklist, add  smp-hair-tool.exe  (one line), press OK, " +
                               "then start SMP Hair Auto again. The converter reads your mods folder directly and does not need the virtual file system.";
            Append($"SETUP: {why} {fix}");
            string msg = why + Environment.NewLine + Environment.NewLine + fix;
            MessageBox.Show(this, msg, "SMP Hair Auto - one setup step", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        if (!startup && _mo2 != null && Profile.Text.Trim().Length > 0
            && Mo2.PluginActive(_mo2.BaseDir, Profile.Text.Trim(), "SMP Hair Auto.esp") == false)
            Append("SETUP: SMP Hair Auto.esp is not ticked in the profile yet. In MO2 press F5, then tick SMP Hair Auto.esp in the Plugins tab, or the colliders will not load.");
    }

    // ---------------- lists ----------------

    private bool Matches(object o)
    {
        string q = Search.Text.Trim();
        return q.Length == 0 || o is HairItem h && (h.MeshPath.Contains(q, StringComparison.OrdinalIgnoreCase) || h.Mod.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                                     h.Status.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        CollectionViewSource.GetDefaultView(_include).Refresh();
        CollectionViewSource.GetDefaultView(_exclude).Refresh();
    }

    private void UpdateCounts()
    {
        Counts.Text = $"{_include.Count} included, {_exclude.Count} excluded";
        ConvertButton.IsEnabled = _running == null && _include.Count > 0;
    }

    private void Move(IEnumerable<HairItem> items, bool include)
    {
        var list = items.ToList();
        int locked = 0;
        foreach (var h in list)
        {
            if (include && h.Locked) { locked++; continue; }
            (include ? _exclude : _include).Remove(h);
            (include ? _include : _exclude).Add(h);
            if (include == h.DefaultInclude) _settings.Manual.Remove(h.Key); else _settings.Manual[h.Key] = include;
        }
        if (locked > 0) MessageBox.Show(this, $"{locked} hair(s) already have SMP physics from their own mod and stay excluded.", "SMP Hair Auto");
        UpdateCounts();
    }

    private void ToExclude_Click(object sender, RoutedEventArgs e) => Move(IncludeGrid.SelectedItems.Cast<HairItem>(), include: false);
    private void ToInclude_Click(object sender, RoutedEventArgs e) => Move(ExcludeGrid.SelectedItems.Cast<HairItem>(), include: true);
    private void IncludeGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => ToExclude_Click(sender, e);
    private void ExcludeGrid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e) => ToInclude_Click(sender, e);

    private void ExcludeMod_Click(object sender, RoutedEventArgs e)
    {
        var mods = IncludeGrid.SelectedItems.Cast<HairItem>().Select(h => h.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Move(_include.Where(h => mods.Contains(h.Mod)), include: false);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _settings.Manual.Clear();
        var all = _include.Concat(_exclude).ToList();
        _include.Clear(); _exclude.Clear();
        foreach (var h in all.OrderBy(h => h.Mod).ThenBy(h => h.MeshPath)) (h.DefaultInclude ? _include : _exclude).Add(h);
        UpdateCounts();
    }

    // ---------------- browse ----------------

    private void BrowseMods_Click(object sender, RoutedEventArgs e) { if (Pick(ModsDir.Text) is { } d) { ModsDir.Text = d; ModsMode.IsChecked = true; } }
    private void BrowseData_Click(object sender, RoutedEventArgs e) { if (Pick(DataDir.Text) is { } d) { DataDir.Text = d; DataMode.IsChecked = true; } }
    private void BrowseOutput_Click(object sender, RoutedEventArgs e) { if (Pick(OutputDir.Text) is { } d) OutputDir.Text = d; }

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(OutputDir.Text)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{OutputDir.Text}\"") { UseShellExecute = true });
    }

    private string? Pick(string start)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = Directory.Exists(start) ? start : "" };
        return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
    }

    // ---------------- engine ----------------

    private List<string> SourceArgs()
    {
        var a = new List<string>();
        if (DataMode.IsChecked == true) { a.Add("--data"); a.Add(DataDir.Text); }
        else
        {
            a.Add("--mods"); a.Add(ModsDir.Text);
            if (Profile.Text.Trim().Length > 0) { a.Add("--profile"); a.Add(Profile.Text.Trim()); }
            if (EnabledOnly.IsChecked == true) a.Add("--enabled-only");
        }
        if (ReadBsa.IsChecked != true) a.Add("--no-bsa");
        a.Add("--out-mod"); a.Add(OutputDir.Text);
        a.Add("--reports"); a.Add(ReportsDir);
        return a;
    }

    private bool Validate()
    {
        string src = DataMode.IsChecked == true ? DataDir.Text : ModsDir.Text;
        if (!Directory.Exists(src)) { MessageBox.Show(this, $"Folder not found: {src}", "SMP Hair Auto"); return false; }
        if (string.IsNullOrWhiteSpace(OutputDir.Text)) { MessageBox.Show(this, "Pick an output mod folder.", "SMP Hair Auto"); return false; }
        if (!File.Exists(Engine)) { MessageBox.Show(this, $"{Engine} is missing.", "SMP Hair Auto"); return false; }
        SaveSettings();
        return true;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!Validate()) return;
        Directory.CreateDirectory(ReportsDir);
        string json = Path.Combine(ReportsDir, "gui-scan.json");
        var args = new List<string> { "scan" };
        args.AddRange(SourceArgs());
        args.Add("--out"); args.Add(json);
        SetBusy(true, "Scanning...");
        int code = await RunEngine(args, null);
        SetBusy(false, "");
        if (code != 0 || !File.Exists(json)) { Append($"Scan failed (exit code {code})."); return; }
        Fill(JsonSerializer.Deserialize<ScanFile>(File.ReadAllText(json), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new());
    }

    /// <summary>
    /// Lists every hair that could be converted (the winning copy of each mesh; hairlines are converted with their hair).
    /// Include by default, except: already SMP (locked in Exclude), already converted by this tool, and hair-like objects
    /// that are no head part (armor hair).
    /// </summary>
    private void Fill(ScanFile scan)
    {
        _include.Clear(); _exclude.Clear();
        var shown = scan.Nifs.Where(n => n.ModEnabled != false && !n.Overridden && !n.IsHairline && n.Error == null && n.Excluded == null)
            .OrderBy(n => n.Mod, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.MeshPath, StringComparer.OrdinalIgnoreCase);
        foreach (var n in shown)
        {
            (string status, bool include, bool locked) = n.IsSmp ? ("Already SMP", false, true)
                : n.ConvertedByTool ? ("Converted by SMP Hair Auto", false, false)
                : n.IsHeadPart == false ? ("Hair-like object (not a head part)", false, false)
                : (n.IsHdtPe ? "Ready (old HDT-PE)" : "Ready", true, false);
            var item = new HairItem { Mod = n.Mod, MeshPath = n.MeshPath, Status = status, Locked = locked, DefaultInclude = include };
            bool inc = !locked && _settings.Manual.TryGetValue(item.Key, out var m) ? m : include;
            (inc ? _include : _exclude).Add(item);
        }
        Append($"Scan: {_include.Count} hairs to convert, {_exclude.Count} left alone.");
        UpdateCounts();
    }

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (!Validate() || _include.Count == 0) return;
        Directory.CreateDirectory(ReportsDir);
        string list = Path.Combine(ReportsDir, "gui-convert-list.txt");
        File.WriteAllLines(list, _include.Select(h => h.Key));
        foreach (var h in _include) h.Result = "queued";
        var args = new List<string> { "convert", "--list", list, "--progress", "--stdin-cancel" };
        args.AddRange(SourceArgs());
        if (Overwrite.IsChecked == true) args.Add("--overwrite");
        if (SkseXml.IsChecked == true) { args.Add("--xml-style"); args.Add("skse"); }
        if (StressTest.IsChecked == true) args.Add("--stress-test");
        if (ConvertShort.IsChecked != true)
        {
            // Short hair is skipped, except hairs moved to Include by hand.
            string always = Path.Combine(ReportsDir, "gui-always-convert.txt");
            File.WriteAllLines(always, _settings.Manual.Where(kv => kv.Value).Select(kv => kv.Key));
            args.Add("--no-short-hair"); args.Add("--always-convert"); args.Add(always);
            Append("Short hairs are skipped (tick \"Convert short hairs\" to convert them); hairs you moved to Include by hand are converted.");
        }
        if (UseAllCores.IsChecked == true)
        {
            args.Add("--parallel");
            Append($"Converting on all {Environment.ProcessorCount} CPU cores: the PC may be sluggish or unusable until the conversion finishes.");
        }
        Progress.Value = 0; Progress.Maximum = Math.Max(1, _include.Count);
        SetBusy(true, $"0 / {_include.Count}");
        int code = await RunEngine(args, OnEvent);
        SetBusy(false, code == 0 ? "Done" : $"Finished with errors (exit code {code})");
        Append("Enable the output mod and SMP Hair Auto.esp in MO2 (or install the output folder as a mod in Vortex).");
        CheckSetup(startup: false);
    }

    private void OnEvent(JsonElement ev)
    {
        string kind = ev.TryGetProperty("Event", out var k) ? k.GetString() ?? "" : "";
        switch (kind)
        {
            case "start":
                Progress.Maximum = Math.Max(1, ev.GetProperty("Total").GetInt32());
                break;
            case "hair":
                ProgressText.Text = $"{ev.GetProperty("Index").GetInt32()} / {ev.GetProperty("Total").GetInt32()}  {ev.GetProperty("Hair").GetString()}";
                Find(ev.GetProperty("Hair").GetString())?.SetResult("converting...");
                break;
            case "result":
                Progress.Value = ev.GetProperty("Index").GetInt32();
                string status = ev.GetProperty("Status").GetString() ?? "";
                string detail = ev.TryGetProperty("Detail", out var d) ? d.GetString() ?? "" : "";
                string bones = ev.TryGetProperty("Bones", out var b) && b.ValueKind == JsonValueKind.Number ? $", {b.GetInt32()} bones" : "";
                string xsd = ev.TryGetProperty("XsdValid", out var x) && x.ValueKind == JsonValueKind.False ? ", XML INVALID" : "";
                Find(ev.GetProperty("Hair").GetString())?.SetResult(status == "converted" ? $"converted{bones}{xsd}" : $"{status}: {detail}");
                break;
            case "cancelled":
                Append("Cancelled: the hairs converted so far are kept, and the plugin was written for them.");
                break;
            case "done":
                Append($"Done: {ev.GetProperty("Converted").GetInt32()} converted, {ev.GetProperty("Skipped").GetInt32()} skipped, {ev.GetProperty("Errors").GetInt32()} errors. Report: {ev.GetProperty("Report").GetString()}");
                break;
        }
    }

    private HairItem? Find(string? key) => _include.FirstOrDefault(h => h.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    private async void Inspect_Click(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(Path.Combine(OutputDir.Text, "meshes"))) { MessageBox.Show(this, "The output mod has no converted hair yet.", "SMP Hair Auto"); return; }
        var args = new List<string> { "inspect", "--out-mod", OutputDir.Text, "--progress", "--reports", ReportsDir };
        string? report = null;
        Progress.Value = 0;
        SetBusy(true, "Inspecting...");
        InspectButton.IsEnabled = false;
        int code = await RunEngine(args, ev =>
        {
            string kind = ev.TryGetProperty("Event", out var k) ? k.GetString() ?? "" : "";
            if (kind == "inspected")
            {
                Progress.Maximum = Math.Max(1, ev.GetProperty("Total").GetInt32());
                Progress.Value = ev.GetProperty("Index").GetInt32();
                ProgressText.Text = $"{ev.GetProperty("Index").GetInt32()} / {ev.GetProperty("Total").GetInt32()}  {ev.GetProperty("Hair").GetString()}";
            }
            else if (kind == "done") report = ev.GetProperty("Report").GetString();
        });
        InspectButton.IsEnabled = true;
        SetBusy(false, code == 0 ? "Inspection done" : $"Inspection failed (exit code {code})");
        Append(InspectWindow.Advice);
        if (report != null && File.Exists(report)) new InspectWindow(report) { Owner = this }.Show();
    }

    private void ConvertShort_Click(object sender, RoutedEventArgs e)
    {
        if (ConvertShort.IsChecked != true) return;
        var answer = MessageBox.Show(this,
            "Short hairs (under 30 units, rigged strand by strand) will be converted too.\n\n" +
            "Short hairs are a known weak spot: their results may need the weights fine-tuned by hand in Outfit Studio (bobs can droop or move patchily).\n\n" +
            "Convert short hairs?",
            "SMP Hair Auto", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) ConvertShort.IsChecked = false;
    }

    private void UseAllCores_Click(object sender, RoutedEventArgs e)
    {
        if (UseAllCores.IsChecked != true) return;
        var answer = MessageBox.Show(this,
            $"Parallel conversion uses all {Environment.ProcessorCount} CPU cores, one hair per core.\n\n" +
            "WARNING: your PC can become sluggish or unusable (games, browser, video) until the conversion finishes.\n" +
            "The output is the same as converting one hair at a time.\n\nUse all CPU cores?",
            "SMP Hair Auto", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) UseAllCores.IsChecked = false;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        try { _running?.StandardInput.WriteLine("cancel"); Append("Cancelling after the current hair..."); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    /// <summary>Starts the engine, streams its output to the log, and hands "@@{json}" progress lines to <paramref name="onEvent"/>.</summary>
    private Task<int> RunEngine(List<string> args, Action<JsonElement>? onEvent)
    {
        var psi = new ProcessStartInfo(Engine)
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
        ScanButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
        ProgressText.Text = text;
        if (busy && text == "Scanning...") Progress.IsIndeterminate = true; else Progress.IsIndeterminate = false;
        UpdateCounts();
        if (busy) ConvertButton.IsEnabled = false;
    }

    private void Append(string line)
    {
        Log.AppendText(line + Environment.NewLine);
        Log.ScrollToEnd();
    }

    private void SaveSettings()
    {
        _settings.SourceMode = DataMode.IsChecked == true ? "data" : "mods";
        _settings.ModsDir = ModsDir.Text;
        _settings.DataDir = DataDir.Text;
        _settings.Profile = Profile.Text;
        _settings.OutputDir = OutputDir.Text;
        _settings.EnabledOnly = EnabledOnly.IsChecked == true;
        _settings.ReadBsa = ReadBsa.IsChecked == true;
        _settings.Overwrite = Overwrite.IsChecked == true;
        _settings.StressTest = StressTest.IsChecked == true;
        _settings.SkseXml = SkseXml.IsChecked == true;
        _settings.UseAllCores = UseAllCores.IsChecked == true;
        _settings.ConvertShortHairs = ConvertShort.IsChecked == true;
        try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Append($"Could not save settings: {ex.Message}"); }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_running != null && MessageBox.Show(this, "A conversion is running. Cancel it and close?", "SMP Hair Auto", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        { e.Cancel = true; return; }
        try { _running?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        SaveSettings();
    }
}

internal static class HairItemExtensions
{
    public static void SetResult(this HairItem h, string r) => h.Result = r;
}
