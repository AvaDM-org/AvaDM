using System.Globalization;
using Avalonia.Media;
using AvaDM.UI.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>A colour in the designer's list.</summary>
public sealed partial class ThemeTokenViewModel(ThemeTokenInfo info) : ViewModelBase
{
    public ThemeTokenInfo Info { get; } = info;
    public string Token => Info.Token;
    public string Name => Info.Name;

    [ObservableProperty] private IBrush? _brush;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _hasProblem;
}

public sealed record ThemeTokenGroupViewModel(string Title, IReadOnlyList<ThemeTokenViewModel> Tokens);

/// <summary>A ready-made accent, in the value for the draft's variant.</summary>
public sealed record ThemeSwatchViewModel(ThemeSwatch Swatch, bool IsDark)
{
    public string Name => Swatch.Name;
    public Color Color => IsDark ? Swatch.Dark : Swatch.Light;
    public IBrush Brush => new SolidColorBrush(Color);
}

/// <summary>A readability warning; clicking it selects the colour to fix.</summary>
public sealed record ThemeProblemViewModel(string Token, string Text);

/// <summary>
/// The theme designer (docs/DESIGN.md section 7). It edits a draft: nothing is written and the app keeps its own look
/// until <see cref="SaveCommand"/>, so a half-finished theme can't make the window unreadable. Every change can be
/// undone; dragging in the picker is one step.
/// </summary>
public sealed partial class ThemeDesignerViewModel : ViewModelBase
{
    private const int MergeWindowMs = 700;
    private const int MaxUndo = 200;

    private sealed record Snapshot(bool IsDark, IReadOnlyDictionary<string, Color> Colors, Color Solid);

    private readonly ThemeDefinition _original;
    private readonly Func<ThemeDefinition, Task> _save;
    private readonly Action _close;
    private readonly Func<long> _clock;
    private readonly bool _isNew;
    private readonly List<Snapshot> _undo = [];
    private readonly List<Snapshot> _redo = [];
    private readonly Dictionary<string, ThemeTokenViewModel> _tokens;
    private Snapshot _current;
    private readonly Snapshot _saved;
    private string? _lastEdit;
    private long _lastEditAt;
    private bool _syncing;

    /// <param name="theme">The theme to edit. Its id is where it is saved, so a copy must already carry a new one.</param>
    /// <param name="isNew">Not on disk yet: it can be saved without a change.</param>
    /// <param name="save">Writes and applies the theme; throws a readable error when it can't.</param>
    public ThemeDesignerViewModel(ThemeDefinition theme, bool isNew, Func<ThemeDefinition, Task> save, Action close, Func<long>? clock = null)
    {
        _original = theme;
        _isNew = isNew;
        _save = save;
        _close = close;
        _clock = clock ?? (() => Environment.TickCount64);
        _name = theme.Name;
        _current = _saved = new Snapshot(theme.IsDark, theme.Colors, theme.SolidGlass);
        Groups = ThemeTokens.Groups.Select(g => new ThemeTokenGroupViewModel(g.Title, g.Tokens.Select(t => new ThemeTokenViewModel(t)).ToList())).ToList();
        _tokens = Groups.SelectMany(g => g.Tokens).ToDictionary(t => t.Token);
        _draft = BuildDraft();
        Refresh();
    }

    /// <summary>How much glass the window shows (0 to 1), so the preview matches it.</summary>
    public double GlassStrength { get; init; } = 1;

    public IReadOnlyList<ThemeTokenGroupViewModel> Groups { get; }

