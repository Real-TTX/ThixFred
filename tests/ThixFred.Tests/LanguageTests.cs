using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixFred.Core.Business;
using ThixFred.Core.Models;
using ThixFred.Launcher;
using ThixFred.Pages;

namespace ThixFred.Tests;

/// <summary>The tests that switch the language of the process run alone: every other test reads the German texts.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>
/// ThixFred in English (MatDesign docs/LANGUAGES.md, section 6): every page and every tab of the settings window, the edit pages of a plugin, a script, a theme,
/// a web search and a store item, the launcher in its states (recent, programs, calculation, terminal, closing programs, a system command and its question,
/// web searches, an address) and – on Windows – the setup show no German text: no ä, ö, ü or ß and none of the German words of <see cref="GermanWord"/>.
/// The texts read are what a person reads or hears: the text of a text block, the content and header of a control, a watermark, a tooltip, the name for a
/// screen reader, the title, description, label and hint of MatDesktop's rows and fields. The sample data (programs, running programs, scripts, the store's
/// plugins, themes and web searches – names and descriptions from JSON or from the user) is data and stays as it is: <see cref="DataTexts"/>.
/// The tray menu is not drawn here (it needs the running app); its texts are pairs like the rest.
/// </summary>
[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>Texts that are German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    private readonly TestData _data;

    public LanguageTests()
    {
        // English before the test data, so what the fresh data folder makes is made in the language of the program
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|Programm|Programme|Skript|Skripte|Schlüsselwort|Websuche|Websuchen|Suche|Suchen|Ergebnis|Ergebnisse|Treffer|Einstellungen|Allgemein|Erweitert|Speichern|Zurück|Abbrechen|Ausführen|Ausgabe|Testen|Weiter|Öffnen|Kopieren|Ordner|Datei|Dateien|Papierkorb|Neu|Eigenes|Eingebaut|Strg|Umschalt|Uhr|Anmelden|Abmelden|Trennen|Verbinden|Beenden|Schließen)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public void Every_page_tab_and_edit_page_speak_english()
    {
        Assert.False(MatLanguage.IsGerman);
        SampleData.Create();
        var data = DataTexts(_data);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = new MainWindow { Width = 1200, Height = 800 };
        window.ShowOn(AppCommand.Plugins);
        Settle(window);

        void Look(string where) => LookAt(window, where, data, found, everyTab: true);

        foreach (var page in new[] { AppCommand.Plugins, AppCommand.Store, AppCommand.Themes, AppCommand.WebSearches })
        {
            window.ShowOn(page);
            if (page == AppCommand.Store)
            {
                window.StorePage.ShowListings(SampleData.StoreListings);
            }

            Look(page.ToString());
        }

        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.SearchTab, SettingsPage.CloudTab, SettingsPage.UpdatesTab })
        {
            window.ShowSettings(tab);
            Look($"Settings, {tab}");
        }

        window.ShowAbout();
        Look("About");

        foreach (var plugin in PluginService.List())
        {
            window.OpenPage(plugin.Id.StartsWith("script:", StringComparison.Ordinal) && ScriptService.Find(plugin.Id["script:".Length..]) is { } script
                ? new ScriptEditPage(window, script)
                : new PluginEditPage(window, plugin));
            Look($"Plugin {plugin.Id}");
        }

        window.OpenPage(new ScriptEditPage(window, ScriptService.Template(ScriptLanguage.PowerShell)));
        Look("New script");
        window.OpenPage(new ThemeEditPage(window, ThemeService.List().First()));
        Look("Theme");
        window.OpenPage(new WebSearchEditPage(window, null));
        Look("New web search");
        window.OpenPage(new WebSearchEditPage(window, WebSearchService.List().First()));
        Look("Web search");
        window.OpenPage(new StoreItemPage(window, SampleData.StoreListings[0]));
        Look("Store item");

        window.IsExiting = true;
        window.Close();
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_launcher_speaks_english_in_every_state()
    {
        Assert.False(MatLanguage.IsGerman);
        SampleData.Create();
        var data = DataTexts(_data);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var launcher = new LauncherWindow();

        void Show(string query)
        {
            launcher.ShowLauncher(query);
            LookAt(launcher, $"Launcher \"{query}\"", data, found, everyTab: false);
        }

        // what was used last, so the empty launcher has rows
        UsageService.Record("command:Settings", "");
        foreach (var query in new[] { "", "o", "=2+3*4", "0xff", ">", ">ping heise.de", "kill", "kill word", "kill nothingthere", "herunterfahren", "shut down",
                     "settings", "einstellungen", "wiki", "g alfred", "heise.de", "uuid", "xyzxyz" })
        {
            Show(query);
        }

        // the question before shutting down
        launcher.ShowLauncher("shut down");
        Settle(launcher);
        launcher.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        LookAt(launcher, "Launcher, the question", data, found, everyTab: false);
        Assert.True(launcher.View.IsShowingMessage);
        launcher.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        launcher.IsExiting = true;
        launcher.Close();
        Assert.True(found.Count == 0, "German texts in the English launcher:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void The_setup_speaks_english()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var data = DataTexts(_data);
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (uninstall, update) in new[] { (false, false), (false, true), (true, false) })
        {
            var window = Setup.ThixFredSetup.Create(uninstall, update, update ? "0.9.0" : "1.0.0", @"C:\Users\Test\AppData\Local\Programs\ThixFred", _ => Task.CompletedTask);
            window.Show();
            var where = uninstall ? "Uninstall" : update ? "Update" : "Setup";
            LookAt(window, where, data, found, everyTab: false);
            if (!uninstall && !update)
            {
                window.GoTo(MatSetupStepKind.Options);
                LookAt(window, $"{where}, options", data, found, everyTab: false);
            }

            window.Close();
        }

        Assert.True(found.Count == 0, "German texts in the English setup:\n" + string.Join("\n", found));
    }

    [AvaloniaFact]
    public void A_system_command_is_found_by_its_german_and_its_english_name()
    {
        // what a person types is matched in both languages, whatever the program speaks
        Assert.Contains(SearchService.Search("herunterfahren", 8), result => result.Id == "system:ShutDown");
        Assert.Contains(SearchService.Search("shut down", 8), result => result.Id == "system:ShutDown");
        Assert.Equal("Shut down", SearchService.Search("herunterfahren", 8).First(result => result.Id == "system:ShutDown").Title);
    }

    [AvaloniaFact]
    public void The_setting_row_offers_the_system_deutsch_and_english_in_english()
    {
        var page = new SettingsPage();
        var row = page.FindControl<MatLanguageRow>("LanguageRow")!;
        Assert.Equal(["Deutsch", "English"], row.Choice.Items.OfType<MatLanguageChoice>().Skip(1).Select(choice => choice.Label));
        Assert.StartsWith("Like the system", row.Choice.Items.OfType<MatLanguageChoice>().First().Label, StringComparison.Ordinal);
    }

    /// <summary>Looks at a window as it is drawn now and, with <paramref name="everyTab"/>, at every tab of every tab control in it.</summary>
    private static void LookAt(Window window, string where, HashSet<string> data, SortedSet<string> found, bool everyTab)
    {
        void Collect(string at)
        {
            Settle(window);
            foreach (var text in TextsOf(window))
            {
                if (!Allowed.Contains(text) && !IsData(text, data) && GermanWord().IsMatch(text))
                {
                    found.Add($"{at}: {text}");
                }
            }
        }

        Collect(where);
        if (!everyTab)
        {
            return;
        }

        foreach (var tabs in window.GetVisualDescendants().OfType<TabControl>().Where(tabs => tabs.IsEffectivelyVisible).ToList())
        {
            var selected = tabs.SelectedIndex;
            for (var index = 0; index < tabs.ItemCount; index++)
            {
                if (index != selected)
                {
                    tabs.SelectedIndex = index;
                    Collect($"{where}, tab {index}");
                }
            }

            tabs.SelectedIndex = selected;
        }
    }

    /// <summary>
    /// The names and descriptions of the sample data: programs (also the running ones of the test), scripts and plugins that are not built in, themes, web searches
    /// and the store's listings – data from JSON files and from the person, not texts of the program.
    /// </summary>
    private static HashSet<string> DataTexts(TestData testData)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? part)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return;
            }

            words.Add(part);
            foreach (var piece in part.Split('/', '\\', ' ', '.', '-', '_', ',', '(', ')', ':'))
            {
                if (piece.Length > 2)
                {
                    words.Add(piece);
                }
            }
        }

        foreach (var app in SampleData.Apps)
        {
            Add(app.Name);
            Add(app.Target);
            Add(app.Path);
        }

        foreach (var running in testData.Running)
        {
            Add(running.Name);
            Add(running.WindowTitle);
        }

        foreach (var plugin in PluginService.List().Where(plugin => plugin.Source != PluginSource.BuiltIn))
        {
            Add(plugin.Name);
            Add(plugin.Description);
        }

        foreach (var theme in ThemeService.List())
        {
            Add(theme.Name);
        }

        foreach (var search in WebSearchService.List())
        {
            Add(search.Name);
            Add(search.Url);
        }

        foreach (var listing in SampleData.StoreListings)
        {
            Add(listing.Item.Name);
            Add(listing.Item.Description);
            Add(listing.Item.Author);
        }

        return words;
    }

    private static bool IsData(string text, HashSet<string> data) =>
        data.Contains(text) || GermanWord().Matches(text).All(match => data.Any(word => word.Contains(match.Value, StringComparison.Ordinal) && text.Contains(word, StringComparison.Ordinal)));

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)
            .Concat(window.GetLogicalDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible))
            .Distinct();
        foreach (var control in controls)
        {
            foreach (var text in TextsOf(control))
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
        }
    }

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case Avalonia.Controls.Primitives.HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 8; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
