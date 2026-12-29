using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixFred.Controls;
using ThixFred.Core.Business;
using ThixFred.Core.Models;

namespace ThixFred.Pages;

/// <summary>
/// The store: plugins and themes to install. The toolbar searches, filters (plugins, themes, installed, updates) and sorts; tiles
/// (default) or rows, each with its install / update button; opening one shows its page. The catalog loads when the page is shown (at most once an hour,
/// "Aktualisieren" asks again).
/// </summary>
public sealed class StorePage : UserControl, IRefreshable, ISearchable
{
    private static string[] Filters => [T("Alles", "All"), "Plugins", "Themes", T("Installiert", "Installed"), T("Updates verfügbar", "Updates available")];
    private static string[] Sortings => ["Name", T("Zuletzt aktualisiert", "Last updated")];

    private readonly MainWindow _window;
    private readonly ListLayout _layout;
    private IReadOnlyList<StoreListing> _listings = [];
    private bool _isLoading;

    public StorePage(MainWindow window)
    {
        _window = window;
        var toolbar = new ListToolbar(T("Store durchsuchen", "Search the store"), Filters, Sortings);
        var list = new EntityList(T("Nichts gefunden.", "Nothing found."));
        _layout = new ListLayout("Store", T("Plugins und Themes für ThixFred. Jedes Paket wird vor der Installation geprüft (Prüfsumme); mit der Cloud kommt es auch auf deine anderen Computer.", "Plugins and themes for ThixFred. Every package is checked before it is installed (checksum); with the cloud it also comes to your other computers."), toolbar, list, "store");
        _layout.AddActions(
            Ui.Button("refresh", T("Aktualisieren", "Refresh"), click: () => _ = LoadAsync(refresh: true)),
            Ui.Button("plug", T("Installierte Plugins", "Installed plugins"), click: () => _window.ShowOn(AppCommand.Plugins)));
        toolbar.Changed += (_, _) => Show();
        list.Opened += (_, id) =>
        {
            if (_listings.FirstOrDefault(listing => listing.Item.Id == id) is { } listing)
            {
                _window.OpenPage(new StoreItemPage(_window, listing));
            }
        };
        Content = Ui.Page(_layout, double.PositiveInfinity);
        StoreService.Changed += (_, _) => Ui.Post(() => _ = LoadAsync(refresh: false));
    }

    public EntityList List => _layout.List;

    public void FocusSearch() => _layout.Toolbar.SearchBox.Focus();

    public ListToolbar Toolbar => _layout.Toolbar;

    /// <summary>Shows only plugins or only themes (null: everything).</summary>
    public void ShowKind(StoreItemKind? kind) => _layout.Toolbar.FilterIndex = kind switch
    {
        StoreItemKind.Plugin => 1,
        StoreItemKind.Theme => 2,
        _ => 0,
    };

    public void Refresh() => _ = LoadAsync(refresh: false);

    /// <summary>Shows a catalog without asking the store (snapshots).</summary>
    internal void ShowListings(IReadOnlyList<StoreListing> listings)
    {
        _listings = listings;
        _layout.Message.Hide();
        Show();
    }

    private async Task LoadAsync(bool refresh)
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        try
        {
            _layout.Message.Show(T("Lade den Store …", "Loading the store …"), InfoSeverity.Info);
            _listings = await StoreService.LoadAsync(refresh);
            _layout.Message.Hide();
        }
        catch (BusinessException exception)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Warning);
        }
        finally
        {
            _isLoading = false;
        }

        Show();
    }

    private void Show()
    {
        var toolbar = _layout.Toolbar;
        var shown = _listings.Where(listing => toolbar.FilterIndex switch
            {
                1 => listing.Item.Kind == StoreItemKind.Plugin,
                2 => listing.Item.Kind == StoreItemKind.Theme,
                3 => listing.IsInstalled,
                4 => listing.HasUpdate,
                _ => true,
            })
            .Where(listing => toolbar.Matches(listing.Item.Name, listing.Item.Description, listing.Item.Keyword, listing.Item.Author));
        shown = toolbar.SortIndex == 1
            ? shown.OrderByDescending(listing => listing.Item.UpdatedAt)
            : shown.OrderBy(listing => listing.Item.Name, StringComparer.CurrentCultureIgnoreCase);
        _layout.List.Show(shown.Select(Row).ToList(), _listings.Count);
    }

    private EntityRow Row(StoreListing listing)
    {
        var item = listing.Item;
        var badges = new List<string> { item.Kind == StoreItemKind.Theme ? "Theme" : "Plugin", $"v{item.Version}" };
        if (item.Keyword.Length > 0)
        {
            badges.Insert(0, item.Keyword);
        }

        if (listing.HasUpdate)
        {
            badges.Add(F("Update (installiert: v{0})", "Update (installed: v{0})", listing.InstalledVersion));
        }
        else if (listing.IsInstalled)
        {
            badges.Add(T("installiert", "installed"));
        }

        return new EntityRow(item.Id, item.Kind == StoreItemKind.Theme ? "palette" : item.Icon, item.Name, item.Description)
        {
            Badges = badges,
            IsMuted = !listing.IsSupported,
            Trailing = () => InstallButton(listing, () => Show()),
        };
    }

    /// <summary>Installieren / Aktualisieren / Installiert: one button for the row and the page of an entry.</summary>
    internal static Control InstallButton(StoreListing listing, Action done, Action<string>? showError = null)
    {
        if (!listing.IsSupported)
        {
            return Ui.Text(T("Nicht für dieses System", "Not for this system"), "MatText.Faint", wrap: false);
        }

        if (listing.IsInstalled && !listing.HasUpdate)
        {
            return new Controls.IconLabel { Icon = "check", Text = T("Installiert", "Installed") };
        }

        Button? button = null;
        button = Ui.Button("download", listing.HasUpdate ? T("Aktualisieren", "Update") : T("Installieren", "Install"), listing.HasUpdate ? "MatButton.Primary" : null, async () =>
        {
            button!.IsEnabled = false;
            try
            {
                await StoreService.InstallAsync(listing.Item);
                done();
            }
            catch (BusinessException exception)
            {
                showError?.Invoke(exception.Message);
                if (showError is null)
                {
                    App.Instance.Notify("Store", exception.Message, isWarning: true);
                }

                button.IsEnabled = true;
            }
        });
        return button;
    }
}

