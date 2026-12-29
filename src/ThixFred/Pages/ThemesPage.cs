using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixFred.Controls;
using ThixFred.Core.Business;
using ThixFred.Core.Models;
using ThixFred.Launcher;

namespace ThixFred.Pages;

/// <summary>
/// The themes of the launcher: the built-in ones and the user's own (also from the store). A row shows the colours of the theme
/// and "Verwenden"; opening it shows the editor (built-in themes: to look at and to duplicate). "Wie das System" follows light
/// and dark of the system.
/// </summary>
public sealed class ThemesPage : UserControl, IRefreshable, ISearchable
{
    private static string[] Filters => [T("Alle", "All"), T("Eingebaut", "Built-in"), T("Eigene", "Your own"), T("Hell", "Light"), T("Dunkel", "Dark")];
    private static string[] Sortings => ["Name", T("Zuletzt geändert", "Last changed")];

    private readonly MainWindow _window;
    private readonly ListLayout _layout;

    public ThemesPage(MainWindow window)
    {
        _window = window;
        var toolbar = new ListToolbar(T("Themes durchsuchen", "Search themes"), Filters, Sortings);
        var list = new EntityList(T("Kein Theme passt zur Suche.", "No theme matches the search."));
        list.AddTile("plus", T("Neues Theme", "New theme"), T("Eigene Farben, Ecken, Schrift – mit Live-Vorschau", "Your own colors, corners, font – with live preview"), () => Open(ThemeService.LightId, asNew: true));
        list.AddTile("store", T("Mehr im Store", "More in the store"), T("Weitere Themes zum Installieren", "More themes to install"), () => _window.ShowStore(StoreItemKind.Theme));
        _layout = new ListLayout("Themes", T("So sieht der Launcher aus. Eigene Themes kommen mit der Cloud auf deine anderen Computer, weitere gibt es im Store.", "This is how the launcher looks. Your own themes come to your other computers with the cloud, more are in the store."), toolbar, list, "themes");
        _layout.AddActions(
            Ui.Button("plus", T("Neues Theme", "New theme"), "MatButton.Primary", () => Open(ThemeService.LightId, asNew: true)),
            Ui.Button("monitor", T("Wie das System verwenden", "Follow the system"), click: () => Apply(() => ThemeService.Use(LauncherTheme.SystemId))),
            Ui.Button("store", T("Themes im Store", "Themes in the store"), click: () => _window.ShowStore(StoreItemKind.Theme)));
        toolbar.Changed += (_, _) => Refresh();
        list.Opened += (_, id) => Open(id, asNew: false);
        Content = Ui.Page(_layout, double.PositiveInfinity);
        ThemeService.Changed += (_, _) => Ui.Post(Refresh);
        Refresh();
    }

    public EntityList List => _layout.List;

    public void FocusSearch() => _layout.Toolbar.SearchBox.Focus();

    public void Refresh()
    {
        var chosen = Core.Business.SettingsService.Get().LauncherThemeId;
        var all = ThemeService.List();
        var toolbar = _layout.Toolbar;
        var shown = all.Where(theme => toolbar.FilterIndex switch
            {
                1 => theme.IsBuiltIn,
                2 => !theme.IsBuiltIn,
                3 => !theme.IsDark,
                4 => theme.IsDark,
                _ => true,
            })
            .Where(theme => toolbar.Matches(theme.Name, theme.Author, theme.Id));
        shown = toolbar.SortIndex == 1 ? shown.OrderByDescending(theme => theme.UpdatedAt) : shown.OrderBy(theme => theme.Name, StringComparer.CurrentCultureIgnoreCase);
        _layout.List.Show(shown.Select(theme => Row(theme, chosen)).ToList(), all.Count);
        _layout.Message.Show(chosen == LauncherTheme.SystemId
            ? T("Der Launcher folgt dem System: ThixFred Hell oder ThixFred Dunkel.", "The launcher follows the system: ThixFred Hell or ThixFred Dunkel.")
            : F("Der Launcher verwendet „{0}“.", "The launcher uses “{0}”.", ThemeService.Find(chosen)?.Name ?? chosen), InfoSeverity.Info);
    }

