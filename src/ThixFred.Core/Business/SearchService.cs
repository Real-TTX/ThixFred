using System.Text.RegularExpressions;
using ThixFred.Core.Models;

namespace ThixFred.Core.Business;

/// <summary>
/// The search of the launcher. It runs on every key, synchronously and in memory (the program index, the commands, the
/// calculator): nothing waits for a disk or a network. Only plugins of mode filter run a script; the launcher asks them
/// afterwards (<see cref="FilterPlugin"/>, <see cref="PluginService.FilterAsync"/>).
///
/// Order: a keyword (">", "kill", "g", a plugin's) decides first; then calculation, programs, commands, system and web by
/// score (the match, raised by usage: <see cref="UsageService"/>); "Im Web suchen" is the fallback at the end.
/// </summary>
public static partial class SearchService
{
    /// <summary>
    /// The system commands: the name is shown in the program's language, the keywords (what a person types) hold both languages, the
    /// names of both included, so "herunterfahren" and "shut down" find the command whatever the program speaks.
    /// </summary>
    private static (SystemCommand Command, string Name, string Keywords, string Icon, string? Confirmation)[] SystemCommands =>
    [
        (SystemCommand.Lock, T("Bildschirm sperren", "Lock screen"), "sperren,lock,bildschirm sperren,lock screen", "lock", null),
        (SystemCommand.Sleep, T("Energie sparen", "Sleep"), "ruhezustand,standby,sleep,energie sparen", "moon", null),
        (SystemCommand.SignOut, T("Abmelden", "Sign out"), "abmelden,log out,logout,sign out", "logout", T("Wirklich abmelden? Nicht gespeicherte Arbeit geht verloren.", "Sign out now? Unsaved work will be lost.")),
        (SystemCommand.Restart, T("Neu starten", "Restart"), "neustart,restart,reboot,neu starten", "refresh", T("Wirklich neu starten? Nicht gespeicherte Arbeit geht verloren.", "Restart now? Unsaved work will be lost.")),
        (SystemCommand.ShutDown, T("Herunterfahren", "Shut down"), "ausschalten,shutdown,shut down,power off,herunterfahren", "power", T("Wirklich herunterfahren? Nicht gespeicherte Arbeit geht verloren.", "Shut down now? Unsaved work will be lost.")),
        (SystemCommand.EmptyTrash, OperatingSystem.IsMacOS() ? T("Papierkorb entleeren", "Empty Trash") : T("Papierkorb leeren", "Empty Recycle Bin"),
            "papierkorb,trash,recycle bin,papierkorb leeren,papierkorb entleeren,empty trash,empty recycle bin", "trash", T("Den Papierkorb endgültig leeren?", "Empty the trash for good?")),
    ];

    /// <summary>The commands of ThixFred (all start with "ThixFred" too); the keywords hold both languages, as for the system commands.</summary>
    private static (AppCommand Command, string Name, string Keywords, string Icon)[] AppCommands =>
    [
        (AppCommand.Settings, T("ThixFred: Einstellungen", "ThixFred: Settings"), "einstellungen,settings,preferences,optionen", "settings"),
        (AppCommand.Plugins, T("ThixFred: Plugins und Skripte", "ThixFred: Plugins and scripts"), "plugins,skripte,scripts,erweiterungen,extensions", "plug"),
        (AppCommand.Store, "ThixFred: Store", "store,plugin store,themes laden", "store"),
        (AppCommand.Themes, "ThixFred: Themes", "themes,aussehen,design,farben,colors", "palette"),
        (AppCommand.WebSearches, T("ThixFred: Websuchen", "ThixFred: Web searches"), "websuchen,web searches,suchmaschinen,search engines", "globe"),
        (AppCommand.About, T("Über ThixFred", "About ThixFred"), "über,about,version", "info"),
        (AppCommand.Reindex, T("ThixFred: Programme neu einlesen", "ThixFred: Rescan programs"), "neu einlesen,programme neu einlesen,reindex,index,rescan", "refresh"),
        (AppCommand.CheckForUpdates, T("ThixFred: Nach Updates suchen", "ThixFred: Check for updates"), "updates,aktualisieren,nach updates suchen,check for updates", "download"),
        (AppCommand.Quit, T("ThixFred beenden", "Quit ThixFred"), "beenden,quit,exit", "x-circle"),
    ];

