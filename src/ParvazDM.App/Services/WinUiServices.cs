using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using ParvazDM.Presentation.Services;
using ParvazDM.Presentation.Theming;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace ParvazDM.App.Services;

public sealed class WinUiDispatcher(DispatcherQueue queue) : IUiDispatcher
{
    public bool HasThreadAccess => queue.HasThreadAccess;

    public void Post(Action action)
    {
        if (queue.HasThreadAccess) action();
        else queue.TryEnqueue(() => action());
    }

    public IDisposable StartTimer(TimeSpan interval, Action tick)
    {
        var timer = queue.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = true;
        timer.Tick += (_, _) => tick();
        timer.Start();
        return new TimerHandle(timer);
    }

    private sealed class TimerHandle(DispatcherQueueTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}

/// <summary>Writes token colors into the brushes declared in Themes/Tokens.xaml. Every control using them updates at once.</summary>
public sealed class ThemeService : IThemeService
{
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();

    /// <summary>Root element whose RequestedTheme follows the selected mode.</summary>
    public FrameworkElement? Root { get; set; }

    public ThemeTokens? Current { get; private set; }

    public event EventHandler? Applied;

    public bool SystemPrefersDark
    {
        get
        {
            var bg = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return bg.R + bg.G + bg.B < 384;
        }
    }

    public void Apply(ThemeTokens tokens)
    {
        Current = tokens;
        foreach (var dict in AllThemeDictionaries(Application.Current.Resources))
        {
            foreach (var (key, token, alpha) in TokenMap.Entries)
            {
                if (dict.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                    brush.Color = ToColor(Pick(tokens, token), alpha);
            }
        }
        if (Root is not null)
        {
            var theme = tokens.IsDark ? ElementTheme.Dark : ElementTheme.Light;
            // Toggle through Default so theme resources are re-resolved even when the mode is unchanged.
            if (Root.RequestedTheme == theme) Root.RequestedTheme = theme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
            Root.RequestedTheme = theme;
        }
        Applied?.Invoke(this, EventArgs.Empty);
    }

    public static Color ToColor(Rgb c, double alpha = 1) => Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);

    private static IEnumerable<ResourceDictionary> AllThemeDictionaries(ResourceDictionary root)
    {
        foreach (var td in root.ThemeDictionaries.Values.OfType<ResourceDictionary>()) yield return td;
        foreach (var merged in root.MergedDictionaries)
            foreach (var d in AllThemeDictionaries(merged))
                yield return d;
    }

    private static Rgb Pick(ThemeTokens t, string token) => token switch
    {
        nameof(ThemeTokens.Background) => t.Background,
        nameof(ThemeTokens.Surface) => t.Surface,
        nameof(ThemeTokens.SurfaceRaised) => t.SurfaceRaised,
        nameof(ThemeTokens.SurfaceHover) => t.SurfaceHover,
        nameof(ThemeTokens.Stroke) => t.Stroke,
        nameof(ThemeTokens.TextPrimary) => t.TextPrimary,
        nameof(ThemeTokens.TextSecondary) => t.TextSecondary,
        nameof(ThemeTokens.TextDisabled) => t.TextDisabled,
        nameof(ThemeTokens.Accent) => t.Accent,
        nameof(ThemeTokens.AccentHover) => t.AccentHover,
        nameof(ThemeTokens.AccentPressed) => t.AccentPressed,
        nameof(ThemeTokens.OnAccent) => t.OnAccent,
        nameof(ThemeTokens.AccentText) => t.AccentText,
        nameof(ThemeTokens.AccentSubtle) => t.AccentSubtle,
        nameof(ThemeTokens.Success) => t.Success,
        nameof(ThemeTokens.Warning) => t.Warning,
        nameof(ThemeTokens.Danger) => t.Danger,
        _ => throw new ArgumentOutOfRangeException(nameof(token), token, null),
    };
}

/// <summary>Opens files and folders only when the user asks for it.</summary>
public sealed class ShellService : IShellService
{
    public void OpenFile(string path)
    {
        if (!File.Exists(path)) return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public void ShowInFolder(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
        else if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
    }

    public void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}

/// <summary>"Start with Windows" through the per-user Run key.</summary>
public sealed class StartupService : IStartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ParvazDM";

    private static string Command => $"\"{Environment.ProcessPath}\" --minimized";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
        else if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