    private EntityRow Row(LauncherTheme theme, string chosen)
    {
        var badges = new List<string> { theme.IsBuiltIn ? T("Eingebaut", "Built-in") : T("Eigenes", "Your own"), theme.IsDark ? T("Dunkel", "Dark") : T("Hell", "Light") };
        if (theme.Id == chosen)
        {
            badges.Insert(0, T("in Verwendung", "in use"));
        }

        var backdrop = theme.Backdrop switch { ThemeBackdrop.Acrylic => T("Glas (Acryl)", "Glass (acrylic)"), ThemeBackdrop.Mica => T("Glas (Mica)", "Glass (Mica)"), _ when !theme.Shadow && theme.CornerRadius == 0 => T("Flach und eckig", "Flat and square"), _ => T("Deckend", "Opaque") };
        var subtitle = F("{0} · Schrift {1:0} px · Breite {2:0} px", "{0} · font {1:0} px · width {2:0} px", backdrop, theme.FontSize, theme.Width)
                       + (theme.Author.Length > 0 && !theme.IsBuiltIn ? $" · {theme.Author}" : "");
        return new EntityRow(theme.Id, "palette", theme.Name, subtitle)
        {
            Badges = badges,
            Leading = () => Swatch(theme),
            Banner = () => Preview(theme),
            Trailing = () =>
            {
                var use = Ui.Button("check", T("Verwenden", "Use"), click: () => Apply(() => ThemeService.Use(theme.Id)));
                use.IsEnabled = theme.Id != chosen;
                return use;
            },
        };
    }

