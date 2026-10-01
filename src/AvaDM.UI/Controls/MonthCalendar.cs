using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace AvaDM.UI.Controls;

/// <summary>
/// A compact month calendar for the "Pick date and time…" popover, drawn from the app's own button and text styles so it
/// matches every other control (the stock Calendar can't be themed from the design tokens). Weeks start on Monday; days
/// before <see cref="MinimumDate"/> are disabled.
/// </summary>
public class MonthCalendar : UserControl
{
    public static readonly StyledProperty<DateTimeOffset?> SelectedDateProperty =
        AvaloniaProperty.Register<MonthCalendar, DateTimeOffset?>(nameof(SelectedDate), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<DateTime> MinimumDateProperty =
        AvaloniaProperty.Register<MonthCalendar, DateTime>(nameof(MinimumDate), DateTime.Today);

    private DateTime _month;
    private readonly TextBlock _title = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly UniformGrid _days = new() { Columns = 7, Rows = 6 };

    public MonthCalendar()
    {
        _month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _title.Classes.Add("strong");

        var prev = NavButton("ChevronLeft", "Previous month", -1);
        var next = NavButton("ChevronRight", "Next month", 1);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(prev);
        Grid.SetColumn(_title, 1);
        header.Children.Add(_title);
        Grid.SetColumn(next, 2);
        header.Children.Add(next);

        var weekdays = new UniformGrid { Columns = 7, Rows = 1 };
        foreach (var name in new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" })
        {
            var tb = new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, Height = 24 };
            tb.Classes.Add("label");
            weekdays.Children.Add(tb);
        }

        Content = new StackPanel { Width = 7 * 40, Children = { header, weekdays, _days } };
        Rebuild();
    }

    public DateTimeOffset? SelectedDate { get => GetValue(SelectedDateProperty); set => SetValue(SelectedDateProperty, value); }
    public DateTime MinimumDate { get => GetValue(MinimumDateProperty); set => SetValue(MinimumDateProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedDateProperty)
        {
            if (SelectedDate is { } d)
                _month = new DateTime(d.Year, d.Month, 1);
            Rebuild();
        }
        else if (change.Property == MinimumDateProperty)
        {
            Rebuild();
        }
    }

    private Button NavButton(string glyph, string name, int direction)
    {
        var button = new Button { Content = new Icon { Glyph = glyph, Size = 14 } };
        button.Classes.Add("iconSm");
        button.Classes.Add("ghost");
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            _month = _month.AddMonths(direction);
            Rebuild();
        };
        return button;
    }

    private void Rebuild()
    {
        _title.Text = _month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        _days.Children.Clear();

        var offset = ((int)_month.DayOfWeek + 6) % 7; // Monday = 0
        var first = _month.AddDays(-offset);
        for (var i = 0; i < 42; i++)
        {
            var date = first.AddDays(i);
            var button = new Button
            {
                Content = date.Day.ToString(CultureInfo.InvariantCulture),
                IsEnabled = date >= MinimumDate.Date,
            };
            button.Classes.Add("dayCell");
            if (date.Month != _month.Month) button.Classes.Add("other");
            if (date == DateTime.Today) button.Classes.Add("today");
            if (SelectedDate is { } sel && sel.Date == date) button.Classes.Add("selected");
            var captured = date;
            button.Click += (_, _) =>
            {
                var time = SelectedDate?.TimeOfDay ?? TimeSpan.Zero;
                SelectedDate = new DateTimeOffset(captured.Add(time), DateTimeOffset.Now.Offset);
            };
            _days.Children.Add(button);
        }
    }
}