    private static readonly HashSet<string> FileExtensions =
        ["exe", "msc", "cpl", "lnk", "dll", "txt", "md", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "json", "xml", "js", "ts", "cs", "py", "sh", "ps1", "bat", "cmd", "zip", "png", "jpg", "gif", "app", "log", "ini", "csv"];

    private static readonly string[] RunningAliases = ["kill", "quit", "beenden", "schließen", "close"];

    /// <summary>The results for a query, best first, at most <paramref name="max"/>.</summary>
    public static IReadOnlyList<SearchResult> Search(string query, int max)
    {
        var text = query.Trim();
        if (text.Length == 0)
        {
            return Recent(max);
        }

        var prepared = FuzzyMatcher.Prepare(text);
        var results = new List<SearchResult>();

        // 1. a keyword decides
        if (KeywordResults(query, text) is { } keyworded)
        {
            return Rank(keyworded, prepared, max);
        }

        // 2. everything that matches
        if (PluginService.IsEnabled(PluginService.CalculatorId) && Calculator.TryEvaluate(text) is { } value)
        {
            results.Add(CalculationResult(text, value));
        }

        if (PluginService.IsEnabled(PluginService.AppsId))
        {
            foreach (var (entry, score) in AppIndex.Find(prepared))
            {
                results.Add(AppResult(entry, score * 8));
            }
        }

        if (PluginService.IsEnabled(PluginService.SystemId))
        {
            foreach (var command in SystemCommands)
            {
                if (MatchScore(prepared, command.Name, command.Keywords) is > 0 and var score)
                {
                    results.Add(SystemResult(command, score * 7.5));
                }
            }
        }

        if (PluginService.IsEnabled(PluginService.ThixFredId))
        {
            foreach (var command in AppCommands)
            {
                var score = Math.Max(MatchScore(prepared, command.Name, command.Keywords), MatchScore(prepared, command.Name.Replace("ThixFred: ", ""), ""));
                if (score > 0)
                {
                    results.Add(AppCommandResult(command, score * 7));
                }
            }
        }

        if (PluginService.IsEnabled(PluginService.WebId))
        {
            if (AddressOf(text) is { } address)
            {
                results.Add(new SearchResult
                {
                    Id = $"url:{address}",
                    Title = F("{0} öffnen", "Open {0}", text),
                    Subtitle = address,
                    Kind = ResultKind.Url,
                    Icon = ResultIcon.Of(address.StartsWith("http", StringComparison.Ordinal) ? "link" : "folder-open"),
                    Action = new LaunchAction(T("Öffnen", "Open"), LaunchActionKind.Open, address),
                    AlternateAction = address.StartsWith("http", StringComparison.Ordinal) ? new LaunchAction(T("Adresse kopieren", "Copy address"), LaunchActionKind.Copy, address) : new LaunchAction(T("Im Ordner zeigen", "Show in folder"), LaunchActionKind.Reveal, address),
                    Score = 950,
                });
            }

            // "w alfred": the first word begins a keyword ("wiki") – that search with the rest, high above the fallback
            var space = text.IndexOf(' ');
            var terms = space > 0 ? text[(space + 1)..].Trim() : "";
            foreach (var search in WebSearchService.List().Where(search => search.IsEnabled))
            {
                if (terms.Length > 0 && search.Keyword.Length > space && search.Keyword.StartsWith(text[..space], StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(WebSearchResult(search, terms, 700));
                    continue;
                }

                // "wiki" or "wi": the search is offered, Enter fills in its keyword
                var score = space < 0 && search.Keyword.Equals(text, StringComparison.OrdinalIgnoreCase) ? 60
                    : space < 0 && search.Keyword.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 45 : 0;
                if (score > 0)
                {
                    results.Add(WebSearchHint(search, score * 6));
                }
            }
        }

        // the keyword of a plugin of the store that is not installed ("ip"): Enter installs it
        if (StoreHint(text) is { } storeHint)
        {
            results.Add(storeHint);
        }

        // plugins and scripts by their name: Enter fills in their keyword
        foreach (var plugin in PluginService.List().Where(plugin => plugin.IsEnabled && plugin.Source != PluginSource.BuiltIn && plugin.Keyword.Length > 0))
        {
            var score = MatchScore(prepared, plugin.Name, plugin.Keyword);
            if (score > 0)
            {
                results.Add(new SearchResult
                {
                    Id = $"plugin:{plugin.Id}",
                    Title = plugin.Name,
                    Subtitle = plugin.Description.Length > 0 ? $"{plugin.Keyword} · {plugin.Description}" : F("Schlüsselwort: {0}", "Keyword: {0}", plugin.Keyword),
                    Kind = ResultKind.Plugin,
                    Icon = ResultIcon.Of(plugin.Icon),
                    Action = plugin.Mode == PluginMode.Run
                        ? new LaunchAction(T("Ausführen", "Run"), LaunchActionKind.Script, plugin.Id, "")
                        : new LaunchAction(T("Weiter", "Continue"), LaunchActionKind.SetQuery, plugin.Keyword + " "),
                    Autocomplete = plugin.Keyword + " ",
                    Score = score * 6.5,
                });
            }
        }

        // 3. the fallback
        var settings = SettingsService.Get();
        if (settings.WebSearchFallback && PluginService.IsEnabled(PluginService.WebId) &&
            WebSearchService.Find(settings.DefaultWebSearchId) is { IsEnabled: true } fallback)
        {
            results.Add(WebSearchResult(fallback, text, 0) with { IsFallback = true });
        }

        return Rank(results, prepared, max);
    }

    /// <summary>">ping heise.de" → "ping heise.de", ">" → ""; null when the query is no terminal command (or the terminal is off).</summary>
    public static string? TerminalCommand(string query)
    {
        var text = query.TrimStart();
        var terminal = PluginService.Find(PluginService.TerminalId);
        if (terminal is not { IsEnabled: true } || terminal.Keyword.Length == 0 || !text.StartsWith(terminal.Keyword, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return IsSymbol(terminal.Keyword) || text.Length == terminal.Keyword.Length || text[terminal.Keyword.Length] == ' '
            ? text[terminal.Keyword.Length..].Trim()
            : null;
    }

    /// <summary>What a terminal command starts with: ">" (a sign is glued to the command) or "t " (a word).</summary>
    public static string TerminalPrefix()
    {
        var keyword = PluginService.KeywordOf(PluginService.TerminalId);
        return IsSymbol(keyword) ? keyword : keyword + " ";
    }

    /// <summary>A filter plugin that answers this query (its keyword starts it), and the text after the keyword.</summary>
    public static (PluginInfo Plugin, string Argument)? FilterPlugin(string query) =>
        PluginService.MatchKeyword(query.TrimStart()) is { Plugin.Mode: PluginMode.Filter } match ? match : null;

    /// <summary>The answer of a filter plugin as the launcher shows it: ranked, or one row "Keine Ergebnisse".</summary>
    public static IReadOnlyList<SearchResult> FilterResults(PluginInfo plugin, string query, IReadOnlyList<SearchResult> results, int max) =>
        results.Count > 0 ? Rank(results, FuzzyMatcher.Prepare(query), max) : [FilterPlaceholder(plugin, query, isAsking: false)];

    /// <summary>Usage counts on top of the provider's score; fallbacks stay last.</summary>
    internal static IReadOnlyList<SearchResult> Rank(IEnumerable<SearchResult> results, string prepared, int max) =>
        results
            .Select(result => result.IsFallback ? result : result with { Score = result.Score + 3 * UsageService.Boost(result.Id, prepared) })
            .OrderBy(result => result.IsFallback)
            .ThenByDescending(result => result.Score)
            .ThenBy(result => result.Kind)
            .ThenBy(result => result.Title, StringComparer.CurrentCultureIgnoreCase)
            .DistinctBy(result => result.Id)
            .Take(Math.Max(1, max))
            .ToList();

    /// <summary>"heise.de", "https://…", "localhost:8080", a path that exists ("C:\Users", "~/Downloads"): what Open gets; else null.</summary>
    internal static string? AddressOf(string text)
    {
        if (text.Contains(' '))
        {
            return null;
        }

        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Uri.TryCreate(text, UriKind.Absolute, out _) ? text : null;
        }

        if (text.StartsWith('~') || Path.IsPathFullyQualified(text))
        {
            var path = text.StartsWith('~') ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text[1..].TrimStart('/', '\\')) : text;
            return File.Exists(path) || Directory.Exists(path) ? path : null;
        }

        if (!HostRegex().IsMatch(text))
        {
            return null;
        }

        // "notepad.exe", "readme.md", "node.js" are names of files and programs, no addresses
        var host = text.Split('/', ':')[0];
        return FileExtensions.Contains(host[(host.LastIndexOf('.') + 1)..].ToLowerInvariant()) ? null : "https://" + text;
    }

    private static List<SearchResult>? KeywordResults(string query, string text)
    {
        var lower = text.ToLowerInvariant();

        // ">ping heise.de" (the keyword of the terminal, ">" by default, may be glued to the command)
        if (TerminalCommand(text) is { } command)
        {
            return TerminalResults(command);
        }

        // "kill word"
        var running = PluginService.Find(PluginService.RunningId);
        if (running is { IsEnabled: true })
        {
            foreach (var alias in RunningAliases.Prepend(running.Keyword).Where(alias => alias.Length > 0).Distinct())
            {
                if (lower == alias || lower.StartsWith(alias + " ", StringComparison.Ordinal))
                {
                    return RunningResults(text[alias.Length..].Trim());
                }
            }
        }

        // a plugin or script with its keyword
        if (PluginService.MatchKeyword(text) is { } match)
        {
            if (match.Plugin.Mode == PluginMode.Filter)
            {
                return [FilterPlaceholder(match.Plugin, query, isAsking: true)]; // the launcher asks the script (FilterPlugin)
            }

            return
            [
                new SearchResult
                {
                    Id = $"plugin:{match.Plugin.Id}",
                    Title = match.Argument.Length > 0 ? $"{match.Plugin.Name}: {match.Argument}" : match.Plugin.Name,
                    Subtitle = match.Plugin.Description.Length > 0 ? match.Plugin.Description : T("Enter führt das Skript aus", "Enter runs the script"),
                    Kind = ResultKind.Plugin,
                    Icon = ResultIcon.Of(match.Plugin.Icon),
                    Action = new LaunchAction(T("Ausführen", "Run"), LaunchActionKind.Script, match.Plugin.Id, match.Argument),
                    Score = 1000,
                },
            ];
        }

        // "g heise" – a web search with its keyword and terms
        if (PluginService.IsEnabled(PluginService.WebId))
        {
            var space = text.IndexOf(' ');
            if (space > 0 && WebSearchService.FindByKeyword(text[..space]) is { } search && text[(space + 1)..].Trim().Length > 0)
            {
                return [WebSearchResult(search, text[(space + 1)..], 1000)];
            }
        }

        return null;
    }

    /// <summary>A keyword of one sign (">", "$") may be glued to what follows: ">ping".</summary>
    private static bool IsSymbol(string keyword) => keyword.Length == 1 && !char.IsLetterOrDigit(keyword[0]);

    private static List<SearchResult> TerminalResults(string command)
    {
        var settings = SettingsService.Get();
        var terminal = TerminalService.DisplayName(settings.Terminal);

        // integrated: Enter runs it in the launcher, Umschalt+Enter in the terminal window; else Enter there, Umschalt+Enter elevated
        LaunchAction Run(string text) => settings.IntegratedTerminal
            ? new LaunchAction(T("Ausführen", "Run"), LaunchActionKind.IntegratedTerminal, text)
            : new LaunchAction(T("Im Terminal ausführen", "Run in terminal"), LaunchActionKind.Terminal, text);
        LaunchAction? Second(string text) => settings.IntegratedTerminal
            ? new LaunchAction(T("Im Terminal öffnen", "Open in terminal"), LaunchActionKind.Terminal, text)
            : OperatingSystem.IsWindows() ? new LaunchAction(T("Als Administrator ausführen", "Run as administrator"), LaunchActionKind.Terminal, text, "admin") : null;

        if (command.Length == 0)
        {
            var recent = UsageService.RecentCommands().Take(8).Select((previous, index) => new SearchResult
            {
                Id = $"terminal:{previous}",
                Title = previous,
                Subtitle = T("Zuletzt ausgeführt · Enter führt erneut aus · Tab übernimmt", "Run last · Enter runs it again · Tab takes it"),
                Kind = ResultKind.Terminal,
                Icon = ResultIcon.Of("terminal"),
                Action = Run(previous),
                AlternateAction = Second(previous),
                Autocomplete = TerminalPrefix() + previous,
                Score = 900 - index,
            }).ToList();
            if (recent.Count > 0)
            {
                return recent;
            }

            return
            [
                new SearchResult
                {
                    Id = "terminal:",
                    Title = T("Befehl im Terminal ausführen", "Run a command in the terminal"),
                    Subtitle = T("Tippe den Befehl nach „>“, z. B. >ping heise.de", "Type the command after “>”, e.g. >ping heise.de"),
                    Kind = ResultKind.Terminal,
                    Icon = ResultIcon.Of("terminal"),
                    Action = new LaunchAction(T("Weiter", "Continue"), LaunchActionKind.SetQuery, ">"),
                    Score = 900,
                },
            ];
        }

        return
        [
            new SearchResult
            {
                Id = $"terminal:{command}",
                Title = command,
                Subtitle = settings.IntegratedTerminal
                    ? T("Hier im Launcher ausführen · Umschalt+Enter im Terminal-Fenster", "Run here in the launcher · Shift+Enter in the terminal window")
                    : F("Im Terminal ausführen ({0})", "Run in terminal ({0})", terminal) + (OperatingSystem.IsWindows() ? T(" · Umschalt+Enter als Administrator", " · Shift+Enter as administrator") : ""),
                Kind = ResultKind.Terminal,
                Icon = ResultIcon.Of("terminal"),
                Action = Run(command),
                AlternateAction = Second(command),
                Score = 1000,
            },
        ];
    }

    private static List<SearchResult> RunningResults(string filter)
    {
        var prepared = FuzzyMatcher.Prepare(filter);
        var results = new List<SearchResult>();
        foreach (var app in ProcessService.List())
        {
            var score = prepared.Length == 0 ? 50 : Math.Max(FuzzyMatcher.Score(prepared, FuzzyMatcher.Prepare(app.Name), FuzzyMatcher.Initials(app.Name)),
                FuzzyMatcher.Score(prepared, FuzzyMatcher.Prepare(app.WindowTitle)) - 10);
            if (score <= 0)
            {
                continue;
            }

            results.Add(new SearchResult
            {
                Id = $"running:{app.ProcessId}",
                Title = F("{0} schließen", "Close {0}", app.Name),
                Subtitle = app.WindowTitle != app.Name ? F("{0} · Umschalt+Enter beendet sofort", "{0} · Shift+Enter quits at once", app.WindowTitle) : T("Umschalt+Enter beendet sofort", "Shift+Enter quits at once"),
                Kind = ResultKind.RunningApplication,
                Icon = new ResultIcon("x-circle", app.ExecutablePath),
                Action = new LaunchAction(T("Schließen", "Close"), LaunchActionKind.CloseProcess, app.ProcessId.ToString()),
                AlternateAction = new LaunchAction(T("Sofort beenden", "Quit at once"), LaunchActionKind.KillProcess, app.ProcessId.ToString())
                {
                    Confirmation = F("{0} sofort beenden? Nicht gespeicherte Arbeit geht verloren.", "Quit {0} at once? Unsaved work will be lost.", app.Name),
                },
                Score = score * 10,
            });
        }

        if (results.Count == 0)
        {
            results.Add(new SearchResult
            {
                Id = "running:none",
                Title = filter.Length == 0 ? T("Kein Programm mit Fenster läuft", "No program with a window is running") : F("Kein laufendes Programm passt zu „{0}“", "No running program matches “{0}”", filter),
                Subtitle = T("Programme beenden", "Quit programs"),
                Kind = ResultKind.RunningApplication,
                Icon = ResultIcon.Of("x-circle"),
                Action = new LaunchAction(T("Weiter", "Continue"), LaunchActionKind.SetQuery, PluginService.KeywordOf(PluginService.RunningId) + " "),
            });
        }

        return results;
    }

    private static IReadOnlyList<SearchResult> Recent(int max)
    {
        var results = new List<SearchResult>();
        foreach (var id in UsageService.Recent(max * 2))
        {
            if (id.StartsWith("app:", StringComparison.Ordinal) && AppIndex.FindById(id) is { } entry && PluginService.IsEnabled(PluginService.AppsId))
            {
                results.Add(AppResult(entry, 100 - results.Count) with { Subtitle = T("Zuletzt verwendet · ", "Recently used · ") + Location(entry) });
            }
            else if (id.StartsWith("command:", StringComparison.Ordinal) && Enum.TryParse<AppCommand>(id["command:".Length..], out var command) &&
                     AppCommands.FirstOrDefault(entry => entry.Command == command) is { Name.Length: > 0 } appCommand)
            {
                results.Add(AppCommandResult(appCommand, 100 - results.Count) with { Subtitle = T("Zuletzt verwendet", "Recently used") });
            }

            if (results.Count >= max)
            {
                break;
            }
        }

        return results;
    }

    /// <summary>A row for a filter plugin while it is asked ("Wird abgefragt …") or when it found nothing; Enter asks again.</summary>
    private static SearchResult FilterPlaceholder(PluginInfo plugin, string query, bool isAsking) => new()
    {
        Id = $"plugin:{plugin.Id}",
        Title = plugin.Name,
        Subtitle = isAsking ? T("Wird abgefragt …", "Asking …") : T("Keine Ergebnisse", "No results"),
        Kind = ResultKind.Plugin,
        Icon = ResultIcon.Of(plugin.Icon),
        Action = new LaunchAction(T("Erneut abfragen", "Ask again"), LaunchActionKind.SetQuery, query),
        Score = 1000,
    };

    /// <summary>A store plugin whose keyword is the first word and that is not installed (from the catalog in memory: no network here).</summary>
    private static SearchResult? StoreHint(string text)
    {
        var space = text.IndexOf(' ');
        var word = space > 0 ? text[..space] : text;
        var item = StoreService.KnownPlugins.FirstOrDefault(item =>
            item.Keyword.Equals(word, StringComparison.OrdinalIgnoreCase) && PluginService.Find(item.Id) is null && StoreService.IsSupported(item));
        return item is null ? null : new SearchResult
        {
            Id = $"store:{item.Id}",
            Title = F("{0} aus dem Store installieren", "Install {0} from the store", item.Name),
            Subtitle = item.Description.Length > 0 ? F("Plugin „{0}“ · {1}", "Plugin “{0}” · {1}", item.Keyword, item.Description) : F("Plugin mit dem Schlüsselwort „{0}“", "Plugin with the keyword “{0}”", item.Keyword),
            Kind = ResultKind.Plugin,
            Icon = ResultIcon.Of("download"),
            Action = new LaunchAction(T("Installieren", "Install"), LaunchActionKind.StoreInstall, item.Id, text),
            Score = 950,
        };
    }

    private static int MatchScore(string prepared, string name, string keywords)
    {
        var score = FuzzyMatcher.Score(prepared, FuzzyMatcher.Prepare(name), FuzzyMatcher.Initials(name));
        foreach (var keyword in keywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            score = Math.Max(score, FuzzyMatcher.Score(prepared, FuzzyMatcher.Prepare(keyword)) - 5);
        }

        // short queries only find commands by the start of a word: "ne" must not offer "Neu starten" before "Netflix"
        return prepared.Length < 3 && score < 70 ? 0 : score;
    }

    private static SearchResult CalculationResult(string text, double value)
    {
        var formatted = Calculator.Format(value);
        var bases = Calculator.OtherBases(value);
        return new SearchResult
        {
            Id = "calc",
            Title = $"= {formatted}",
            Subtitle = (bases is null ? "" : bases + " · ") + T("Enter kopiert das Ergebnis", "Enter copies the result"),
            Kind = ResultKind.Calculation,
            Icon = ResultIcon.Of("grid"),
            Action = new LaunchAction(T("Ergebnis kopieren", "Copy result"), LaunchActionKind.Copy, formatted),
            AlternateAction = new LaunchAction(T("Rechnung kopieren", "Copy calculation"), LaunchActionKind.Copy, $"{text.TrimStart('=').Trim()} = {formatted}"),
            Autocomplete = "=" + formatted,
            Score = 2000,
        };
    }

    private static SearchResult AppResult(AppEntry entry, double score)
    {
        var revealTarget = entry.Kind switch
        {
            AppEntryKind.Shortcut when File.Exists(entry.Target) => entry.Target,
            AppEntryKind.StoreApp or AppEntryKind.SystemSetting => null,
            _ => entry.Path,
        };
        var alternate = OperatingSystem.IsWindows() && entry.Kind is AppEntryKind.Shortcut or AppEntryKind.Program
            ? new LaunchAction(T("Als Administrator öffnen", "Open as administrator"), LaunchActionKind.OpenAsAdministrator, entry.Path)
            : revealTarget is not null ? new LaunchAction(OperatingSystem.IsMacOS() ? T("Im Finder zeigen", "Show in Finder") : T("Im Ordner zeigen", "Show in folder"), LaunchActionKind.Reveal, revealTarget) : null;
        return new SearchResult
        {
            Id = entry.ResultId,
            Title = entry.Name,
            Subtitle = Location(entry),
            Kind = entry.Kind == AppEntryKind.SystemSetting ? ResultKind.System : ResultKind.Application,
            Icon = new ResultIcon(entry.Kind == AppEntryKind.SystemSetting ? "settings" : "apps", entry.Kind == AppEntryKind.SystemSetting && entry.Path.Contains(':') ? null : entry.Path),
            Action = new LaunchAction(T("Öffnen", "Open"), LaunchActionKind.Open, entry.Path),
            AlternateAction = alternate,
            Score = score,
        };
    }

    private static string Location(AppEntry entry) => entry.Kind switch
    {
        AppEntryKind.StoreApp => T("Microsoft Store-App", "Microsoft Store app"),
        AppEntryKind.SystemSetting => entry.Target,
        AppEntryKind.MacApp => Path.GetDirectoryName(entry.Path) ?? "",
        _ => entry.Target.Length > 0 ? entry.Target : entry.Path,
    };

    private static SearchResult SystemResult((SystemCommand Command, string Name, string Keywords, string Icon, string? Confirmation) command, double score) => new()
    {
        Id = $"system:{command.Command}",
        Title = command.Name,
        Subtitle = "System",
        Kind = ResultKind.System,
        Icon = ResultIcon.Of(command.Icon),
        Action = new LaunchAction(command.Name, LaunchActionKind.System, command.Command.ToString()) { Confirmation = command.Confirmation },
        Score = score,
    };

    private static SearchResult AppCommandResult((AppCommand Command, string Name, string Keywords, string Icon) command, double score) => new()
    {
        Id = $"command:{command.Command}",
        Title = command.Name,
        Subtitle = "ThixFred",
        Kind = ResultKind.Command,
        Icon = ResultIcon.Of(command.Icon),
        Action = new LaunchAction(command.Name, LaunchActionKind.App, command.Command.ToString()),
        Score = score,
    };

    private static SearchResult WebSearchResult(WebSearch search, string terms, double score)
    {
        var url = WebSearchService.BuildUrl(search, terms);
        return new SearchResult
        {
            Id = $"web:{search.Id}",
            Title = F("„{0}“ mit {1} suchen", "Search {1} for “{0}”", terms.Trim(), search.Name),
            Subtitle = url,
            Kind = ResultKind.WebSearch,
            Icon = ResultIcon.Of("search"),
            Action = new LaunchAction(T("Suchen", "Search"), LaunchActionKind.Open, url),
            AlternateAction = new LaunchAction(T("Adresse kopieren", "Copy address"), LaunchActionKind.Copy, url),
            Score = score,
        };
    }

    private static SearchResult WebSearchHint(WebSearch search, double score) => new()
    {
        Id = $"websearch:{search.Id}",
        Title = F("Mit {0} suchen", "Search with {0}", search.Name),
        Subtitle = F("{0} <Suchbegriff>", "{0} <search term>", search.Keyword),
        Kind = ResultKind.WebSearch,
        Icon = ResultIcon.Of("search"),
        Action = new LaunchAction(T("Weiter", "Continue"), LaunchActionKind.SetQuery, search.Keyword + " "),
        Autocomplete = search.Keyword + " ",
        Score = score,
    };

    [GeneratedRegex(@"^(localhost|([a-z0-9-]+\.)+[a-z]{2,})(:\d{1,5})?(/\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex HostRegex();
}