    /// <summary>The launcher of a theme in small (the band of its tile): the search line, the chosen row, another row.</summary>
    internal static Control Preview(LauncherTheme theme)
    {
        var radius = Math.Min(theme.CornerRadius, 10);
        var selectionText = theme.SelectionText.Length > 0 ? theme.SelectionText : theme.Text;
        Border Bar(double width, string colour, double height = 5) => new()
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(radius == 0 ? 0 : height / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Background = LauncherView.Brush(colour),
        };

        Border Glyph(string colour) => new()
        {
            Width = 10,
            Height = 10,
            Margin = new Thickness(0, 0, 7, 0),
            CornerRadius = new CornerRadius(Math.Min(radius, 3)),
            Background = LauncherView.Brush(colour),
        };

        var chosen = new Border
        {
            Height = 20,
            Padding = new Thickness(7, 0),
            CornerRadius = new CornerRadius(Math.Min(radius, 5)),
            Background = LauncherView.Brush(theme.Selection),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyph(theme.SelectionText.Length > 0 ? theme.SelectionText : theme.Accent), Bar(70, selectionText) } },
        };
        var other = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0), Children = { Glyph(theme.MutedText), Bar(56, theme.MutedText) } };
        return new Border
        {
            Width = 180,
            Height = 76,
            Padding = new Thickness(8, 9),
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(1),
            Background = LauncherView.Brush(theme.Background.Length == 9 ? "#FF" + theme.Background[3..] : theme.Background),
            BorderBrush = LauncherView.Brush(theme.Border),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 2), Children = { Bar(2, theme.Accent, 12), new Border { Width = 6 }, Bar(84, theme.Text, 6) } },
                    chosen,
                    other,
                },
            },
        };
    }

    /// <summary>The colours of a theme as a small tile (background, a line of text, the accent).</summary>
    internal static Control Swatch(LauncherTheme theme) => new Border
    {
        Width = 36,
        Height = 36,
        CornerRadius = new CornerRadius(9),
        BorderThickness = new Thickness(1),
        Background = LauncherView.Brush(theme.Background.Length == 9 ? "#FF" + theme.Background[3..] : theme.Background),
        BorderBrush = LauncherView.Brush(theme.Border),
        Child = new StackPanel
        {
            Margin = new Thickness(7, 9),
            Spacing = 4,
            Children =
            {
                new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = LauncherView.Brush(theme.Text) },
                new Border { Height = 4, Width = 14, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Background = LauncherView.Brush(theme.Accent) },
            },
        },
    };

    private void Open(string id, bool asNew)
    {
        if (ThemeService.Find(id) is not { } theme)
        {
            return;
        }

        _window.OpenPage(new ThemeEditPage(_window, asNew ? theme with { Id = "", Name = "", IsBuiltIn = false, Author = "" } : theme));
    }

    private void Apply(Action change)
    {
        try
        {
            change();
            Refresh();
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}

/// <summary>
/// The editor of a theme, with the launcher as a live preview at its side. Tabs: Farben (six colours) and Form (backdrop, corners,
/// type, width, inner space, dark). Built-in themes cannot be changed: Duplizieren makes an own copy.
/// Buttons: Speichern, Verwenden, Duplizieren, Zurück … Löschen.
/// </summary>
public sealed class ThemeEditPage : UserControl
{
    private static readonly ThemeBackdrop[] Backdrops = [ThemeBackdrop.Solid, ThemeBackdrop.Acrylic, ThemeBackdrop.Mica];

    private readonly MainWindow _window;
    private readonly LauncherTheme _theme;
    private readonly EditLayout _layout;
    private readonly LauncherView _preview = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Dictionary<string, TextBox> _colors = [];
    private readonly TextBox _name = new();
    private readonly ComboBox _backdrop = new() { MinWidth = 260 };
    private readonly NumericUpDown _radius = Number(0, 32, 1);
    private readonly NumericUpDown _fontSize = Number(14, 40, 1);
    private readonly NumericUpDown _width = Number(480, 1200, 10);
    private readonly NumericUpDown _padding = Number(0, 32, 1);
    private readonly ToggleSwitch _dark;
    private readonly ToggleSwitch _shadow;

    public ThemeEditPage(MainWindow window, LauncherTheme theme)
    {
        _window = window;
        _theme = theme;
        var isNew = theme.Id.Length == 0;
        _layout = new EditLayout(isNew ? T("Neues Theme", "New theme") : theme.Name,
            theme.IsBuiltIn ? T("Ein eingebautes Theme – zum Ändern „Duplizieren“.", "A built-in theme – to change it, “Duplicate”.") : T("Farben sind #RRGGBB oder mit Deckkraft #AARRGGBB (AA: 00 durchsichtig … FF deckend).", "Colors are #RRGGBB or with opacity #AARRGGBB (AA: 00 transparent … FF opaque)."));

        _name.Text = theme.Name;
        AutomationProperties.SetName(_name, "Name");
        _backdrop.ItemsSource = new[] { T("Deckend", "Opaque"), T("Glas (Acryl)", "Glass (acrylic)"), T("Glas (Mica, nur Windows 11)", "Glass (Mica, Windows 11 only)") };
        _backdrop.SelectedIndex = Array.IndexOf(Backdrops, theme.Backdrop);
        _radius.Value = (decimal)theme.CornerRadius;
        _fontSize.Value = (decimal)theme.FontSize;
        _width.Value = (decimal)theme.Width;
        _padding.Value = (decimal)theme.Padding;
        _dark = Ui.Switch(T("Dunkles Theme", "Dark theme"), theme.IsDark, _ => Preview());
        _shadow = Ui.Switch(T("Schatten", "Shadow"), theme.Shadow, _ => Preview());

        var colorGrid = new Avalonia.Controls.Primitives.UniformGrid { Columns = 2, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        var colors = new StackPanel { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        if (!theme.IsBuiltIn)
        {
            colors.Children.Add(Ui.Field("Name", _name, nameof(LauncherTheme.Name)));
        }

        colors.Children.Add(colorGrid);

        foreach (var (field, label, value) in new[]
                 {
                     (nameof(LauncherTheme.Background), T("Hintergrund", "Background"), theme.Background),
                     (nameof(LauncherTheme.Text), "Text", theme.Text),
                     (nameof(LauncherTheme.MutedText), T("Text, gedämpft", "Text, muted"), theme.MutedText),
                     (nameof(LauncherTheme.Accent), T("Akzent", "Accent"), theme.Accent),
                     (nameof(LauncherTheme.Selection), T("Auswahl", "Selection"), theme.Selection),
                     (nameof(LauncherTheme.Border), T("Rand", "Border"), theme.Border),
                     (nameof(LauncherTheme.SelectionText), T("Text der Auswahl (leer: wie Text)", "Selection text (empty: like Text)"), theme.SelectionText),
                 })
        {
            colorGrid.Children.Add(ColorField(field, label, value));
        }

        var form = new StackPanel { MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Left };
        form.Children.Add(Ui.Field(T("Hintergrund des Fensters", "Window background"), _backdrop, nameof(LauncherTheme.Backdrop), T("Glas lässt den Desktop verschwommen durchscheinen; der Hintergrund färbt es.", "Glass lets the desktop show through blurred; the background tints it.")));
        form.Children.Add(Ui.Field(T("Ecken (px)", "Corners (px)"), _radius, nameof(LauncherTheme.CornerRadius)));
        form.Children.Add(Ui.Field(T("Schriftgröße der Suche (px)", "Search font size (px)"), _fontSize, nameof(LauncherTheme.FontSize)));
        form.Children.Add(Ui.Field(T("Breite (px)", "Width (px)"), _width, nameof(LauncherTheme.Width)));
        form.Children.Add(Ui.Field(T("Innenabstand (px)", "Padding (px)"), _padding, nameof(LauncherTheme.Padding)));
        form.Children.Add(Ui.Row(T("Schatten", "Shadow"), T("Nur bei deckendem Hintergrund (Glas wirft den des Systems). Flache, eckige Themes wie „Kante“ haben keinen.", "Only with an opaque background (glass casts the system’s). Flat, square themes like “Kante” have none."), _shadow));
        form.Children.Add(Ui.Row(T("Dunkles Theme", "Dark theme"), T("Bildlaufleisten und Tooltips dunkel.", "Dark scrollbars and tooltips."), _dark, last: true));

        _layout.AddTab(T("Farben", "Colors"), colors);
        _layout.AddTab(T("Form", "Shape"), form);
        foreach (var control in _colors.Values.Cast<Control>().Concat([_name, _backdrop, _radius, _fontSize, _width, _padding]))
        {
            control.IsEnabled = !theme.IsBuiltIn;
        }

        _dark.IsEnabled = !theme.IsBuiltIn;
        _shadow.IsEnabled = !theme.IsBuiltIn;
        _backdrop.SelectionChanged += (_, _) => Preview();
        foreach (var number in new[] { _radius, _fontSize, _width, _padding })
        {
            number.ValueChanged += (_, _) => Preview();
        }

        if (!theme.IsBuiltIn)
        {
            _layout.AddAction("check", T("Speichern", "Save"), () => Save(use: false), "MatButton.Primary");
        }

        _layout.AddAction("palette", theme.IsBuiltIn ? T("Verwenden", "Use") : T("Speichern und verwenden", "Save and use"), () =>
        {
            if (theme.IsBuiltIn)
            {
                Run(() => ThemeService.Use(theme.Id));
            }
            else
            {
                Save(use: true);
            }
        }, theme.IsBuiltIn ? "MatButton.Primary" : null);
        if (!isNew)
        {
            _layout.AddAction("copy", T("Duplizieren", "Duplicate"), () => Run(() => _window.OpenPage(new ThemeEditPage(_window, ThemeService.Duplicate(theme.Id)))));
        }

        _layout.AddAction("back", T("Zurück", "Back"), window.GoBack);
        if (!isNew && !theme.IsBuiltIn)
        {
            _layout.AddAction("trash", T("Löschen", "Delete"), () => _ = DeleteAsync(), "MatButton.Danger", separated: true);
        }

        // the preview with sample results above the tabs: every change shows at once
        _preview.ShowResults(SampleResults());
        _preview.SearchBox.Text = "vis";
        _preview.KeyHint = HotkeyService.Display(HotkeyService.Shown(SettingsService.Get()));
        var previewHost = new Border
        {
            Padding = new Thickness(20),
            Margin = new Thickness(0, 14, 0, 0),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new LayoutTransformControl { LayoutTransform = new ScaleTransform(0.75, 0.75), Child = _preview },
        }.Use(Border.BackgroundProperty, "Mat.Bg2");
        AutomationProperties.SetName(previewHost, T("Vorschau", "Preview"));
        _layout.Children.Insert(_layout.Children.IndexOf(_layout.Message), previewHost);
        Content = Ui.Page(_layout, 900);
        Preview();
    }

    public LauncherView PreviewView => _preview;

    /// <summary>What the editor holds now (not saved).</summary>
    private LauncherTheme Current => _theme with
    {
        Name = _name.Text ?? "",
        Background = _colors[nameof(LauncherTheme.Background)].Text ?? "",
        Text = _colors[nameof(LauncherTheme.Text)].Text ?? "",
        MutedText = _colors[nameof(LauncherTheme.MutedText)].Text ?? "",
        Accent = _colors[nameof(LauncherTheme.Accent)].Text ?? "",
        Selection = _colors[nameof(LauncherTheme.Selection)].Text ?? "",
        Border = _colors[nameof(LauncherTheme.Border)].Text ?? "",
        SelectionText = (_colors[nameof(LauncherTheme.SelectionText)].Text ?? "").Trim(),
        Shadow = _shadow.IsChecked == true,
        Backdrop = Backdrops[Math.Max(0, _backdrop.SelectedIndex)],
        CornerRadius = (double)(_radius.Value ?? 0),
        FontSize = (double)(_fontSize.Value ?? 24),
        Width = (double)(_width.Value ?? 720),
        Padding = (double)(_padding.Value ?? 10),
        IsDark = _dark.IsChecked == true,
    };

    private Control ColorField(string field, string label, string value)
    {
        var box = new TextBox { Text = value, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
        box.Use(TextBox.FontFamilyProperty, "Mat.Mono");
        AutomationProperties.SetName(box, label);
        var swatch = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(10, 0, 0, 0) }
            .Use(Border.BorderBrushProperty, "Mat.Border");
        void Paint() => swatch.Background = ThemeService.IsColor(box.Text) ? LauncherView.Brush(box.Text!) : null;
        box.TextChanged += (_, _) =>
        {
            Paint();
            Preview();
        };
        Paint();
        _colors[field] = box;
        var formField = Ui.Field(label, new StackPanel { Orientation = Orientation.Horizontal, Children = { box, swatch } }, field);
        formField.Margin = new Thickness(0, 0, 24, 0);
        return formField;
    }

    private void Preview()
    {
        if (_colors.Count < 7)
        {
            return;
        }

        var current = Current;
        if (new[] { current.Background, current.Text, current.MutedText, current.Accent, current.Selection, current.Border }.All(ThemeService.IsColor) &&
            (current.SelectionText.Length == 0 || ThemeService.IsColor(current.SelectionText)))
        {
            // the glass is not shown in the preview: the background as the system would tint it, without the shadow
            _preview.ApplyTheme(current with { Background = current.Background.Length == 9 && current.Backdrop != ThemeBackdrop.Solid ? "#FF" + current.Background[3..] : current.Background });
            _preview.ShowResults(SampleResults());
        }
    }

    private void Save(bool use)
    {
        try
        {
            _layout.ClearErrors();
            var saved = ThemeService.Save(Current);
            if (use)
            {
                ThemeService.Use(saved.Id);
            }

            _window.GoBack();
        }
        catch (BusinessException exception)
        {
            _layout.ShowError(exception);
        }
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    private async Task DeleteAsync()
    {
        if (!await Dialogs.ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ löschen?", "Delete “{0}”?", _theme.Name), T("Das Theme wird gelöscht – mit der Cloud auf all deinen Computern.", "The theme is deleted – with the cloud, on all your computers."), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        Run(() =>
        {
            ThemeService.Delete(_theme.Id);
            _window.GoBack();
        });
    }

    private static NumericUpDown Number(double minimum, double maximum, double step) => new()
    {
        Minimum = (decimal)minimum,
        Maximum = (decimal)maximum,
        Increment = (decimal)step,
        FormatString = "0",
        MinWidth = 160,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>What the preview shows (and the snapshots): a search for "vis".</summary>
    internal static IReadOnlyList<SearchResult> SampleResults() =>
    [
        new SearchResult { Id = "a", Title = "Visual Studio Code", Subtitle = "C:\\Program Files\\Microsoft VS Code\\Code.exe", Kind = ResultKind.Application, Icon = ResultIcon.Of("code"), Action = new LaunchAction(T("Öffnen", "Open"), LaunchActionKind.Open, "x"), AlternateAction = new LaunchAction(T("Als Administrator öffnen", "Open as administrator"), LaunchActionKind.OpenAsAdministrator, "x") },
        new SearchResult { Id = "b", Title = "Visio", Subtitle = "Microsoft 365", Kind = ResultKind.Application, Icon = ResultIcon.Of("layers"), Action = new LaunchAction(T("Öffnen", "Open"), LaunchActionKind.Open, "x") },
        new SearchResult { Id = "c", Title = T("„vis“ mit Google suchen", "Search Google for “vis”"), Subtitle = "https://www.google.com/search?q=vis", Kind = ResultKind.WebSearch, Icon = ResultIcon.Of("search"), Action = new LaunchAction(T("Suchen", "Search"), LaunchActionKind.Open, "x") },
    ];
}
