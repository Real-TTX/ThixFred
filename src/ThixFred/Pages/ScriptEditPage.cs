using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixFred.Controls;
using ThixFred.Core.Business;
using ThixFred.Core.Models;

namespace ThixFred.Pages;

/// <summary>
/// Create or change one of the user's scripts (a plugin that is one script). Tabs: Allgemein (name, keyword, language, how it
/// answers, where its output goes – only for "Ausführen", a filter shows its results itself), Skript (the code), Testen (run it
/// with a text and see what it prints). Below: Speichern, Zurück … Löschen.
/// </summary>
public sealed class ScriptEditPage : UserControl
{
    private static readonly PluginMode[] Modes = [PluginMode.Run, PluginMode.Filter];
    private static readonly ScriptOutput[] Outputs = [ScriptOutput.Launcher, ScriptOutput.Clipboard, ScriptOutput.Terminal, ScriptOutput.None];

    private readonly MainWindow _window;
    private readonly UserScript _script;
    private readonly bool _isNew;
    private readonly EditLayout _layout;
    private readonly TextBox _name = new();
    private readonly TextBox _keyword = new() { MaxWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _description = new();
    private readonly ComboBox _language = new() { MinWidth = 220 };
    private readonly ComboBox _mode = new() { MinWidth = 320 };
    private readonly ComboBox _output = new() { MinWidth = 320 };
    private readonly MatFormField _outputField;
    private readonly TextBox _body;
    private readonly TextBox _testInput = new() { Watermark = T("Was nach dem Schlüsselwort getippt wird", "What is typed after the keyword") };
    private readonly SelectableTextBlock _testOutput = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _testResult;

    public ScriptEditPage(MainWindow window, UserScript script)
    {
        _window = window;
        _script = script;
        _isNew = script.Id.Length == 0;
        _layout = new EditLayout(_isNew ? T("Neues Skript", "New script") : script.Name,
            T("Ein Skript ist ein Plugin: Es läuft mit dem, was nach seinem Schlüsselwort getippt wird (als erstes Argument und in THIXFRED_QUERY).", "A script is a plugin: it runs with what is typed after its keyword (as the first argument and in THIXFRED_QUERY)."));

        _name.Text = script.Name;
        _keyword.Text = script.Keyword;
        _description.Text = script.Description;
        _language.ItemsSource = ScriptService.Languages.Select(ScriptService.DisplayName).ToList();
        _language.SelectedIndex = Math.Max(0, ScriptService.Languages.ToList().IndexOf(script.Language));
        _mode.ItemsSource = new[] { T("Ausführen – Enter startet das Skript", "Run – Enter starts the script"), T("Filter – liefert beim Tippen die Ergebnisse", "Filter – delivers the results while you type") };
        _mode.SelectedIndex = Array.IndexOf(Modes, script.Mode);
        _output.ItemsSource = new[] { T("Im Launcher zeigen", "Show in the launcher"), T("In die Zwischenablage", "To the clipboard"), T("In einem Terminal ausführen", "Run in a terminal"), T("Nichts (nur ausführen)", "Nothing (just run)") };
        _output.SelectedIndex = Math.Max(0, Array.IndexOf(Outputs, script.Output));
        foreach (var (control, name) in new (Control, string)[] { (_name, "Name"), (_keyword, T("Schlüsselwort", "Keyword")), (_description, T("Beschreibung", "Description")), (_language, T("Sprache", "Language")), (_mode, T("Art", "Type")), (_output, T("Ausgabe", "Output")) })
        {
            AutomationProperties.SetName(control, name);
        }

        _outputField = Ui.Field(T("Ausgabe", "Output"), _output, nameof(UserScript.Output));
        var general = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        general.Children.Add(Ui.Field("Name", _name, nameof(UserScript.Name)));
        general.Children.Add(Ui.Field(T("Schlüsselwort", "Keyword"), _keyword, nameof(UserScript.Keyword), T("Ein Wort, das du im Launcher zuerst tippst, z. B. „ip“.", "A word you type first in the launcher, e.g. “ip”.")));
        general.Children.Add(Ui.Field(T("Sprache", "Language"), _language, nameof(UserScript.Language)));
        general.Children.Add(Ui.Field(T("Art", "Type"), _mode, nameof(UserScript.Mode),
            T("Ein Filter gibt JSON aus ({\"items\":[{\"title\",\"subtitle\",\"arg\",\"action\"}]}) oder eine Zeile je Ergebnis.", "A filter prints JSON ({\"items\":[{\"title\",\"subtitle\",\"arg\",\"action\"}]}) or one line per result.")));
        general.Children.Add(_outputField);
        general.Children.Add(Ui.Field(T("Beschreibung", "Description"), _description, nameof(UserScript.Description), T("Eine Zeile, sie steht im Launcher unter dem Namen.", "One line, shown under the name in the launcher.")));
        _layout.AddTab(T("Allgemein", "General"), general);

        _body = new TextBox
        {
            Text = script.Body,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.NoWrap,
            MinHeight = 340,
            MaxHeight = 520,
        };
        _body.Use(TextBox.FontFamilyProperty, "Mat.Mono");
        AutomationProperties.SetName(_body, T("Skript", "Script"));
        _layout.AddTab(T("Skript", "Script"), Ui.Field(T("Skript", "Script"), _body, nameof(UserScript.Body), T("Der Kopf mit Name, Schlüsselwort und Art wird beim Speichern davor geschrieben.", "The header with name, keyword and type is written before it when saving.")));

        _testResult = new Border { Child = _testOutput, IsVisible = false, Margin = new Thickness(0, 12, 0, 0) }.Themed("MatCard");
        _testOutput.Use(SelectableTextBlock.FontFamilyProperty, "Mat.Mono");
        var test = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        test.Children.Add(Ui.Field(T("Eingabe", "Input"), _testInput, hint: T("Das gespeicherte Skript läuft mit diesem Text – erst speichern, dann testen.", "The saved script runs with this text – save first, then test.")));
        test.Children.Add(new ActionBar { Children = { Ui.Button("play", T("Testen", "Test"), click: () => _ = TestAsync()) } });
        test.Children.Add(_testResult);
        _layout.AddTab(T("Testen", "Test"), test);

        _mode.SelectionChanged += (_, _) => _outputField.IsVisible = Modes[Math.Max(0, _mode.SelectedIndex)] == PluginMode.Run;
        _outputField.IsVisible = script.Mode == PluginMode.Run;
        _language.SelectionChanged += (_, _) =>
        {
            // a new script follows the language with its example, a written one keeps its code
            if (_isNew && (_body.Text ?? "") == ScriptService.Template(script.Language).Body || string.IsNullOrWhiteSpace(_body.Text))
            {
                _body.Text = ScriptService.Template(SelectedLanguage).Body;
            }
        };

        _layout.AddAction("check", T("Speichern", "Save"), () => Save(), "MatButton.Primary");
        _layout.AddAction("back", T("Zurück", "Back"), window.GoBack);
        if (!_isNew)
        {
            _layout.AddAction("folder-open", T("Im Ordner zeigen", "Show in folder"), () =>
            {
                if (ScriptService.FileOf(_script.Id) is { } file)
                {
                    Core.Platform.Shell.Reveal(file);
                }
            });
            _layout.AddAction("trash", T("Löschen", "Delete"), () => _ = DeleteAsync(), "MatButton.Danger", separated: true);
        }

        Content = Ui.Page(_layout, 860);
    }

    private string? _savedId;

    public EditLayout Layout => _layout;

    /// <summary>The id of the script (after the first save of a new one: its new id).</summary>
    public string CurrentId => _savedId ?? _script.Id;

    public TextBox NameBox => _name;

    public TextBox KeywordBox => _keyword;

    public TextBox BodyBox => _body;

    private ScriptLanguage SelectedLanguage => ScriptService.Languages[Math.Max(0, _language.SelectedIndex)];

    /// <summary>Saves; true when it worked (the page goes back unless it is a test run).</summary>
    public bool Save(bool goBack = true)
    {
        try
        {
            _layout.ClearErrors();
            var saved = ScriptService.Save(_script with
            {
                Id = CurrentId,
                Name = _name.Text ?? "",
                Keyword = _keyword.Text ?? "",
                Description = _description.Text ?? "",
                Language = SelectedLanguage,
                Mode = Modes[Math.Max(0, _mode.SelectedIndex)],
                Output = Outputs[Math.Max(0, _output.SelectedIndex)],
                Body = _body.Text ?? "",
            });
            _savedId = saved.Id;
            if (goBack)
            {
                _window.GoBack();
            }

            return true;
        }
        catch (BusinessException exception)
        {
            _layout.ShowError(exception);
            return false;
        }
    }

    private async Task TestAsync()
    {
        if (!Save(goBack: false))
        {
            return;
        }

        _testResult.IsVisible = true;
        _testOutput.Text = T("Läuft …", "Running …");
        try
        {
            var id = $"script:{CurrentId}";
            if (Modes[Math.Max(0, _mode.SelectedIndex)] == PluginMode.Filter)
            {
                var results = await PluginService.FilterAsync(id, _testInput.Text ?? "", CancellationToken.None);
                _testOutput.Text = results.Count == 0 ? T("(keine Ergebnisse)", "(no results)") : string.Join("\n", results.Select(result => $"• {result.Title}{(result.Subtitle.Length > 0 ? " – " + result.Subtitle : "")}  [{result.Action.Label}]"));
            }
            else
            {
                var outcome = await PluginService.RunAsync(id, _testInput.Text ?? "", isAction: true);
                _testOutput.Text = outcome.Message ?? T("Fertig (ohne Ausgabe im Launcher).", "Done (no output in the launcher).");
            }
        }
        catch (BusinessException exception)
        {
            _testOutput.Text = exception.Message;
        }
    }

    private async Task DeleteAsync()
    {
        if (!await Dialogs.ConfirmDialog.AskAsync(Ui.WindowOf(this), F("„{0}“ löschen?", "Delete “{0}”?", _script.Name),
                T("Das Skript wird gelöscht – mit der Cloud auf all deinen Computern.", "The script is deleted – with the cloud, on all your computers."), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            ScriptService.Delete(CurrentId);
            _window.GoBack();
        }
        catch (Exception exception) when (exception is BusinessException or IOException)
        {
            _layout.Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
