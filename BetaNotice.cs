using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

sealed class BetaNotice : Window
{
    internal const string VersionLabel = "0.1 BETA";
    internal const string Issues = "https://github.com/Ar0xA/Forge2MTGACoach/issues";
    const string privacy = "Leave out access tokens, settings files and private card information.";

    public BetaNotice()
    {
        Title = $"Forge2MTGACoach • {VersionLabel}";
        Width = 492;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var report = new Button { Content = "Report a bug on GitHub" };
        var proceed = new Button { Content = "Continue", IsDefault = true, Classes = { "accent" } };
        var fallback = new TextBox { Text = Issues, IsReadOnly = true, IsVisible = false };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { report, proceed }
        };

        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 14,
            Children =
            {
                new TextBlock { Text = $"Forge2MTGACoach  •  {VersionLabel}", FontSize = 23, FontWeight = FontWeight.Bold },
                new TextBlock
                {
                    Text = "This is a beta. Check suggested plays in Forge before acting. If you find a bug, please report it on GitHub.",
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock { Text = privacy, TextWrapping = TextWrapping.Wrap },
                fallback, buttons
            }
        };
        proceed.Click += (_, _) => Close();
        report.Click += async (_, _) =>
        {
            try
            {
                if (await Launcher.LaunchUriAsync(new Uri(Issues))) return;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            fallback.IsVisible = true;
            fallback.Focus();
            fallback.SelectAll();
        };
    }
}
