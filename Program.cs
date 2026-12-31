using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using System.Text;
using System.Text.Json;

sealed class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--watch-coach", var parent, var token] && int.TryParse(parent, out int pid) && Guid.TryParse(token, out var id))
        {
            try { CoachSession.Create(CoachWindow.root).Watch(pid, id); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args is ["--bridge", var url, var path])
        {
            try
            {
                using var bridge = new BrowserBridge(url, path, "");
                while (Console.ReadLine() is string line)
                {
                    bridge.Check();
                    Console.WriteLine(bridge.Error ?? bridge.Status);
                    if (line == "stop") break;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
            return;
        }
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new CoachWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

record Settings(string? BrowserUrl, string? Player, string Folder, string? Executable = null);

sealed class CoachWindow : Window
{
    internal static readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Forge2MTGACoach");
    static readonly string oldRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MTGA2ForgeCoach");

    static void MigrateSettings()
    {
        if (!Directory.Exists(oldRoot)) return;
        Directory.CreateDirectory(root);
        foreach (var name in new[] { "settings.json", "coach-path-backup.json" })
        {
            string from = Path.Combine(oldRoot, name);
            string to = Path.Combine(root, name);
            if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
        }
    }

    static readonly string config = Path.Combine(root, "settings.json");
    static readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    readonly CoachSession session = CoachSession.Create(root);
    readonly TextBox executable = new();
    readonly Button pickCoach = new() { Content = "Browse…" };
    readonly Button launch = new() { Content = "Launch Coach", Classes = { "accent" } };
    readonly Button restore = new() { Content = "Finish cleanup" };
    readonly Button check = new() { Content = "Check name" };
    readonly TextBlock nameResult = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock coachStatus = new() { TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer coachTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly TextBox source = new();
    readonly TextBox player = new() { Watermark = "Automatic from the local seat" };
    readonly TextBox folder = new();
    readonly TextBox output = new() { IsReadOnly = true };
    readonly TextBlock status = new() { FontWeight = FontWeight.Bold };
    readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock error = new() { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
    readonly Button toggle = new() { Content = "Start", Classes = { "accent" } };
    readonly Button browse = new() { Content = "Open Forge" };
    readonly TextBlock forgeLight = new() { FontWeight = FontWeight.SemiBold };
    readonly TextBlock coachLight = new() { FontWeight = FontWeight.SemiBold };
    readonly CancellationTokenSource lifetime = new();
    System.Diagnostics.Process? firefox;
    bool opening;

    readonly Button choose = new() { Content = "Choose…" };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    bool running;
    bool launching;
    bool startedForCoach;
    BrowserBridge? bridge;
    string? detected;

    public CoachWindow()
    {
        Title = $"Forge2MTGACoach  •  {BetaNotice.VersionLabel}";
        Width = 730;
        Height = 770;
        MinWidth = 480;
        MinHeight = 450;
        var panel = new StackPanel { Margin = new Thickness(26), Spacing = 10 };
        Content = new ScrollViewer { Content = panel };
        panel.Children.Add(new TextBlock { Text = "Forge2MTGACoach", FontSize = 26, FontWeight = FontWeight.Bold });
        panel.Children.Add(new TextBlock { Text = "Enter your local Forge web address and press Open Forge. The browser bridge loads automatically in Firefox.", TextWrapping = TextWrapping.Wrap });
        var health = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 28 };
        health.Children.Add(forgeLight);
        health.Children.Add(coachLight);
        panel.Children.Add(health);
        AddField(panel, "Forge web address", source, browse);
        AddField(panel, "Your player name", player, check);
        panel.Children.Add(nameResult);
        AddField(panel, "Output directory", folder, choose);
        AddField(panel, "MTGA Coach executable", executable, pickCoach);
        AddField(panel, "Generated Coach log", output);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 15 };
        actions.Children.Add(toggle);
        actions.Children.Add(launch);
        actions.Children.Add(restore);
        panel.Children.Add(actions);
        panel.Children.Add(coachStatus);
        panel.Children.Add(status);
        panel.Children.Add(error);
        panel.Children.Add(details);
        folder.TextChanged += (_, _) => output.Text = Path.Combine(folder.Text ?? "", "Player.log");
        browse.Click += async (_, _) => await OpenForge();
        source.TextChanged += (_, _) => SetHealth(forgeLight, "Forge Web", false);
        Opened += async (_, _) =>
        {
            _ = MonitorPrograms();
            await new BetaNotice().ShowDialog(this);
        };
        choose.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is string path) folder.Text = path;
        };
        pickCoach.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = false, Title = "Select MTGA Coach executable" });
            if (files.FirstOrDefault()?.TryGetLocalPath() is string path) executable.Text = path;
        };
        check.Click += (_, _) => CheckName();
        player.TextChanged += (_, _) =>
        {
            if (player.Text != detected) detected = null;
        };
        launch.Click += async (_, _) => await LaunchCoach();
        restore.Click += (_, _) => RestorePath();
        coachTimer.Tick += (_, _) => RestorePath();
        Closing += (_, args) =>
        {
            if (launching)
            {
                args.Cancel = true;
                coachStatus.Text = "Please wait for the card index to finish. You can close the window when Coach starts.";
                return;
            }
            if (session.Pending) RestorePath();
        };
        toggle.Click += (_, _) => { if (!running) Start(); else Stop(); };
        timer.Tick += (_, _) => Poll();
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            coachTimer.Stop();
            Stop();
        };
        SetHealth(forgeLight, "Forge Web", false);
        SetHealth(coachLight, "MTGA Coach", false);
        status.Text = "Ready";
        source.Text = "http://localhost:36743";
        folder.Text = root;
        output.Text = Path.Combine(root, "Player.log");
        try
        {
            MigrateSettings();
            executable.Text = CoachSession.FindExecutable(home);
            if (File.Exists(config))
            {
                var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(config)) ?? throw new InvalidDataException("Empty settings");
                source.Text = settings.BrowserUrl ?? source.Text;
                player.Text = settings.BrowserUrl == null ? "" : settings.Player;
                folder.Text = settings.Folder;
                executable.Text = settings.Executable ?? executable.Text;
            }
        }
        catch (Exception ex) { error.Text = ex.Message; }
        UpdateSession();
        if (session.Pending) RestorePath();
        else coachStatus.Text = "Launch Coach uses a temporary Forge profile. Arena keeps its own settings.";
    }

    static void SetHealth(TextBlock label, string title, bool online)
    {
        label.Foreground = online ? Brushes.ForestGreen : Brushes.IndianRed;
        label.Text = online ? $"✓  {title} running" : $"✕  {title} offline";
    }

    async Task MonitorPrograms()
    {
        var token = lifetime.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                string address = source.Text?.Trim() ?? "";
                bool coach;
                try { coach = await Task.Run(CoachSession.DesktopRunning, token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    coach = false;
                    coachStatus.Text = $"Cannot check Coach status. {ex.Message}";
                }
                if (token.IsCancellationRequested) return;
                SetHealth(coachLight, "MTGA Coach", coach || (!launching && session.ExitCode == null && session.HasProcess));
                var web = await DesktopBrowser.Online(address,token);
                if (token.IsCancellationRequested) return;
                if (address == source.Text?.Trim())
                {
                    SetHealth(forgeLight,"Forge Web",web != ForgeHealth.Offline);
                    if (web == ForgeHealth.NeedsGameLink) forgeLight.Text += " • full link required";
                }
                if (firefox is { HasExited: true })
                {
                    firefox.Dispose();
                    firefox = null;
                    browse.Content = "Open Forge";
                    browse.IsEnabled = !opening;
                    if (running) nameResult.Text = "Forge browser closed. Open Forge to reconnect.";
                }
                await Task.Delay(1500,token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    async Task OpenForge()
    {
        if (opening) return;
        if (firefox is { HasExited: false })
        {
            if (!running) Start();
            return;
        }
        opening = true;
        browse.IsEnabled = false;
        bool started = !running;
        try
        {
            if (started) Start();
            if (!running) return;
            error.Text = "";
            nameResult.Text = "Opening a dedicated Forge window…";
            firefox = await DesktopBrowser.Open(source.Text!.Trim(),lifetime.Token);
            browse.Content = "Forge open";
            nameResult.Text = "Waiting for Forge to identify your seat.";
        }
        catch (Exception ex)
        {
            string reason = $"Could not open Forge. {ex.Message}";
            if (started && running) Stop(reason);
            else nameResult.Text = reason;
        }
        finally
        {
            opening = false;
            browse.IsEnabled = firefox == null || firefox.HasExited;
        }
    }

    void CheckName()
    {
        if (!running) Start();
        if (bridge == null) return;
        string local = bridge.Name;
        if (local.Length == 0 || !bridge.Connected)
        {
            nameResult.Text = "Waiting for a live Forge game. Use Open Forge and enter a match.";
            return;
        }
        if (string.IsNullOrWhiteSpace(player.Text) || player.Text == detected)
        {
            detected = local;
            player.Text = local;
        }
        nameResult.Text = player.Text?.Trim() == local ? $"Forge confirms your seat as {local}."
            : $"The local seat belongs to {local}. Correct your name and restart.";
    }

    void UpdateSession()
    {
        folder.IsEnabled = choose.IsEnabled = !running && !session.Pending;
        restore.IsEnabled = session.Pending;
        launch.IsEnabled = !session.Pending;
        executable.IsEnabled = pickCoach.IsEnabled = !session.Pending;
        if (session.Pending) coachTimer.Start();
        else coachTimer.Stop();
    }

    async Task LaunchCoach()
    {
        try
        {
            startedForCoach = false;
            if (session.IsRunning()) throw new IOException("Close MTGA Coach first so it can load the Forge path.");
            var path = executable.Text?.Trim() ?? "";
            if (!File.Exists(path)) throw new IOException("Choose the MTGA Coach executable.");
            startedForCoach = !running;
            if (!running) Start();
            if (!running) return;
            CoachSession.WriteJson(config, CurrentSettings(), true);
            string log = Path.Combine(folder.Text!, "Player.log");
            launching = true;
            launch.IsEnabled = toggle.IsEnabled = pickCoach.IsEnabled = executable.IsEnabled = false;
            coachStatus.Text = "Preparing the private card database for Coach…";
            await Task.Run(() => session.Launch(path, log));
            bridge?.RefreshForCoach();
            coachStatus.Text = "Coach is using a temporary profile. Exit Coach to finish cleanup.";
        }
        catch (Exception ex)
        {
            if (startedForCoach && running) Stop();
            startedForCoach = false;
            coachStatus.Text = $"Launch failed. {ex.Message}";
        }
        finally
        {
            toggle.IsEnabled = true;
            launching = false;
            UpdateSession();
        }
    }

    void RestorePath()
    {
        try
        {
            if (session.IsRunning())
            {
                coachStatus.Text = "Exit MTGA Coach to finish cleanup. Arena uses its original settings.";
                return;
            }
            int exit = session.ExitCode ?? 0;
            if (startedForCoach && running) Stop();
            startedForCoach = false;
            session.Restore();
            coachStatus.Text = "Coach session finished. Arena settings are ready.";
            if (exit != 0) coachStatus.Text = $"Coach exited with code {exit}. Check the Coach executable. Arena settings are ready.";
            UpdateSession();
        }
        catch (Exception ex)
        {
            coachTimer.Stop();
            coachStatus.Text = $"Restore failed. Retry with Finish cleanup. {ex.Message}";
        }
    }

    Settings CurrentSettings() => new(source.Text?.Trim().Split('?','#')[0], detected == player.Text ? "" : player.Text?.Trim(), folder.Text ?? "", executable.Text?.Trim());

    static void AddField(StackPanel panel, string label, Control field, Button? button = null)
    {
        panel.Children.Add(new TextBlock { Text = label });
        var row = new DockPanel();
        if (button != null)
        {
            DockPanel.SetDock(button, Dock.Right);
            button.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(button);
        }
        row.Children.Add(field);
        panel.Children.Add(row);
    }

    void Start()
    {
        try
        {
            error.Text = details.Text = "";
            var settings = CurrentSettings();
            if (!Path.IsPathFullyQualified(settings.Folder))
                throw new InvalidDataException("Choose an absolute output directory.");
            Directory.CreateDirectory(root);
            CoachSession.WriteJson(config, settings, true);
            bridge = new BrowserBridge(source.Text?.Trim() ?? "", Path.Combine(settings.Folder, "Player.log"), settings.Player ?? "");
            source.IsEnabled = player.IsEnabled = folder.IsEnabled = choose.IsEnabled = false;
            toggle.Content = "Stop";
            running = true;
            timer.Start();
            Poll();
        }
        catch (Exception ex) { Stop(ex.Message); }
    }

    void Poll()
    {
        try
        {
            bridge!.Check();
            status.Text = bridge.Status;
            details.Text = bridge.Details;
            error.Text = bridge.Error ?? (ForgeCards.Warning.Length > 0 ? ForgeCards.Warning : CardCatalog.DatabaseStatus);
            if (bridge.Connected && bridge.Name.Length > 0 && player.Text != bridge.Name)
                CheckName();
        }
        catch (Exception ex) { Stop($"Conversion stopped. {ex.Message} Fix the file or permissions and press Start."); }
    }

    void Stop(string? message = null)
    {
        if (detected != null && detected == player.Text) player.Text = "";
        detected = null;
        timer.Stop();
        running = false;
        try { bridge?.Dispose(); }
        catch (Exception ex) { message = $"{message} Could not finish Player.log. {ex.Message}"; }
        bridge = null;
        source.IsEnabled = player.IsEnabled = true;
        nameResult.Text = details.Text = "";
        folder.IsEnabled = choose.IsEnabled = !session.Pending;
        toggle.Content = "Start";
        status.Text = message == null ? "Stopped" : "Error";
        error.Text = message;
    }
}