    /// <summary>The theme as edited so far; the preview draws it.</summary>
    [ObservableProperty] private ThemeDefinition _draft;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    [NotifyPropertyChangedFor(nameof(HasName))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _name;

    public bool HasName => !string.IsNullOrWhiteSpace(Name);

    [ObservableProperty] private IReadOnlyList<ThemeSwatchViewModel> _swatches = [];
    [ObservableProperty] private IReadOnlyList<ThemeProblemViewModel> _problems = [];
    public bool HasProblems => Problems.Count > 0;
    partial void OnProblemsChanged(IReadOnlyList<ThemeProblemViewModel> value) => OnPropertyChanged(nameof(HasProblems));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;
    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>Leaving with unsaved changes asks first, in place of the Save button.</summary>
    [ObservableProperty] private bool _isConfirmingDiscard;

    public bool HasChanges => _isNew || !ReferenceEquals(_current, _saved) || Name.Trim() != _original.Name;

    // ===== the selected colour =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected))]
    [NotifyPropertyChangedFor(nameof(HasOpacity))]
    private string _selectedToken = "Accent";

    public ThemeTokenInfo Selected => _tokens[SelectedToken].Info;

    /// <summary>The solid window has none: it is what shows when nothing may shine through.</summary>
    public bool HasOpacity => SelectedToken != ThemeTokens.Solid;

    partial void OnSelectedTokenChanged(string value)
    {
        _lastEdit = null;
        Refresh();
    }

    /// <summary>The selected colour as the picker edits it. HSV rather than RGB, so the hue survives black, white and greys.</summary>
    [ObservableProperty] private double _hue;
    [ObservableProperty] private double _saturation;
    [ObservableProperty] private double _value;
    /// <summary>Opacity in percent.</summary>
    [ObservableProperty] private double _opacity;
    [ObservableProperty] private string _hex = "";
    [ObservableProperty] private bool _isHexInvalid;

    partial void OnHueChanged(double value) => EditFromPicker();
    partial void OnSaturationChanged(double value) => EditFromPicker();
    partial void OnValueChanged(double value) => EditFromPicker();
    partial void OnOpacityChanged(double value) => EditFromPicker();

    private void EditFromPicker()
    {
        if (_syncing) return;
        var c = new HsvColor(1, Hue, Saturation, Value).ToRgb();
        SetSelected(Color.FromArgb(HasOpacity ? (byte)Math.Round(Math.Clamp(Opacity, 0, 100) * 2.55) : (byte)255, c.R, c.G, c.B), fromPicker: true);
    }

    partial void OnHexChanged(string value)
    {
        if (_syncing) return;
        var parsed = ParseHex(value);
        IsHexInvalid = parsed is null;
        if (parsed is not { } p) return;
        var alpha = !HasOpacity ? (byte)255 : p.HasAlpha ? p.Color.A : ColorOf(SelectedToken).A;
        SetSelected(Color.FromArgb(alpha, p.Color.R, p.Color.G, p.Color.B), fromHex: true);
    }

    /// <summary>Leaving the field puts the real value back over anything half typed.</summary>
    public void CommitHex() => Refresh();

    /// <summary>RRGGBB with or without #, or AARRGGBB as theme files write it.</summary>
    internal static (Color Color, bool HasAlpha)? ParseHex(string? text)
    {
        var t = text?.Trim().TrimStart('#') ?? "";
        if (t.Length is not (6 or 8) || !uint.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return null;
        return (Color.FromUInt32(t.Length == 6 ? v | 0xFF000000 : v), t.Length == 8);
    }

    [ObservableProperty] private string? _contrastText;
    [ObservableProperty] private bool _isContrastLow;
    [ObservableProperty] private bool _canResetColor;

    [RelayCommand]
    private void ResetColor() => SetSelected(SelectedToken == ThemeTokens.Solid ? _saved.Solid : _saved.Colors[SelectedToken], merge: false);

    [RelayCommand]
    private void Select(string token) => SelectedToken = token;

    // ===== whole-palette changes =====

    /// <summary>0 = Dark, 1 = Light. Switching rebuilds every colour from the accent: a dark palette with only its
    /// variant flipped is unreadable.</summary>
    public int VariantIndex
    {
        get => _current.IsDark ? 0 : 1;
        set
        {
            var dark = value == 0;
            if (value < 0 || dark == _current.IsDark) return;
            Rebuild(ThemePalette.FitAccent(_current.Colors["Accent"], dark), dark);
        }
    }

    [RelayCommand]
    private void UseSwatch(ThemeSwatchViewModel swatch) => Rebuild(swatch.Color, _current.IsDark);

    /// <summary>Rebuilds the other colours to go with the accent as it is now.</summary>
    [RelayCommand]
    private void MatchAccent() => Rebuild(_current.Colors["Accent"], _current.IsDark);

    private void Rebuild(Color accent, bool isDark)
    {
        var (colors, solid) = ThemePalette.Build(accent, isDark);
        Push(new Snapshot(isDark, colors, solid), edit: null);
    }

    // ===== undo =====

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => Step(_undo, _redo);
    private bool CanUndo() => _undo.Count > 0;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => Step(_redo, _undo);
    private bool CanRedo() => _redo.Count > 0;

    private void Step(List<Snapshot> from, List<Snapshot> to)
    {
        to.Add(_current);
        _current = from[^1];
        from.RemoveAt(from.Count - 1);
        _lastEdit = null;
        Refresh();
    }

    private Color ColorOf(string token) => token == ThemeTokens.Solid ? _current.Solid : _current.Colors[token];

    private void SetSelected(Color color, bool merge = true, bool fromPicker = false, bool fromHex = false)
    {
        if (color == ColorOf(SelectedToken)) return;
        var next = SelectedToken == ThemeTokens.Solid
            ? _current with { Solid = color }
            : _current with { Colors = new Dictionary<string, Color>(_current.Colors) { [SelectedToken] = color } };
        Push(next, merge ? SelectedToken : null, fromPicker, fromHex);
    }

    /// <param name="edit">Changes with the same key in quick succession are one undo step; null never merges.</param>
    private void Push(Snapshot next, string? edit, bool fromPicker = false, bool fromHex = false)
    {
        var now = _clock();
        if (edit is null || edit != _lastEdit || now - _lastEditAt > MergeWindowMs)
        {
            _undo.Add(_current);
            if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        }
        _redo.Clear();
        _lastEdit = edit;
        _lastEditAt = now;
        _current = next;
        Refresh(fromPicker, fromHex);
    }

    // ===== leaving =====

    [RelayCommand(CanExecute = nameof(HasName))]
    private async Task Save()
    {
        Error = null;
        try
        {
            if (HasChanges) await _save(BuildDraft());
            _close();
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            Error = $"Couldn't save the theme: {ex.Message}";
        }
    }

    /// <summary>Back: closes at once when nothing would be lost, else asks.</summary>
    [RelayCommand]
    private void Back()
    {
        var edited = !ReferenceEquals(_current, _saved) || Name.Trim() != _original.Name;
        if (edited) IsConfirmingDiscard = true;
        else _close();
    }

    [RelayCommand] private void KeepEditing() => IsConfirmingDiscard = false;
    [RelayCommand] private void Discard() => _close();

    // ===== keeping the view in step =====

    private ThemeDefinition BuildDraft() => new()
    {
        Id = _original.Id, Name = HasName ? Name.Trim() : _original.Name, IsDark = _current.IsDark,
        Colors = _current.Colors, SolidGlass = _current.Solid,
    };

    /// <param name="fromPicker">The picker made this change: leave its own values alone (rounding would fight the drag).</param>
    /// <param name="fromHex">The hex field made it: don't rewrite what is being typed.</param>
    private void Refresh(bool fromPicker = false, bool fromHex = false)
    {
        Draft = BuildDraft();
        var problems = ContrastReport.Problems(Draft);
        Problems = problems.Select(p => new ThemeProblemViewModel(p.Token,
            $"{ThemeTokens.Find(p.Token).Name} is hard to read on {SurfaceName(p.Surface)} ({Ratio(p.Ratio)}, needs {Ratio(p.Needed)})")).ToList();
        foreach (var (token, vm) in _tokens)
        {
            var color = ColorOf(token);
            if ((vm.Brush as ISolidColorBrush)?.Color != color) vm.Brush = new SolidColorBrush(color);
            vm.IsSelected = token == SelectedToken;
            vm.HasProblem = problems.Any(p => p.Token == token);
        }
        if (Swatches.Count == 0 || Swatches[0].IsDark != _current.IsDark)
            Swatches = ThemePalette.Swatches.Select(s => new ThemeSwatchViewModel(s, _current.IsDark)).ToList();

        var selected = ColorOf(SelectedToken);
        _syncing = true;
        try
        {
            if (!fromPicker)
            {
                var hsv = selected.ToHsv();
                Value = hsv.V;
                if (hsv.V > 0) Saturation = hsv.S;
                if (hsv.V > 0 && hsv.S > 0) Hue = hsv.H;
                Opacity = Math.Round(selected.A / 2.55);
            }
            if (!fromHex)
            {
                Hex = $"#{selected.R:X2}{selected.G:X2}{selected.B:X2}";
                IsHexInvalid = false;
            }
        }
        finally { _syncing = false; }

        var ratio = ContrastReport.WindowOrAccentRatio(Draft, SelectedToken);
        ContrastText = ratio is { } r ? $"{Ratio(r)} on {(SelectedToken == "OnAccent" ? "the accent" : "the window")}" : null;
        IsContrastLow = problems.Any(p => p.Token == SelectedToken);
        CanResetColor = selected != (SelectedToken == ThemeTokens.Solid ? _saved.Solid : _saved.Colors[SelectedToken]);

        OnPropertyChanged(nameof(VariantIndex));
        OnPropertyChanged(nameof(HasChanges));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Rounded down, so a ratio just short of the minimum never reads as meeting it.</summary>
    private static string Ratio(double r) => (Math.Floor(r * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture) + ":1";

    private static string SurfaceName(string surface) => surface switch
    {
        "Glass" => "the window",
        "Bar" => "the bars",
        "Panel" => "panels",
        "Surface" => "buttons",
        "Field" => "fields",
        "Hover" => "hovered rows",
        "Sel" => "selected rows",
        "Menu" => "menus",
        _ => "the accent",
    };
}
