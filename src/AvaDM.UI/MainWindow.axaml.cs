using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaDM.UI.Theming;
using AvaDM.UI.Views;

namespace AvaDM.UI;

public partial class MainWindow : Window
{
    /// <summary>Fallback to the OS title bar (<c>AVADM_SYSTEM_DECORATIONS=1</c>): the custom title bar needs
    /// client-area extension, which some Linux compositors don't provide (docs/DESIGN.md section 13).</summary>
    public static bool UseSystemDecorations { get; } =
        Environment.GetEnvironmentVariable("AVADM_SYSTEM_DECORATIONS") == "1";

    public MainWindow()
    {
        InitializeComponent();

        if (UseSystemDecorations)
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = false;
            Background = (Avalonia.Media.IBrush?)Application.Current?.Resources["SolidGlass"];
            this.FindControl<Panel>("ResizeGrips")!.IsVisible = false;
        }

        // Ask for the best blur the OS offers; the fallback list ends at plain transparency (for the
        // rounded frame). ActualTransparencyLevel tells us what we really got.
        TransparencyLevelHint =
        [
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.Transparent,
        ];

        Opened += (_, _) =>
        {
            if (Application.Current is App { ThemeManager: { } themes })
                themes.Changed += UpdateGlass;
            UpdateGlass();
        };
    }

    /// <summary>Glass needs OS transparency. When the compositor gives none (<c>ActualTransparencyLevel</c> is
    /// None) the theme switches to its solid Glass colour and the window loses its rounded corners,
    /// which would otherwise show black.</summary>
    private void UpdateGlass()
    {
        var opaque = ActualTransparencyLevel == WindowTransparencyLevel.None;
        Classes.Set("opaque", opaque && !UseSystemDecorations);

        // Tell the theme what the OS actually provides (no-op when unchanged).
        if (Application.Current is App { ThemeManager: { } themes })
            themes.SetGlass(themes.GlassEnabled, !opaque);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
            UpdateGlass();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
        {
            this.GetVisualDescendants().OfType<DownloadListView>().FirstOrDefault()?.FocusSearch();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}