/// <summary>The page of a store entry: what it is and does (Übersicht), its facts (Details); Installieren / Aktualisieren, Zurück … Entfernen.</summary>
public sealed class StoreItemPage : UserControl
{
    public StoreItemPage(MainWindow window, StoreListing listing)
    {
        var item = listing.Item;
        var layout = new EditLayout(item.Name, item.Description);
        var overview = new StackPanel { Spacing = 10, MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        overview.Children.Add(Ui.Text(item.Kind == StoreItemKind.Theme
            ? T("Ein Theme ändert das Aussehen des Launchers. Nach der Installation unter Themes auswählen.", "A theme changes how the launcher looks. After installing, choose it under Themes.")
            : item.Keyword.Length > 0
                ? F("Tippe im Launcher „{0}“ und dahinter, was das Plugin bekommt.", "In the launcher, type “{0}” followed by what the plugin gets.", item.Keyword)
                : T("Das Plugin antwortet auf jede Suche.", "The plugin answers every search.")));
        overview.Children.Add(Ui.Text(T("Plugins führen Skripte auf deinem Computer aus. Installiere nur, was du verstehst oder wem du vertraust.", "Plugins run scripts on your computer. Only install what you understand or whom you trust."), "MatText.Muted"));
        layout.AddTab(T("Übersicht", "Overview"), overview);

        var facts = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        var row = 0;
        foreach (var (label, value) in new[]
                 {
                     (T("Art", "Type"), item.Kind == StoreItemKind.Theme ? "Theme" : "Plugin"),
                     ("Version", item.Version),
                     (T("Installiert", "Installed"), listing.InstalledVersion ?? T("nein", "no")),
                     (T("Autor", "Author"), item.Author),
                     (T("Systeme", "Systems"), item.Platforms.Count == 0 ? T("Windows, macOS und Linux", "Windows, macOS and Linux") : string.Join(", ", item.Platforms)),
                     (T("Aktualisiert", "Updated"), item.UpdatedAt == default ? "" : Ui.FormatDateTime(item.UpdatedAt)),
                     (T("Prüfsumme (SHA-256)", "Checksum (SHA-256)"), item.Sha256),
                     (T("Webseite", "Website"), item.Homepage),
                 })
        {
            if (value.Length == 0)
            {
                continue;
            }

            facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var name = Ui.Text(label, "MatText.Muted", wrap: false);
            name.Margin = new Thickness(0, 4, 24, 4);
            var text = new SelectableTextBlock { Text = value, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 4) };
            Grid.SetRow(name, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            facts.Children.Add(name);
            facts.Children.Add(text);
            row++;
        }

        layout.AddTab("Details", new Border { Child = facts }.Themed("MatCard"));
        var install = StorePage.InstallButton(listing, window.GoBack, message => layout.Message.Show(message, InfoSeverity.Error));
        if (install is Button)
        {
            layout.Actions.Children.Add(install);
        }

        layout.AddAction("back", T("Zurück", "Back"), window.GoBack);
        if (listing.IsInstalled)
        {
            layout.AddAction("trash", T("Entfernen", "Remove"), async () =>
            {
                if (!await Dialogs.ConfirmDialog.AskAsync(Ui.WindowOf(this), F("{0} entfernen?", "Remove {0}?", item.Name), T("Es wird von diesem Computer entfernt – mit der Cloud auch von deinen anderen.", "It is removed from this computer – with the cloud, also from your others."), T("Entfernen", "Remove"), isDestructive: true))
                {
                    return;
                }

                try
                {
                    StoreService.Uninstall(item.Id);
                    window.GoBack();
                }
                catch (Exception exception) when (exception is BusinessException or IOException)
                {
                    layout.Message.Show(exception.Message, InfoSeverity.Error);
                }
            }, "MatButton.Danger", separated: true);
        }

        Content = Ui.Page(layout, 820);
    }
}
