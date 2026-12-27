#!/usr/bin/dotnet run
#:property BuiltInComInteropSupport=true

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;

/// <summary>
/// The `#:include` directive of a file-based program (PLAN/ToDoNext/PLAN_CSHARP_CORE.md): `#:include ../ArshuCore/NetAST.cs` at the top of a
/// tool file compiles that file into the tool. The audits read a tool as its own file plus the files it includes, transitively, so a
/// member moved to csharp/ArshuCore is still the tool's member. One reader of the directive for every audit that parses a tool's
/// source (ToolsStructure, CI/runToolsGraph.cs, CI/runToolsScore.cs); they include this file with `#:include`, the unit tests and the
/// behaviour test kit (csharp/ToolsTests/Kit) compile it in. A tool's own files are its closure outside the shared Core: the tool file
/// and its parts.
///
/// The directive sits in the leading lines of a file: blank lines, `#!` and `#:` lines and `//` comments (a `/* */` comment too) may come
/// before it and between directives; the first line of anything else ends the directive section, so an `#:include` text in a
/// string or a comment further down is never read. A path is relative to the including file's folder. An included file that does not
/// exist is an error, never skipped.
/// </summary>
static class IncludedSources
{
    const string Directive = "#:include";

    /// <summary>The include paths of a file's leading directive section, as written, in order.</summary>
    public static List<string> Directives(string text)
    {
        var paths = new List<string>();
        bool inBlockComment = false;
        foreach (string raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim().TrimStart('﻿');
            if (inBlockComment)
            {
                int close = line.IndexOf("*/", StringComparison.Ordinal);
                if (close < 0) continue;
                inBlockComment = false;
                line = line[(close + 2)..].Trim();
            }
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("#!", StringComparison.Ordinal)) continue;
            if (line.StartsWith("/*", StringComparison.Ordinal))
            {
                int close = line.IndexOf("*/", StringComparison.Ordinal);
                if (close < 0) inBlockComment = true;
                else if (line[(close + 2)..].Trim().Length == 0) continue;
                else break;
                continue;
            }
            if (!line.StartsWith("#:", StringComparison.Ordinal)) break;
            if (line.StartsWith(Directive, StringComparison.Ordinal) && (line.Length == Directive.Length || char.IsWhiteSpace(line[Directive.Length])))
            {
                string path = line[Directive.Length..].Trim();
                if (path.Length == 0) throw new InvalidDataException("#:include names no file");
                paths.Add(path);
            }
        }
        return paths;
    }

    /// <summary>
    /// The file followed by every file it includes, transitively, as full paths: depth first in directive order, each file once (a file
    /// two includes reach, or that includes itself again, is listed at its first place). A missing file throws, naming the includer.
    /// </summary>
    public static List<string> Closure(string file)
    {
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string path, string includer, string written)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new FileNotFoundException($"{includer}: #:include {written} names a file that does not exist ({full})", full);
            if (!seen.Add(full)) return;
            order.Add(full);
            foreach (string included in Directives(File.ReadAllText(full)))
                Visit(Path.Combine(Path.GetDirectoryName(full)!, included), full, included);
        }
        Visit(file, "(entry)", file);
        return order;
    }

    /// <summary>The shared Core as a tool names it, ../ArshuCore: the folder beside the tool's own, with a trailing separator.</summary>
    static string SharedPrefix(string entry) =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(entry))!, "..", "ArshuCore")) + Path.DirectorySeparatorChar;

    /// <summary>A tool's own files: its closure without the files of the shared Core, the tool's file first, then its parts.</summary>
    public static List<string> OwnClosure(string entry)
    {
        string shared = SharedPrefix(entry);
        return Closure(entry).Where(f => !f.StartsWith(shared, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The tool each file belongs to: a tool's entry file and its parts are the tool's; the Core's files (and an entry that lies
    /// in the Core, which may be a pattern) belong to no tool here. An entry stays its own tool's even when another includes it.</summary>
    public static Dictionary<string, string> Owners(IEnumerable<(string Name, string Entry)> tools)
    {
        var own = tools.Select(t => (t.Name, Entry: Path.GetFullPath(t.Entry))).Where(t => Path.GetFileName(Path.GetDirectoryName(t.Entry)) != "ArshuCore").ToList();
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, entry) in own) owners[entry] = name;
        foreach (var (name, entry) in own)
            foreach (string part in OwnClosure(entry)) owners.TryAdd(part, name);
        return owners;
    }

    /// <summary>Copies a file and everything it includes into a folder, each at the same place relative to the file as in the source tree
    /// (a part beside it, a Core file at ../ArshuCore), so the copy compiles.</summary>
    public static void CopyClosure(string file, string folder)
    {
        string source = Path.GetDirectoryName(Path.GetFullPath(file))!;
        foreach (string f in Closure(file))
        {
            string to = Path.GetFullPath(Path.Combine(folder, Relative(source, f)));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to, true);
        }
    }

    /// <summary>A file's name relative to a folder with forward slashes ("../ArshuCore/NetAST.cs"), as the lean4 required files are named.</summary>
    public static string Relative(string folder, string file) => Path.GetRelativePath(folder, file).Replace('\\', '/');

    /// <summary>
    /// One text of a tool for the audits: the file's own text, then each included file's, joined by a newline, line endings folded to \n. Parts
    /// name each file (relative to the entry's folder) with the first line it has in the text and its line count, so a line number of the joined
    /// text can be reported as file:line.
    /// </summary>
    public static (string Text, List<(string File, int FirstLine, int Lines)> Parts) Join(IEnumerable<string> entries)
    {
        var files = new List<string>();
        foreach (string entry in entries)
            foreach (string f in Closure(entry))
                if (!files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
        return Concat(files);
    }

    /// <summary>Join for files already chosen (no includes are followed): their texts in order, the parts named relative to the first one's folder.</summary>
    public static (string Text, List<(string File, int FirstLine, int Lines)> Parts) Concat(IReadOnlyList<string> files)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(files[0]))!;
        var text = new System.Text.StringBuilder();
        var parts = new List<(string File, int FirstLine, int Lines)>();
        int next = 1;
        foreach (string f in files)
        {
            string body = File.ReadAllText(f).ReplaceLineEndings("\n");
            if (!body.EndsWith('\n')) body += "\n";
            int lines = body.Count(c => c == '\n');
            parts.Add((Relative(folder, f), next, lines));
            text.Append(body);
            next += lines;
        }
        return (text.ToString(), parts);
    }

    /// <summary>Rewrites "csharp:N" in an audit's message, N a line of the joined text, to "csharp:file:M" when N falls in an included file.</summary>
    public static string Locate(string message, List<(string File, int FirstLine, int Lines)> parts)
    {
        if (parts.Count < 2) return message;
        return System.Text.RegularExpressions.Regex.Replace(message, @"(?<![\w/.])csharp:(\d+)", m =>
        {
            var (file, line) = Where(int.Parse(m.Groups[1].Value), parts);
            return file.Length == 0 ? m.Value : $"csharp:{file}:{line}";
        });
    }

    /// <summary>A line of the joined text as the included file it is in and its line there; ("", line) for the first file's own lines.</summary>
    public static (string File, int Line) Where(int line, List<(string File, int FirstLine, int Lines)> parts)
    {
        for (int i = 1; i < parts.Count; i++)
            if (line >= parts[i].FirstLine && line < parts[i].FirstLine + parts[i].Lines)
                return (parts[i].File, line - parts[i].FirstLine + 1);
        return ("", line);
    }
}

// The scenarios of the Launcher and the Launcher Web (CI/Scenarios.json, the catalog), tested and recorded by runToolsLocal --tool launcher|launcherweb: the steps are read from
// the file and checked one by one on the desktop; the film of the run is cut between the marks into the GIFs, and the page and the index row of the
// ArshuLauncher repository's Verification folder are written from the same file. A scenario that failed writes nothing.
partial class RunToolsLocal
{
    sealed record ScnStep(string Do, string Target, string Text, string Name, bool Enter, int Ms, int Seconds, bool Value, int Quiet, string Position, string Ratio, int Y, string Diag = "", string Transcript = "", string Expect = "", int Status = 0, string TranscriptText = "");
    sealed record ScnGif(string Name, string From, string To, double Pad, string Page, string Caption);
    sealed record Scn(string Id, string Group, string Row, string Media, string Page, string Title, string Task, string What, string Who, string Cost,
                      List<string> Verify, string MustNot, string Automated, List<ScnStep> Steps, List<ScnGif> Gifs, string AppScript = "", bool OnSession = false);

    /// <summary>What a scenario file tests: the repository (clone) the tool runs in place from, the tool, the defaults file the tool writes there, the file of the scenarios, the skills the
    /// tool generates into the harness folders. The Launcher is the first subject (the Session and Session Web are retired, PLAN_HOST.md).</summary>
    sealed record ScnSubject(string Label, Func<string> Repo, Func<ToolInfo> ToolOf, string DefaultsFile, string ScenarioFile, string[] GeneratedSkills, Action<Ctx>? Prepare = null);
    static readonly ScnSubject LauncherSubject = new("Launcher", () => LauncherRepo, () => LauncherInPlaceTool, "runArshuLauncher.json", Catalog, new[] { "arshu-launcher-doctor", "arshu-launcher-install", "arshu-feedback" });
    // The Launcher AST runs from its test folder (ArshuToolsTest/ArshuLauncherAST, --folder), where the runner staged the published binary of this OS, the cost reader and the skills.
    // Its defaults file lies beside that binary, not in the folder: it is the file each scenario resets.
    static readonly ScnSubject LauncherAstSubject = new("Launcher AST", () => LauncherAstFolder, () => LauncherAstStagedTool,
        Path.GetDirectoryName(StagedBinary("ArshuLauncher", "runArshuLauncherAST")) + "/runArshuLauncherAST.json", Catalog, Array.Empty<string>());
    static ScnSubject Subject = LauncherSubject;
    /// <summary>The scenario file of every subject (Launcher, Launcher AST, Editor, Launcher Web): the catalog.</summary>
    const string Catalog = "Scenarios.json";
    /// <summary>A skill repository's own catalog (ARSHU_CATALOG, CI/Scenarios-&lt;skill&gt;.json) replaces the ArshuTools one for that run; its recorder scripts are resolved from the repository root.</summary>
    static string? OwnCatalog => Environment.GetEnvironmentVariable("ARSHU_CATALOG") is { Length: > 0 } c ? Path.GetFullPath(c) : null;
    // The AST Editor has no clone: the tool, its skills and the cost reader are copied into a scratch folder of the run
    // (the Editor's with three sample documents) and the scenarios run there, as the routes of the other cases do. The Editor is the page server only (PLAN_HOST_EDITOR.md): its subject
    // runs the Launcher AST in that folder, which opens the terminal and the browser, and the step editor starts ArshuEditorAST --serve --session beside it (as the step host starts the Host).
    static string ScnWork = "";
    static readonly ScnSubject EditorSubject = new("Editor", () => ScnWork, () => LauncherAstTool, "runArshuLauncherAST.json", Catalog, Array.Empty<string>(), ctx => PrepareScenarioWork(ctx, LauncherAstTool, true, EditorAstTool));
    // The Launcher Web and its AST run from their test folders (ArshuToolsTest/ArshuLauncherWeb and ArshuLauncherWebAST, --folder), staged as the Launcher's are.
    static readonly ScnSubject LauncherWebSubject = new("Launcher Web", () => LauncherWebRepo, () => LauncherWebInPlaceTool, "runArshuLauncherWeb.json", Catalog, new[] { "arshu-launcher-web-doctor", "arshu-launcher-web-install" });
    // The Launcher Web AST keeps its defaults file in the folder it runs in (its workspace), not beside the binary as the Launcher AST does.
    static readonly ScnSubject LauncherWebAstSubject = new("Launcher Web AST", () => LauncherWebAstFolder, () => LauncherWebAstStagedTool,
        "runArshuLauncherWebAST.json", Catalog, Array.Empty<string>());

    /// <summary>The sample documents of the Editor scenarios (paths relative to the folder): front matter, a list and a second heading; a folder; a script element that must stay text.</summary>
    internal static readonly (string Path, string Text)[] ScenarioSampleDocuments =
    {
        ("guide.md", "---\ntitle: Guide\n---\n\n# Guide\n\nFirst paragraph with **bold** text.\n\nSecond paragraph.\n\n- one\n- two\n\n## Details\n\nLast paragraph.\n"),
        ("notes/ideas.md", "# Ideas\n\nA zebra crossing is striped.\n"),
        ("unsafe.md", "# Unsafe\n\n<script>window.__pwned=1</script>\n\nText after the script.\n"),
    };

    static void PrepareScenarioWork(Ctx ctx, ToolInfo tool, bool documents, params ToolInfo[] beside)
    {
        string folder = Path.Combine(ctx.Deploy, "scn-" + Path.GetFileNameWithoutExtension(tool.File));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        string kept = ctx.Deploy;
        ctx.Deploy = folder;      // Populate and DeploySkills write into ctx.Deploy
        try
        {
            Populate(ctx, PanelSource, tool.Source, "csharp/ArshuCost/ArshuCostAST.cs");
            foreach (var other in beside) Populate(ctx, other.Source);      // a second tool of the same folder (the Editor's page server beside the Launcher)
            DeploySkills(ctx);
            if (documents) WriteScenarioDocuments(folder);
        }
        finally { ctx.Deploy = kept; }
        ScnWork = folder;
        ScnHasDocuments = documents;
    }

    static bool ScnHasDocuments;

    /// <summary>The sample documents are written (again): every scenario of the Editor starts from the same three files, whatever an earlier one edited, created, deleted or noted.</summary>
    static void WriteScenarioDocuments(string folder)
    {
        foreach (string leftover in new[] { ".arshu-editor", "drafts" })
        {
            string path = Path.Combine(folder, leftover);
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        string created = Path.Combine(folder, "trashme.md");
        if (File.Exists(created)) File.Delete(created);
        foreach (var (relative, text) in ScenarioSampleDocuments)
        {
            string target = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text, new UTF8Encoding(false));
        }
    }
    static string ScnRepo => Subject.Repo();

    /// <summary>--scenario: the ids to run (empty: every scenario of the group).</summary>
    static string ScenarioFilter = "";

    /// <summary>--retry-failed N: a scenario with a failed step is run again, that scenario alone (N more attempts at most); the earlier attempt's steps are replaced by the last attempt's and one extra row names the retry and the first failure, so a flaky scenario is visible, not hidden.</summary>
    static int RetryFailed = 0;

    /// <summary>What the last run of scenarios did: the agent, the scenario, whether every step passed (read by the publisher after the film is finished).</summary>
    static readonly List<(string Agent, Scn Scenario)> ScenarioRuns = new();

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    /// <summary>The step names a scenario file may use (LoadScenarios refuses others; ScenarioFileTests reads the same list).</summary>
    internal static readonly string[] KnownScenarioSteps = new[] { "mark", "terminal", "type", "waitUp", "waitText", "absent", "pick", "page", "pageText", "quiet", "wait", "session", "host", "editor", "video", "skipHarness", "port", "noPort", "waitNewTerminal", "pageEval", "endSession", "pageUse", "pageClose", "pageGoto", "pageScroll", "form", "placed", "stays", "settle", "drawn", "screenshot", "http", "capture", "restart", "quit", "noPanel", "panelStart", "panelQuit", "costPadding", "webPage", "keepToken", "groupLedger", "sessionValue" };

    /// <summary>What a step may name as its target: "term", the terminal window the scenario reads and types in; "pane", the terminal pane of the Launcher Web's page (typed into through
    /// the page's window as a person does; it has no text to read from outside, so what the harness in it said is read from the harness's own transcript).</summary>
    internal static readonly string[] KnownScenarioTargets = { "term", "pane" };

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    static List<Scn> LoadScenarios(Ctx ctx, out string? problem)
    {
        problem = null;
        var list = new List<Scn>();
        string path = Subject.ScenarioFile == Catalog && OwnCatalog != null ? OwnCatalog : Path.Combine(ctx.Root, "CI", Subject.ScenarioFile);
        JsonDocument doc;
        if (Subject.ScenarioFile == Catalog)
        {
            // a desktop run: the scenarios are the catalog's, of the tool (the Launcher when none was named) and of every skill (the catalog's plan picked the ids, ScenarioFilter)
            if (!File.Exists(path)) { problem = $"{path} is missing"; return list; }
            try
            {
                var catalogNode = DesktopCatalog.Load(path);
                var resolved = new Dictionary<string, System.Text.Json.Nodes.JsonObject>();
                foreach (string owner in DesktopCatalog.Skills(catalogNode).Prepend(CatalogTool.Length > 0 ? CatalogTool : "launcher"))
                    foreach (var (id, scn) in DesktopCatalog.Resolve(catalogNode, owner)) resolved[id] = scn;
                // the panel's step-based scenarios (group attach) run through this same handler under whichever tool was asked for
                foreach (string outside in DesktopCatalog.Outside(catalogNode))
                    foreach (var (id, scn) in DesktopCatalog.Resolve(catalogNode, outside))
                        if (scn["handler"]?.GetValue<string>() == "scenarios" && scn["steps"]?.AsArray().Count > 0) resolved[id] = scn;
                doc = JsonDocument.Parse(new System.Text.Json.Nodes.JsonObject { ["scenarios"] = new System.Text.Json.Nodes.JsonArray(resolved.Values.Select(v => (System.Text.Json.Nodes.JsonNode?)v.DeepClone()).ToArray()) }.ToJsonString());
            }
            catch (JsonException e) { problem = $"{path} is not valid JSON: {e.Message}"; return list; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { problem = $"{path}: {e.Message}"; return list; }
        }
        else
        {
            if (!File.Exists(path)) { problem = $"{path} is missing"; return list; }
            try { doc = JsonDocument.Parse(File.ReadAllText(path)); }
            catch (JsonException e) { problem = $"{path} is not valid JSON: {e.Message}"; return list; }
        }
        using var _ = doc;
        foreach (var e in doc.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            var steps = e.GetProperty("steps").EnumerateArray().Select(s => new ScnStep(Str(s, "do"), Str(s, "target"), Str(s, "text"), Str(s, "name"),
                s.TryGetProperty("enter", out var en) && en.ValueKind == JsonValueKind.True, s.TryGetProperty("ms", out var ms) ? ms.GetInt32() : 50,
                s.TryGetProperty("seconds", out var sec) ? sec.GetInt32() : 30, s.TryGetProperty("value", out var val) && val.ValueKind == JsonValueKind.True, s.TryGetProperty("quiet", out var q) ? q.GetInt32() : 0, Str(s, "position"), Str(s, "ratio"), s.TryGetProperty("y", out var yy) ? yy.GetInt32() : 0, Str(s, "diag"), Str(s, "transcript"), Str(s, "expect"), s.TryGetProperty("status", out var st) ? st.GetInt32() : 0, Str(s, "transcriptText"))).ToList();
            var gifs = e.TryGetProperty("gifs", out var g) ? g.EnumerateArray().Select(x => new ScnGif(Str(x, "name"), Str(x, "from"), Str(x, "to"), x.TryGetProperty("pad", out var pad) ? pad.GetDouble() : 0, Str(x, "page"), Str(x, "caption"))).ToList() : new List<ScnGif>();
            // "kind": "check" (it reads state, security or network behaviour and nothing changes on the page) gets no clip: a film of nothing happening looks like a failure. Any other scenario that reads the open session's page gets a page GIF cut from the run's film between its start and end marks (RunSessionScenario)
            if (gifs.Count == 0 && e.TryGetProperty("onSession", out var pageOnly) && pageOnly.ValueKind == JsonValueKind.True && !(e.TryGetProperty("kind", out var kind) && kind.GetString() == "check")) gifs.Add(new ScnGif("page", "start", "end", 0.5, "", ""));
            if (e.TryGetProperty("appNotApplicable", out var appNa) && appNa.ValueKind == JsonValueKind.String) AppNotApplicable[Str(e, "id")] = appNa.GetString()!;
            list.Add(new Scn(Str(e, "id"), Str(e, "group"), Str(e, "row"), Str(e, "media"), Str(e, "page"), Str(e, "title"), Str(e, "task"), Str(e, "what"), Str(e, "who"), Str(e, "cost"),
                e.GetProperty("verify").EnumerateArray().Select(v => v.GetString()!).ToList(), Str(e, "mustNot"), Str(e, "automated"), steps, gifs, Str(e, "appScript"), e.TryGetProperty("onSession", out var onSession) && onSession.ValueKind == JsonValueKind.True));
        }
        var unknown = list.SelectMany(s => s.Steps).Select(s => s.Do).Except(KnownScenarioSteps).Distinct().ToList();
        var badTarget = list.SelectMany(x => x.Steps).Select(x => x.Target).Where(t => t.Length > 0 && !KnownScenarioTargets.Contains(t)).Distinct().ToList();
        if (badTarget.Count > 0) problem = $"{Subject.ScenarioFile}: unknown target(s) {string.Join(", ", badTarget)} (only {string.Join(", ", KnownScenarioTargets)})";
        else if (unknown.Count > 0) problem = $"{Subject.ScenarioFile}: unknown step(s) {string.Join(", ", unknown)}";
        return list;
    }

    /// <summary>
    /// What shows that the harness the launcher started in a terminal of its own is up: its drawn screen (ReadyText), or for pi also its footer's context meter ("0.4%/1.0M"), which stays
    /// on screen after pi has answered the skill prompt and its start hint has scrolled away; a fast box (aishpc) got there before the wait began. Alternatives are separated by '|'. Pure.
    /// </summary>
    internal static string OtherReadyText(string agent) => agent == "pi" ? ReadyText(agent) + "|%/" : ReadyText(agent);

    static string ReadyText(string agent) => agent switch { "claude" or "claudeapp" => "Claude Code v", "codex" or "codexapp" => "OpenAI Codex", _ => "ctrl+c/ctrl+d" };       // text of the agent's drawn screen, not of its tab title
    // claude draws an arrow-key menu; codex and pi print a list. The Launcher's list ends with 'Something else'; the Session's skill lists the
    // three skills and asks 'Reply with a number' (pi) or 'Choose an option above' (codex).
    // the Launcher's and the Launcher Web's skills end their menu with "Something else" (claude's question form: "Type something else"); the other subjects' list asks for a number
    static bool SomethingElseMenu => Subject == LauncherSubject || Subject.ToolOf().Web;
    static string ChoicesText(string agent) => agent == "claude" ? (SomethingElseMenu ? "Enter to select|Something else" : "Enter to select")
        : (SomethingElseMenu ? "Something else" : Subject == LauncherAstSubject ? "Something else|" + NumberedMenu : NumberedMenu) + (agent == "codex" ? CodexMenuMarks : "");
    /// <summary>The Launcher AST starts on the Launcher's own skill (its menu ends with "Something else") or, with --skills, on a skill whose list asks for a number: either shows the menu.
    /// pi on the Launcher AST failed T1-T4 and T6 with the menu on screen ("4. Something else ... Which one?"), because only the number question was looked for (2026-12-09).</summary>
    const string NumberedMenu = "Reply with a number|Choose an option above";
    /// <summary>codex 0.174 asks with its question tool, whose list may have no "something else" entry: the pending question's own line ("shift+← to answer"), or the closing line of a list it wrote out.</summary>
    const string CodexMenuMarks = "|to answer|describe another task";

    /// <summary>The scenarios of one group for every agent, run in place from the launcher repository (--folder).</summary>
    static bool LauncherScenarios(Ctx ctx, string group) => Scenarios(ctx, LauncherSubject, group);

    /// <summary>The scenarios of one group of a subject (Launcher, Launcher AST, Editor, Launcher Web) for every agent, run in place from its repository.</summary>
    static bool Scenarios(Ctx ctx, ScnSubject subject, string group)
    {
        Subject = subject;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) { ctx.NotRunReason = "the launcher scenarios are written for Windows, Linux (X11) and macOS so far"; return false; }
        if (DesktopProblem() is { } desktopProblem) { ctx.NotRunReason = desktopProblem; return false; }
        if (PortAnswers(CdpPort)) { ctx.NotRunReason = $"127.0.0.1:{CdpPort} is in use (an Arshu session or a browser with --remote-debugging-port); close it and run again"; return false; }
        var all = LoadScenarios(ctx, out string? problem);
        if (problem != null) { ctx.NotRunReason = problem; return false; }
        var wanted = ScenarioFilter.Length == 0 ? null : ScenarioFilter.Split(',').Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groupNames = group.Split(',', StringSplitOptions.RemoveEmptyEntries);   // the catalog cases this runner case runs (the AST harness runs harness and harness-ast)
        var scenarios = all.Where(s => (groupNames.Length == 0 || groupNames.Contains(s.Group)) && (wanted == null || wanted.Contains(s.Id))).ToList();
        if (scenarios.Count == 0) { ctx.NotRunReason = $"no scenario of group '{group}'" + (ScenarioFilter.Length > 0 ? $" matches --scenario {ScenarioFilter}" : ""); return false; }
        subject.Prepare?.Invoke(ctx);
        if (!File.Exists(Path.Combine(ScnRepo, Subject.ToolOf().File))) { ctx.NotRunReason = $"{Path.Combine(ScnRepo, Subject.ToolOf().File)} is missing (the {Subject.Label} repository: --folder)"; return false; }
        SetProcessDPIAware();
        SnapshotBrowsers();
        string scratch = ctx.Deploy;
        ctx.Deploy = ScnRepo;
        ctx.Folder = Subject.ToolOf().Folder;
        TranscriptFolder = subject == LauncherSubject ? "ArshuToolsDeploy" : Path.GetFileName(ScnRepo.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (subject != LauncherSubject)   // the clone's own panel, as the clone's runArshuPanel script runs it
        {
            string dist = Path.Combine(ScnRepo, "dist", "ArshuPanelAST-win-" + (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64") + ".exe");
            PanelBinary = File.Exists(dist) ? dist : null;
            Environment.SetEnvironmentVariable("ARSHU_PANEL_ROWS", "1");
        }
        ScenarioRuns.Clear();
        RefreshEmbeddedSkills();
        if (OwnCatalog == null && Agents.Any(IsAppAgent) && scenarios.Any(x => x.AppScript.Length == 0 && !x.OnSession)) AppDriverStart(ctx);   // its start overlaps with the first clean start
        try
        {
            // The desktop is looked at before every scenario (Windows and Linux; a look costs milliseconds): a session that is disconnected or locked part way through a run (the remote desktop
            // dropped, someone signed in at the console) has no input desktop, and every scenario after it would fail the same way: gdigrab error 5, 45 failures in two minutes on winpc.
            // The run says so once, names the scenario it could not start, and leaves the others not run.
            string? desktopLost = null;
            foreach (string agent in Agents)
                foreach (var scenario in scenarios.Where(x => RunsFor(agent, x)))
                {
                    if (desktopLost != null) continue;
                    if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && DesktopProblem() is { } lost)
                    {
                        desktopLost = lost;
                        ctx.Check($"[{agent}-{scenario.Id}] the desktop is still there before the scenario starts", () => lost + " The scenarios from here on were not run.");
                        continue;
                    }
                    RunScenario(ctx, agent, scenario);
                }
            for (int attempt = 2; attempt <= RetryFailed + 1; attempt++)
            {
                var again = new List<(string Agent, Scn Scenario, string Why)>();
                foreach (string agent in Agents)
                    foreach (var scenario in scenarios.Where(x => RunsFor(agent, x)))
                        if (ctx.Steps.FirstOrDefault(s => s.Name.StartsWith($"[{agent}-{scenario.Id}]", StringComparison.Ordinal) && !s.Pass) is { } bad)
                            again.Add((agent, scenario, bad.Name + ": " + Tail(bad.Detail)));
                if (again.Count == 0) break;
                foreach (var (agent, scenario, why) in again)
                {
                    string tag = $"[{agent}-{scenario.Id}]";
                    ctx.Steps.RemoveAll(s => s.Name.StartsWith(tag, StringComparison.Ordinal));
                    ScenarioRuns.RemoveAll(r => r.Agent == agent && r.Scenario.Id == scenario.Id);
                    Console.WriteLine($"   RETRY {tag} attempt {attempt} of {RetryFailed + 1}: the earlier attempt failed at {why}");
                    RunScenario(ctx, agent, scenario);
                    if (!ctx.Steps.Any(s => s.Name.StartsWith(tag, StringComparison.Ordinal) && !s.Pass))   // only a retry that passed is named; a failed one shows its own failing steps
                        ctx.Check($"{tag} attempt {attempt} of {RetryFailed + 1} (the earlier attempt failed at {why})", () => null);
                }
            }
        }
        finally { ctx.Deploy = scratch; PanelBinary = null; Subject = LauncherSubject; TranscriptFolder = "ArshuToolsDeploy"; }
        return true;
    }

    /// <summary>
    /// The launcher writes its embedded skills (arshu-launcher-doctor, arshu-launcher-install, arshu-feedback) into each harness's skills folder only while they are not there yet, so a copy
    /// written by an older build stays. A stale doctor skill names a plain `dotnet run`, which rebuilds the launcher that is running and fails with CS2012 (the dll is mapped);
    /// the current text says `--no-build`. The generated copies are removed before the run and the launcher under test writes its own.
    /// arshu-browser is copied from the folder's staged skills/ the same way (an old browser.mjs stayed in the harness folders for weeks). Its copies are overwritten with the staged
    /// files, not removed: a harness whose sandbox keeps .agents read-only (codex in a folder it does not trust) could not write them again.
    /// </summary>
    static void RefreshEmbeddedSkills()
    {
        string stagedBrowser = Path.Combine(ScnRepo, "skills", "arshu-browser");
        foreach (string harnessFolder in new[] { ".claude", ".agents", ".pi" })
        {
            foreach (string skill in Subject.GeneratedSkills)
            {
                string folder = Path.Combine(ScnRepo, harnessFolder, "skills", skill);
                if (!Directory.Exists(folder)) continue;
                Directory.Delete(folder, true);
                Console.WriteLine($"   removed the generated skill {folder} (the launcher writes the current one)");
            }
            string browser = Path.Combine(ScnRepo, harnessFolder, "skills", "arshu-browser");
            if (Directory.Exists(browser) && Directory.Exists(stagedBrowser)) CopyFolder(stagedBrowser, browser);
        }
    }

    /// <summary>
    /// The browser of the scenario before can outlive its window (its background processes keep the profile open for a while). The next launch then either fails ("access to
    /// .arshu\arshu-launcher\profile\ActorSafetyLists was denied") or reuses that browser, which opens maximised instead of placed. So the browsers whose command line names this
    /// test folder's .arshu are ended, the profile folder is waited for until nothing holds it, and it is removed. The removal is the runner's: the launcher deletes a stale profile
    /// itself, but when codex runs it (as the CodexSandboxUsers account, which has read access only to what another account created) it is refused, so the scenario depends on which
    /// harness ran before. Only a browser of this test folder is touched, never the person's own session. Windows only (elsewhere the profile is free as soon as the window is).
    /// Null when the profile is gone, else why not.
    /// </summary>
    /// <summary>The browser profiles of a tool's folder under .arshu: profile, profile-&lt;port&gt; and the web tool's page window's "window".</summary>
    static string[] Profiles(string desk) => Directory.GetDirectories(desk, "profile*").Concat(Directory.GetDirectories(desk, "window")).ToArray();

    internal static string? ReleaseBrowserProfile(string arshuDir, string toolFolder = "arshu-launcher")
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(arshuDir)) return null;
        string script = "Get-CimInstance Win32_Process | Where-Object { $_.Name -match '^(chrome|msedge)\\.exe$' -and $_.CommandLine -and $_.CommandLine.IndexOf('" + arshuDir.Replace("'", "''") + "', [StringComparison]::OrdinalIgnoreCase) -ge 0 } | ForEach-Object { & taskkill /F /T /PID $_.ProcessId | Out-Null }";
        var watch = Stopwatch.StartNew();
        string desk = Path.Combine(arshuDir, toolFolder);   // arshu-launcher, or arshu-launcher-web (its browser's profile, and its page window's in "window")
        // A browser of this test folder holds its profile folder while it runs, so with every profile free there is none to end and the list of the browsers' command
        // lines (PowerShell and WMI: 5.1 s, measured 2026-12-08) is not asked.
        bool held = Directory.Exists(desk) && Profiles(desk).Any(profile => !ProfileFree(profile));
        // The scenario before ended its browser a moment ago (the runner killed it), and a killed browser's processes keep the profile for a few seconds while they end. That is
        // waited for first: the list (PowerShell, WMI: 8.6 s) and the holders question (Restart Manager: 44 s) found nothing but a process that was ending (H2 after H1, 2026-12-08).
        if (held)
        {
            held = !WaitFor(() => Profiles(desk).All(ProfileFree), 15);
            Console.WriteLine($"   clean start: a profile was held; {(held ? "it is still held after" : "it came free by itself in")} {watch.Elapsed.TotalSeconds:0.0} s");
        }
        if (held)
        {
            var (code, output) = Run(Start("powershell", Path.GetTempPath(), "-NoProfile", "-Command", script), 60);
            if (code != 0) return $"the browsers still on {arshuDir} could not be ended: {output.Trim()}";
        }
        double listed = watch.Elapsed.TotalSeconds;
        if (!Directory.Exists(desk)) { Console.WriteLine($"   clean start: the browser list took {listed:0.0} s; no profile to release"); return null; }
        // One profile per DevTools port (profile-<port>), and the older plain "profile": all of them are released; the web tool's page window has its own ("window").
        foreach (string profile in Profiles(desk))
        {
            watch.Restart();
            // A browser process that still holds a file of the profile is a browser of this test folder, whatever its command line says: it is ended too (measured 2026-12-08:
            // after the list above one chrome.exe still held the profile for more than 20 s, and H2 failed its clean start).
            if (!ProfileFree(profile))
            {
                var holders = HoldersOf(profile);
                Console.WriteLine($"   clean start: {Path.GetFileName(profile)} is held; its holders were asked in {watch.Elapsed.TotalSeconds:0.0} s: {(holders.Found.Count == 0 ? holders.Why : string.Join(", ", holders.Found.Select(h => $"{h.Name} (pid {h.Pid})")))}");
                foreach (var (pid, name) in holders.Found.Where(h => Regex.IsMatch(h.Name, @"^(chrome|msedge)(.exe)?$", RegexOptions.IgnoreCase) || h.Name.Contains("Chrome", StringComparison.OrdinalIgnoreCase) || h.Name.Contains("Edge", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"   clean start: {name} (pid {pid}) still holds {Path.GetFileName(profile)} after the browser list; its command line: {CommandLineOf(pid) ?? "(not readable)"}; it is ended");
                    try { using var holder = Process.GetProcessById(pid); holder.Kill(true); }
                    catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* it ended by itself in between */ }
                }
            }
            if (!WaitFor(() => ProfileFree(profile), 20)) return $"{profile} is still held by a process after 20 s ({ProfileHolders(profile)})";
            double freed = watch.Elapsed.TotalSeconds;
            watch.Restart();
            try { Directory.Delete(profile, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"{profile} could not be removed ({e.Message}; {ProfileHolders(profile)})"; }
            Console.WriteLine($"   clean start: the browser list took {listed:0.0} s; {Path.GetFileName(profile)} was free after {freed:0.0} s and removed in {watch.Elapsed.TotalSeconds:0.0} s");
        }
        return null;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    struct RmProcessInfo
    {
        public int ProcessId; public uint StartLow; public uint StartHigh;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
        public int ApplicationType; public uint AppStatus; public uint SessionId; public int Restartable;
    }
    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr app, uint services, string[]? serviceNames);
    [System.Runtime.InteropServices.DllImport("rstrtmgr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int RmGetList(uint session, out uint needed, ref uint count, [System.Runtime.InteropServices.In, System.Runtime.InteropServices.Out] RmProcessInfo[]? infos, ref uint reasons);

    /// <summary>Who holds a file of the folder open, as Windows' Restart Manager names them ("chrome.exe (pid 1234)"), for the failure message: the wait says a process holds the
    /// profile, this says which. A process that only has the folder as its working folder holds no file and is not named; the text says so when nothing is found.</summary>
    internal static string ProfileHolders(string folder)
    {
        var (found, why) = HoldersOf(folder);
        return found.Count == 0 ? why : "held by " + string.Join(", ", found.Select(h => $"{h.Name} (pid {h.Pid})"));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CloseHandle")] static extern bool CloseProcessHandle(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);

    /// <summary>The command line of a process, asked of Windows directly (no process list); null when it cannot be read (another account's process, or it has ended).</summary>
    internal static string? CommandLineOf(int pid)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr handle = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (handle == IntPtr.Zero) return null;
        try
        {
            NtQueryInformationProcess(handle, 60, IntPtr.Zero, 0, out int size);   // ProcessCommandLineInformation: a UNICODE_STRING, then its characters
            if (size <= 0) return null;
            IntPtr buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(handle, 60, buffer, size, out _) != 0) return null;
                int chars = (ushort)System.Runtime.InteropServices.Marshal.ReadInt16(buffer) / 2;
                return chars == 0 ? "" : System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer, IntPtr.Size), chars);
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
        }
        finally { CloseProcessHandle(handle); }
    }

    /// <summary>The processes that hold a file of the folder open (pid and name), and, when none is found, why not.</summary>
    internal static (List<(int Pid, string Name)> Found, string Why) HoldersOf(string folder)
    {
        var none = new List<(int Pid, string Name)>();
        (List<(int Pid, string Name)>, string) No(string why) => (none, why);
        if (!OperatingSystem.IsWindows()) return No("holders not asked");
        string[] files;
        // the files nearest the top first, 600 at most: a browser holds its lock, state and database files there, and the Restart Manager takes seconds for thousands of cache files
        try { files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).Take(600).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return No("holders not read: " + e.Message); }
        if (files.Length == 0) return No("it has no file: a process has it as its working folder");
        if (RmStartSession(out uint session, 0, new StringBuilder(64)) != 0) return No("holders not asked: the Restart Manager did not start");
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, null) != 0) return No("holders not asked: the files were not registered");
            uint count = 0, reasons = 0;
            int first = RmGetList(session, out uint needed, ref count, null, ref reasons);
            if (first == 0 || needed == 0) return No("no process has one of its files open: a process has it as its working folder, or it was let go just now");
            var infos = new RmProcessInfo[needed];
            count = needed;
            if (RmGetList(session, out needed, ref count, infos, ref reasons) != 0) return No("holders not read");
            return (infos.Take((int)count).Select(i => (i.ProcessId, i.AppName)).ToList(), "");
        }
        finally { RmEndSession(session); }
    }

    /// <summary>
    /// A tool of this test folder that an earlier scenario left running holds its compiled file: when the staged tool has changed since, `dotnet run` cannot write the new build
    /// ("MSB3027 could not copy apphost.exe", measured 2026-12-08: runArshuLauncher.exe of an earlier scenario, H1 then failed with no session.json). So the tool processes of
    /// this folder are ended: a process named runArshu* or Arshu* whose program is in the folder, or was built by `dotnet run` from a source in it (the build folder's
    /// build-start.cache names the source). A tool of any other folder (the person's own session) is not touched. Windows only (elsewhere a running program does not lock its file).
    /// Returns what was ended, "name (pid n)" each.
    /// </summary>
    internal static List<string> EndLeftoverTools(string repo)
    {
        var ended = new List<string>();
        if (!OperatingSystem.IsWindows()) return ended;
        string root = Path.GetFullPath(repo).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || !(process.ProcessName.StartsWith("runArshu", StringComparison.OrdinalIgnoreCase) || process.ProcessName.StartsWith("Arshu", StringComparison.OrdinalIgnoreCase))) continue;
                    string? program = process.MainModule?.FileName;
                    if (program == null || !ToolOfFolder(program, root)) continue;
                    string name = $"{process.ProcessName} (pid {process.Id})";
                    process.Kill(true);
                    process.WaitForExit(10000);
                    ended.Add(name);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { /* it ended in between, or it is another account's: not a tool this run started */ }
            }
        return ended;
    }

    /// <summary>True when the program file is in the folder (root ends with the separator), or is the build `dotnet run` made of a source file in it: one of the three folders above the program holds build-start.cache, whose text is the source's path.</summary>
    internal static bool ToolOfFolder(string program, string root)
    {
        if (program.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        string? folder = Path.GetDirectoryName(program);
        for (int up = 0; up < 3 && folder != null; up++, folder = Path.GetDirectoryName(folder))
        {
            string record = Path.Combine(folder, "build-start.cache");
            if (!File.Exists(record)) continue;
            try { return File.ReadAllText(record).Trim().StartsWith(root, StringComparison.OrdinalIgnoreCase); }
            catch (IOException) { return false; }
        }
        return false;
    }

    /// <summary>The icacls arguments that give Windows' Codex sandbox account modify rights on a folder and everything below it (inherited by what is created there later). Pure.</summary>
    internal static string[] CodexGrantArguments(string repo, string machine) =>
        new[] { repo, "/grant", $"{machine}\\CodexSandboxUsers:(OI)(CI)(M)", "/Q" };

    static bool codexAccessEnsured;

    /// <summary>
    /// Windows runs codex's commands as a separate account (CodexSandboxUsers), which may only change what it was granted. codex grants itself modify rights on its workspace the first time
    /// it starts there, and its first command can run before that is done: the launcher then fails with "access to .arshu\arshu-launcher\profile was denied" (winpc, the first codex scenario
    /// of a run). The grant is made here, once per run, before the first codex scenario: the same rights codex would add, so nothing is widened. Windows only, and only where the account exists.
    /// </summary>
    static void EnsureCodexSandboxAccess(string repo)
    {
        if (codexAccessEnsured || !OperatingSystem.IsWindows()) return;
        codexAccessEnsured = true;
        var (exists, _) = Run(Start("net", Path.GetTempPath(), new[] { "localgroup", "CodexSandboxUsers" }), 20);
        if (exists != 0) return;
        var (code, output) = Run(Start("icacls", Path.GetTempPath(), CodexGrantArguments(repo, Environment.MachineName)), 120);
        Console.WriteLine(code == 0 ? "   granted the Codex sandbox account modify rights on the test folder" : $"   could not grant the Codex sandbox account rights ({output.Trim()}); codex's own first use sets them");
    }

    /// <summary>True when the folder can be renamed and renamed back, which Windows refuses while a process holds a file in it.</summary>
    internal static bool ProfileFree(string profile)
    {
        try { string probe = profile + ".probe"; Directory.Move(profile, probe); Directory.Move(probe, profile); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static string OtherOf(string agent) => agent switch { "claude" => "codex", "codex" => "pi", "claudeapp" => "codex", _ => "claude" };

    /// <summary>The command line that runs a tool: a source file by `dotnet run <file> --` (the published tools), anything else is a staged binary run by its relative path, which cmd.exe and
    /// PowerShell on Windows take as .\<path with backslashes> and a Unix shell as ./<path>. Pure.</summary>
    internal static string RunCommand(string file, bool windows) => file.EndsWith(".cs", StringComparison.Ordinal) ? "dotnet run " + file + " --"
        : windows ? ".\\" + file.Replace('/', '\\') : "./" + file;
    static string RunCommand(string file) => RunCommand(file, OperatingSystem.IsWindows());

    /// <summary>The catalog's scenarios of this run, by the tool they run on: the tool's, the Session skill's and the panel's on the tool (Launcher or Launcher AST), the Editor skill's beside
    /// the Editor (its subject runs the Launcher AST and the Host with the Editor's page server in a scratch folder). Each subject's scenarios run as one set, the tool's first.</summary>
    static bool CatalogScenarios(Ctx ctx)
    {
        if (CatalogSubjectMissing(ctx)) return false;
        string all = ScenarioFilter;
        var ids = all.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sets = new List<(ScnSubject Subject, string[] Ids)>
        {
            (CatalogSubject(), ids.Where(id => ScenarioOwners.GetValueOrDefault(id) != "editor").ToArray()),
            (EditorSubject, ids.Where(id => ScenarioOwners.GetValueOrDefault(id) == "editor").ToArray()),
        };
        bool ran = false;
        var notRun = new List<string>();
        try
        {
            foreach (var (subject, subset) in sets.Where(x => x.Ids.Length > 0))
            {
                ScenarioFilter = string.Join(",", subset);
                ctx.NotRunReason = "";
                if (Scenarios(ctx, subject, "")) ran = true;
                else notRun.Add($"{subject.Label}: {ctx.NotRunReason}");
            }
        }
        finally { ScenarioFilter = all; }
        ctx.NotRunReason = string.Join("; ", notRun);
        if (ran && notRun.Count > 0) ctx.Check("every scenario set of the run started", () => string.Join("; ", notRun));
        return ran;
    }

    /// <summary>
    /// What the prompt adds for the harness that runs its commands in a sandbox (codex): inside it the tool cannot open its windows (wt.exe: Access is denied; the browser exits). Run in the
    /// foreground codex sees that and runs the tool again outside the sandbox; started in the background (Start-Process) it sees nothing and reports a start, and no session comes
    /// (H1 and H2 of the Launcher Web, H1 of the Launcher AST, 2026-12-09). A person at codex says the same words. Empty for the others. Pure.
    /// </summary>
    internal static string OutsideText(string agent) => agent == "codex" ? " outside the sandbox" : "";

    /// <summary>The text a scenario expects in a command's output, for an app: the doctor and the like name the app's command-line harness (claude), not the app.</summary>
    static string AppExpected(string text, string agent) => text.Replace("${harness}", agent.Replace("app", "")).Replace("${other}", OtherOf(agent));

    static string Expand(string text, string agent) =>
        text.Replace("${harness}", agent).Replace("${other}", OtherOf(agent)).Replace("${otherReady}", OtherReadyText(OtherOf(agent))).Replace("${file}", Subject.ToolOf().File).Replace("${run}", RunCommand(Subject.ToolOf().File)).Replace("${ready}", ReadyText(agent)).Replace("${choices}", ChoicesText(agent)).Replace("${outside}", OutsideText(agent)).Replace("${otherChoices}", ChoicesText(OtherOf(agent)));

    /// <summary>The runArshuHost of the running scenario (the step host); null when none was started. One at a time: the scenarios of a run are sequential.</summary>
    static Process? HostProcess;
    static readonly StringBuilder HostOutput = new();

    /// <summary>
    /// The step host: starts runArshuHost in the background on the session.json the Launcher recorded (--session), the staged ArshuHostAST binary of the test folder when there is one,
    /// else csharp/ArshuHost/ArshuHostAST.cs of this repository through `dotnet run`, and waits for its one ready line "[arshu-host] ready:". Null when it is up, else why not
    /// (it refused and exited, or no ready line in time; its output is quoted).
    /// </summary>
    static string? StartHost(Ctx ctx, int seconds, bool fromSource = false)
    {
        StopHost();
        // fromSource: the panel's cases deploy the repository's files into a scratch folder, so the host runs from this repository's source there; the scenarios run the staged binary of the test folder when it exists.
        string cwd = fromSource ? ctx.Deploy : ScnRepo;
        string staged = fromSource ? "" : Path.Combine(ScnRepo, StagedBinary("ArshuHost", "ArshuHostAST").Replace('/', Path.DirectorySeparatorChar));
        string source = Path.Combine(ctx.Root, "csharp", "ArshuHost", "ArshuHostAST.cs");
        ProcessStartInfo start;
        if (staged.Length > 0 && File.Exists(staged)) start = Start(staged, cwd, "--session", SessionFile(ctx));
        else if (File.Exists(source)) start = Start("dotnet", cwd, "run", source, "--", "--session", SessionFile(ctx));
        else return $"neither the staged host {staged} nor {source} exists";
        lock (HostOutput) HostOutput.Clear();
        var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {start.FileName}");
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (HostOutput) HostOutput.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (HostOutput) HostOutput.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        HostProcess = process;
        bool Ready() { lock (HostOutput) return HostOutput.ToString().Contains("[arshu-host] ready:", StringComparison.Ordinal); }
        if (WaitFor(() => Ready() || process.HasExited, seconds) && Ready()) return null;
        string said; lock (HostOutput) said = HostOutput.ToString();
        return process.HasExited ? $"runArshuHost exited {process.ExitCode} without a ready line: {Tail(said)}" : $"no ready line within {seconds} s; it said: {Tail(said)}";
    }

    /// <summary>Ends the scenario's host process if it still runs (POST /quit ends it itself); a no-op when none was started.</summary>
    static void StopHost()
    {
        var process = HostProcess;
        HostProcess = null;
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }

    /// <summary>The ArshuEditorAST of the running scenario (the step editor); null when none was started. One at a time: the scenarios of a run are sequential.</summary>
    static Process? EditorProcess;
    static readonly StringBuilder EditorOutput = new();
    const int EditorScenarioPort = 9240;

    /// <summary>
    /// The step editor: starts `ArshuEditorAST --serve --root &lt;the scenario folder&gt; --session &lt;the Launcher's session.json&gt;` in the background (the file of the scenario folder, run through `dotnet run`),
    /// waits for its address line, then validates what a person's browser and a hostile page would meet: the page answers 200 on 127.0.0.1, a request with a foreign Host is refused 400, a
    /// write from a foreign Origin is refused 403, and session.json now records the address (editor, editorPort). The notification is the evidence: each status and the server's own reply text.
    /// Null when all of it holds, else why not.
    /// </summary>
    static string? StartEditor(Ctx ctx, int seconds, Action<string> evidence)
    {
        StopEditor();
        string source = Path.Combine(ScnRepo, "ArshuEditorAST.cs");
        if (!File.Exists(source)) return $"{source} is missing (the scenario folder holds the Editor beside the Launcher)";
        var start = Start("dotnet", ScnRepo, "run", source, "--", "--serve", "--port", EditorScenarioPort.ToString(CultureInfo.InvariantCulture), "--root", ScnRepo, "--session", SessionFile(ctx));
        lock (EditorOutput) EditorOutput.Clear();
        var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {start.FileName}");
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (EditorOutput) EditorOutput.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (EditorOutput) EditorOutput.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        EditorProcess = process;
        string address = $"http://127.0.0.1:{EditorScenarioPort}/";
        bool Ready() { lock (EditorOutput) return EditorOutput.ToString().Contains("[arshu-editor] open " + address, StringComparison.Ordinal); }
        if (!WaitFor(() => Ready() || process.HasExited, seconds) || !Ready())
        {
            string said; lock (EditorOutput) said = EditorOutput.ToString();
            return process.HasExited ? $"ArshuEditorAST exited {process.ExitCode} without its address line: {Tail(said)}" : $"no address line within {seconds} s; it said: {Tail(said)}";
        }
        var seen = new List<string>();
        try
        {
            using (var page = Http.Send(new HttpRequestMessage(HttpMethod.Get, address)))
            {
                seen.Add($"GET / {(int)page.StatusCode}");
                if ((int)page.StatusCode != 200) return $"GET {address} answered {(int)page.StatusCode}, not 200 ({string.Join("; ", seen)})";
            }
            using (var foreignHost = new HttpRequestMessage(HttpMethod.Get, address))
            {
                foreignHost.Headers.Host = "evil.example";
                using var reply = Http.Send(foreignHost);
                seen.Add($"Host evil.example {(int)reply.StatusCode} '{reply.Content.ReadAsStringAsync().Result.Trim()}'");
                if ((int)reply.StatusCode != 400) return $"a request with Host evil.example answered {(int)reply.StatusCode}, not 400 ({string.Join("; ", seen)})";
            }
            using (var foreignWrite = new HttpRequestMessage(HttpMethod.Post, address + "api/save") { Content = new StringContent("{}", Encoding.UTF8, "application/json") })
            {
                foreignWrite.Headers.TryAddWithoutValidation("Origin", "http://evil.example");
                using var reply = Http.Send(foreignWrite);
                seen.Add($"POST /api/save Origin evil.example {(int)reply.StatusCode} '{reply.Content.ReadAsStringAsync().Result.Trim()}'");
                if ((int)reply.StatusCode != 403) return $"a write with Origin evil.example answered {(int)reply.StatusCode}, not 403 ({string.Join("; ", seen)})";
            }
            using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
            if (!session.RootElement.TryGetProperty("editor", out var recorded) || recorded.GetString() != address) return $"session.json does not record the editor address {address}: {Tail(session.RootElement.ToString())}";
            if (!session.RootElement.TryGetProperty("editorPort", out var recordedPort) || recordedPort.GetInt32() != EditorScenarioPort) return $"session.json does not record editorPort {EditorScenarioPort}: {Tail(session.RootElement.ToString())}";
            seen.Add($"session.json editor {recorded.GetString()} editorPort {recordedPort.GetInt32()}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return $"the editor's checks failed: {e.Message} ({string.Join("; ", seen)})";
        }
        finally { evidence(string.Join("; ", seen)); }
    }

    /// <summary>Ends the scenario's editor if it still runs (no Ctrl+C reaches a background process, so it is killed; session.json goes with the session's end); a no-op when none was started.</summary>
    static void StopEditor()
    {
        var process = EditorProcess;
        EditorProcess = null;
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }

    /// <summary>
    /// The step video, on the Host's /video routes. With nothing recording POST /video/stop is refused ("not recording", recording false). Then the host's /status says whether it offers video:
    /// when it does, POST /video/start?target=&lt;target&gt; answers ok and recording true, two seconds later POST /video/stop answers ok and recording false, and the capture
    /// folder holds one more non-empty .mkv/.mov; when it does not (no ffmpeg), the start is refused with the host's reason "video capture is off" and the evidence says UNMEASURED: the
    /// refusal was checked, the recording was not. Null when it all holds, else why not.
    /// </summary>
    static string? VideoRoutes(Ctx ctx, string target, Action<string> evidence)
    {
        var seen = new List<string>();
        try
        {
            using (var idle = Call(ctx, HttpMethod.Post, "/video/stop", out string error))
            {
                if (idle == null) return error;
                bool ok = idle.RootElement.GetProperty("ok").GetBoolean();
                string message = idle.RootElement.GetProperty("message").GetString() ?? "";
                seen.Add($"stop idle: ok {ok.ToString().ToLowerInvariant()} '{message}'");
                if (ok || !message.Contains("not recording", StringComparison.Ordinal) || idle.RootElement.GetProperty("recording").GetBoolean()) return $"POST /video/stop with nothing recording was not refused as 'not recording': {Tail(idle.RootElement.ToString())}";
            }
            bool offered;
            string? folder;
            using (var status = Call(ctx, HttpMethod.Get, "/status", out string error))
            {
                if (status == null) return error;
                offered = status.RootElement.GetProperty("video").GetBoolean();
                folder = status.RootElement.TryGetProperty("folder", out var f) ? f.GetString() : null;
                seen.Add($"status: video {offered.ToString().ToLowerInvariant()} folder {folder}");
            }
            if (!offered)
            {
                using var refused = Call(ctx, HttpMethod.Post, "/video/start?target=" + target, out string error);
                if (refused == null) return error;
                string message = refused.RootElement.GetProperty("message").GetString() ?? "";
                seen.Add($"start: ok {refused.RootElement.GetProperty("ok").GetBoolean().ToString().ToLowerInvariant()} '{message}'");
                if (refused.RootElement.GetProperty("ok").GetBoolean() || !message.Contains("video capture is off", StringComparison.Ordinal)) return $"the host offers no video but POST /video/start was not refused with 'video capture is off': {Tail(refused.RootElement.ToString())}";
                seen.Add("UNMEASURED: the host offers no video here (no ffmpeg), so only its refusals were checked, no recording was made");
                return null;
            }
            if (folder == null) return "the host offers video but /status names no capture folder";
            int Files() => Directory.Exists(folder) ? Directory.GetFiles(folder).Count(x => x.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) || x.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)) : 0;
            int before = Files();
            using (var started = Call(ctx, HttpMethod.Post, "/video/start?target=" + target, out string error))
            {
                if (started == null) return error;
                bool ok = started.RootElement.GetProperty("ok").GetBoolean();
                seen.Add($"start: ok {ok.ToString().ToLowerInvariant()} '{started.RootElement.GetProperty("message").GetString()}'");
                if (!ok || !started.RootElement.GetProperty("recording").GetBoolean()) return $"POST /video/start?target={target} did not start a recording: {Tail(started.RootElement.ToString())}";
            }
            Thread.Sleep(2000);
            using (var stopped = Call(ctx, HttpMethod.Post, "/video/stop", out string error))
            {
                if (stopped == null) return error;
                bool ok = stopped.RootElement.GetProperty("ok").GetBoolean();
                seen.Add($"stop: ok {ok.ToString().ToLowerInvariant()} '{stopped.RootElement.GetProperty("message").GetString()}'");
                if (!ok || stopped.RootElement.GetProperty("recording").GetBoolean()) return $"POST /video/stop did not end the recording: {Tail(stopped.RootElement.ToString())}";
            }
            if (!WaitFor(() => Files() == before + 1, 30)) return $"the capture folder {folder} holds {Files()} videos, not {before + 1}";
            string newest = Directory.GetFiles(folder).Where(x => x.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) || x.EndsWith(".mov", StringComparison.OrdinalIgnoreCase)).OrderByDescending(File.GetLastWriteTimeUtc).First();
            long size = new FileInfo(newest).Length;
            seen.Add($"file {Path.GetFileName(newest)} {size} bytes");
            return size > 0 ? null : $"the recording {newest} is empty";
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or IOException)
        {
            return $"the video routes' reply was not as the host writes it: {e.Message} ({string.Join("; ", seen)})";
        }
        finally { evidence(string.Join("; ", seen)); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>The file a host's reply "saved &lt;file&gt; (&lt;size&gt;...)" names, or null.</summary>
    internal static string? SavedFile(string message)
    {
        int open = message.LastIndexOf(" (", StringComparison.Ordinal);
        return message.StartsWith("saved ", StringComparison.Ordinal) && open > 6 ? message[6..open] : null;
    }

    /// <summary>The value after "All:" in what ffmpeg's ssim filter prints (1 for the same picture), or null.</summary>
    internal static double? SsimAll(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"SSIM .*All:([0-9.]+)");
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double all) ? all : null;
    }

    /// <summary>
    /// The step capture with window:&lt;terminal|browser&gt;, on the Host's /screenshot?window= route. The reply must name that window and a png file that exists. On Windows the
    /// session's other window is then moved on top of it (topmost, over its whole rectangle; the point in its middle must belong to the cover), a second capture is taken, the
    /// cover goes back to its place, and the two pictures must be alike (ffmpeg's ssim, All at least 0.9: a capture that showed the cover would be far below). A host that cannot
    /// grab a window (no gfxcapture filter, not Windows) refuses with its own reason and the evidence says UNMEASURED. Null when it all holds, else why not.
    /// </summary>
    static string? WindowShot(Ctx ctx, string which, Win? term, Action<string> evidence)
    {
        var seen = new List<string>();
        try
        {
            if (Post(ctx, "/screenshot?window=" + which, out string first) is string refused)
            {
                if (!refused.Contains("needs Windows and an ffmpeg with the gfxcapture filter", StringComparison.Ordinal)) return refused;
                seen.Add("UNMEASURED: the host cannot grab a window by itself here, so only its refusal was checked: " + refused);
                return null;
            }
            seen.Add($"uncovered: '{first}'");
            if (!first.Contains($"the {which}'s window", StringComparison.Ordinal)) return $"the reply does not name the {which}'s window: {first}";
            if (SavedFile(first) is not string plain || !File.Exists(plain) || new FileInfo(plain).Length == 0) return $"no png file behind the reply '{first}'";
            if (!OperatingSystem.IsWindows()) return null;
            Win? browser = Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser);
            Win? terminal = term == null ? null : Windows(term.Class).FirstOrDefault(w => w.Handle == term.Handle);
            if (browser == null || terminal == null) return "the session's terminal or browser window is not there to cover with";
            var (subject, cover) = which == "terminal" ? (terminal, browser) : (browser, terminal);
            string covered;
            try
            {
                // HWND_TOPMOST (-1), SWP_NOACTIVATE (0x10): over the subject's whole rectangle, above every window
                if (!SetWindowPos(cover.Handle, new IntPtr(-1), subject.Left, subject.Top, subject.Right - subject.Left, subject.Bottom - subject.Top, 0x0010))
                    return $"the cover could not be moved over the {which}'s window (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})";
                Thread.Sleep(700);
                IntPtr top = GetAncestor(WindowFromPoint((subject.Left + subject.Right) / 2, (subject.Top + subject.Bottom) / 2), 2);
                if (top != cover.Handle) return $"the cover is not on top of the {which}'s window, so the covered capture would prove nothing";
                if (Post(ctx, "/screenshot?window=" + which, out covered) is string coveredRefused) return "covered: " + coveredRefused;
            }
            finally
            {
                // HWND_NOTOPMOST (-2): back to its own place and out of the topmost band
                SetWindowPos(cover.Handle, new IntPtr(-2), cover.Left, cover.Top, cover.Right - cover.Left, cover.Bottom - cover.Top, 0x0010);
            }
            seen.Add($"covered: '{covered}'");
            if (SavedFile(covered) is not string hidden || !File.Exists(hidden)) return $"no png file behind the covered reply '{covered}'";
            var (code, text) = Run(Start("ffmpeg", Path.GetDirectoryName(plain)!, new[] { "-hide_banner", "-i", plain, "-i", hidden, "-lavfi", "[0:v][1:v]ssim", "-f", "null", "-" }), 60);
            if (code != 0 || SsimAll(text) is not double alike) return $"ffmpeg could not compare the two pictures (exit {code}): {Tail(text)}";
            seen.Add($"ssim {alike.ToString("0.###", CultureInfo.InvariantCulture)}");
            return alike >= 0.9 ? null : $"the picture taken while the other window covered the {which}'s window differs from the uncovered one (ssim {alike.ToString("0.###", CultureInfo.InvariantCulture)}, under 0.9): {plain} and {hidden}";
        }
        finally { evidence(string.Join("; ", seen)); }
    }


    /// <summary>The desktop-app harnesses (claudeapp, codexapp) have no terminal to type into: a scenario runs for one only when it names an AppScript (a runToolsRecord script); a terminal scenario runs for the terminal harnesses only. Pure.</summary>
    internal static bool IsAppAgent(string agent) => agent is "claudeapp" or "codexapp";
    // The Launcher's scenarios are common to every harness (owner, 2026-12-20): a feature is verified the same way whether the harness is a terminal agent or a desktop app; only HOW a step is done differs (RunAppAdapterScenario).
    // A scenario that names an AppScript (or runs on a session) is a skill's and runs for the apps only.
    static bool RunsFor(string agent, Scn scn) => OwnCatalog != null ? (scn.AppScript.Length > 0 || scn.OnSession) : (scn.AppScript.Length > 0 || scn.OnSession) ? IsAppAgent(agent) : true;   // a skill repository's own catalog is verified from a terminal harness: its scripts start the session and drive the skill's page

    /// <summary>
    /// One scenario in the Claude or Codex desktop app. The app is driven by the recorder (CI/runToolsRecord.cs: UI Automation, as a person uses it), with the scenario's script and
    /// --var HARNESS, RUNFOLDER and TOOLS; the scenario passes when the recorder exits 0, which it does only when every wait of the script was met. The recorder's own folder
    /// (CI/Analysis/runToolsRecord) keeps the clip and the marks. Nothing is typed into a terminal and no terminal text is read.
    /// </summary>
    static void RunAppScenario(Ctx ctx, string agent, Scn scn)
    {
        string tag = $"[{agent}-{scn.Id}]";
        ctx.Check($"{tag} {scn.Title}: the desktop app is driven by its script {scn.AppScript}", () =>
        {
            string recorder = Path.Combine(ctx.Root, "CI", "runToolsRecord.cs");
            string script = Path.Combine(OwnCatalog != null ? Path.GetDirectoryName(Path.GetDirectoryName(OwnCatalog))! : ctx.Root, scn.AppScript);   // a skill repository's scripts sit beside its own catalog
            if (!File.Exists(recorder)) return $"{recorder} is missing: the recorder drives the desktop app";
            if (!File.Exists(script)) return $"{script} is missing";
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { WorkingDirectory = ctx.Root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string a in new[] { "run", recorder, "--", "--script", script, "--var", "HARNESS=" + agent, "--var", "RUNFOLDER=" + ScnRepo, "--var", "TOOLS=" + ScnRepo, "--var", "SKILLREPO=" + (OwnCatalog != null ? Path.GetDirectoryName(Path.GetDirectoryName(OwnCatalog))! : ScnRepo) }) psi.ArgumentList.Add(a);
            using var process = new System.Diagnostics.Process { StartInfo = psi };
            var collected = new System.Text.StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (collected) collected.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (collected) collected.AppendLine(e.Data); };
            process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
            // not WaitForExit(): a daemon or a terminal the script started keeps the recorder's output pipe open after the recorder has ended, and waiting for the end of the stream would never return
            while (!process.HasExited) Thread.Sleep(300);
            Thread.Sleep(1500);
            string text; lock (collected) text = collected.ToString().Replace("\r", "").Trim();
            string last = text.Length == 0 ? "no output" : text.Split('\n')[^1];
            if (process.ExitCode != 0) { foreach (string line in text.Split('\n').TakeLast(14)) Console.WriteLine("      recorder: " + line); return $"the recorder exited {process.ExitCode}: {last}"; }
            return PublishAppScenario(ctx, agent, scn, script);
        });
    }

    // ---- the desktop apps as a harness (claudeapp, codexapp) ----------------------------------------------------------------------------------------
    // The Launcher's scenarios are the same for every harness; only how a step is done differs. For an app the steps of the terminal loop below are done through ONE recorder
    // process kept running (runToolsRecord.cs --serve: UI Automation and keys, no film), so there is no start-up per step or per scenario; the run's own film and marks cut the clips as for a terminal.
    /// <summary>Scenario id to the reason it has no counterpart for a desktop app (catalog field "appNotApplicable"): it is reported NOT APPLICABLE for claudeapp and codexapp (by design, not a gap): never run and never counted as passed.</summary>
    static readonly Dictionary<string, string> AppNotApplicable = new();

    static Process? AppDriver;
    static System.Collections.Concurrent.BlockingCollection<string>? AppLines;
    static bool AppReady;

    /// <summary>Starts the app driver in the background (idempotent); its compile and start overlap with the first scenario's clean start.</summary>
    static void AppDriverStart(Ctx ctx)
    {
        if (AppDriver != null && !AppDriver.HasExited) return;
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = ctx.Root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string a in new[] { "run", Path.Combine(ctx.Root, "CI", "runToolsRecord.cs"), "--", "--serve" }) psi.ArgumentList.Add(a);
        AppLines = new(); AppReady = false;
        var lines = AppLines;
        AppDriver = Process.Start(psi)!;
        AppDriver.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Add(e.Data); };
        AppDriver.ErrorDataReceived += (_, e) => { };
        AppDriver.BeginOutputReadLine(); AppDriver.BeginErrorReadLine();
    }

    /// <summary>One step to the app driver: null when it answered ok, else why not (its error, or no answer within the time).</summary>
    static string? AppDo(string stepJson, double seconds)
    {
        if (AppDriver == null || AppDriver.HasExited || AppLines == null) return "the app driver (runToolsRecord --serve) is not running";
        if (!AppReady)
        {
            var limit = DateTime.UtcNow.AddSeconds(180);
            while (!AppReady)
            {
                if (AppLines.TryTake(out var first, TimeSpan.FromMilliseconds(250))) { if (first.Trim() == "ready") AppReady = true; continue; }
                if (AppDriver.HasExited) return "the app driver exited before it was ready";
                if (DateTime.UtcNow > limit) return "the app driver was not ready in 180 s";
            }
        }
        AppDriver.StandardInput.WriteLine(stepJson); AppDriver.StandardInput.Flush();
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until;)
        {
            if (!AppLines.TryTake(out var line, TimeSpan.FromMilliseconds(250))) { if (AppDriver.HasExited) return "the app driver exited"; continue; }
            line = line.Trim();
            if (line == "ok") return null;
            if (line.StartsWith("error: ", StringComparison.Ordinal)) return line[7..];
            Console.WriteLine("      app: " + line);
        }
        return $"no answer from the app driver within {seconds:0} s";
    }

    static void AppDriverStop()
    {
        if (AppDriver == null) return;
        try { AppDriver.StandardInput.WriteLine("quit"); AppDriver.WaitForExit(10000); } catch (Exception) { }
        try { if (!AppDriver.HasExited) AppDriver.Kill(true); } catch (Exception) { }
        AppDriver = null; AppReady = false;
    }

    /// <summary>A step of the recorder's script form, as one JSON line for the app driver.</summary>
    static string AppJson(string what, string window = "", string command = "", string text = "", string keys = "", string url = "", double seconds = 0, double dwell = 0.3)
    {
        var o = new System.Text.Json.Nodes.JsonObject { ["Do"] = what };
        if (window.Length > 0) o["Window"] = window;
        if (command.Length > 0) o["Command"] = command;
        if (text.Length > 0) o["Text"] = text;
        if (keys.Length > 0) { o["Keys"] = keys; o["KeyDelayMs"] = 20; }
        if (url.Length > 0) o["Url"] = url;
        if (seconds > 0) o["Seconds"] = seconds;
        o["Dwell"] = dwell;
        return o.ToJsonString();
    }

    /// <summary>
    /// A scenario that runs on the session an earlier scenario of the group started in the app (onSession): it does not start the app and does not end the session, it only talks to the
    /// open page through its DevTools port, as a person clicks in it: pageUse (which tab), pageEval (a check, or an action that returns true), wait, mark, and endSession (the last scenario of a group
    /// ends the session through the launcher and checks that the port and the browser are gone). When no session is open the scenario fails and says which one should have started it.
    /// </summary>
    static void RunSessionScenario(Ctx ctx, string agent, Scn scn)
    {
        string tag = $"[{agent}-{scn.Id}]";
        PageFilter = "";
        // the session the earlier scenario started has its own port in its session file (the engine's CdpPort may be another one: it was picked while that session already held 9222)
        try
        {
            if (File.Exists(SessionFile(ctx)) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SessionFile(ctx)))?["cdp"]?.GetValue<string>() is { } cdp
                && int.TryParse(cdp[(cdp.LastIndexOf(':') + 1)..], out int sessionPort)) CdpPort = sessionPort;
        }
        catch (Exception) { /* the check below says nothing answers */ }
        if (!ctx.Check($"{tag} a session is open (an earlier scenario of the group started it in the app)", () => PortAnswers(CdpPort) ? null : $"nothing answers on port {CdpPort}: the scenario that starts the session has not passed")) return;
        bool ok = true;
        // ARSHU_PAGE_ONLY=1: the Host films the open session's page for the rest of the run, started here (the session's folder is known now)
        if (!PageFilmTried && Environment.GetEnvironmentVariable("ARSHU_PAGE_ONLY") == "1")
        {
            PageFilmTried = true;
            if (StartPageFilm(ctx) is { } noFilm) Console.WriteLine($"   {tag} {noFilm}; the run goes on without clips");
        }
        bool visual = scn.Gifs.Count > 0;      // a check (kind "check") is not filmed
        if (visual) Mark($"{agent}-{scn.Id}-start");
        if (PageFilming && visual) Thread.Sleep(1000);      // the film shows where the check starts (1 s), then the check, then its result (2 s)
        foreach (var step in scn.Steps)
        {
            if (!ok) break;
            switch (step.Do)
            {
                case "mark": Mark($"{agent}-{scn.Id}-{step.Name}"); break;
                case "wait": Thread.Sleep(step.Seconds * 1000); break;
                case "pageUse":
                    PageFilter = Expand(step.Text, agent);
                    ok = ctx.Check($"{tag} the page steps use the tab {(PageFilter.Length == 0 ? "first" : PageFilter)}", () => WaitFor(() => CdpEval("1").Ok, step.Seconds) ? null : $"no such tab within {step.Seconds} s: {PageError}");
                    if (ok && PageFilming) CdpCall("Page.bringToFront", "{}");      // the Host films the tab in front: it must be the tab the steps use
                    break;
                case "pageEval":
                    ok = ctx.Check($"{tag} the page: {step.Name}", () =>
                    {
                        string last = "";
                        PageError = "";
                        if (WaitFor(() => { var (done, value) = CdpEval(step.Text); last = value; return done && Truthy(value); }, step.Seconds)) return null;
                        return $"not within {step.Seconds} s (last answer '{Tail(last)}'){(PageError.Length > 0 ? "; the last read failed: " + PageError : "")}";
                    });
                    break;
                case "pageClose":
                    ok = ctx.Check($"{tag} the tab {(PageFilter.Length == 0 ? "first" : PageFilter)} was closed", () =>
                    {
                        string name = PageFilter;
                        if (!CdpCall("Page.close", "{}").Ok) return $"the tab could not be closed: {PageError}";
                        PageFilter = "";
                        return WaitFor(() => name.Length == 0 || !PageUrls().Any(u => name[0] == '=' ? u == name.Substring(1) : u.Contains(name, StringComparison.Ordinal)), 10) ? null : $"the tab '{name}' is still open 10 s after it was closed";
                    });
                    break;
                case "endSession":
                    ok = ctx.Check($"{tag} the session ends: port freed, browser window closed", () =>
                    {
                        string? failed = File.Exists(SessionFile(ctx)) ? EndSession(ctx, Subject.ToolOf()) : (PortAnswers(CdpPort) ? CloseBrowser() : null);
                        if (!string.IsNullOrEmpty(failed)) return failed;
                        if (!WaitFor(() => !PortAnswers(CdpPort), 60)) return $"127.0.0.1:{CdpPort} still answers 60 s after the end";
                        return WaitFor(() => !Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 20) ? null : "an Arshu browser window is still open 20 s after the end";
                    });
                    break;
                default: ok = ctx.Check($"{tag} the step '{step.Do}' is not one an onSession scenario can use", () => "use pageUse, pageEval, pageClose, wait, mark or endSession"); break;
            }
        }
        if (PageFilming && visual) Thread.Sleep(2000);
        if (visual) Mark($"{agent}-{scn.Id}-end");
        // a scenario that passed is a row of the report: its page and its page recording (cut from the film of the run when it ends: PublishLauncherScenarios)
        if (ok)
        {
            if (visual) ScenarioRuns.Add((agent, scn));      // a check has no clip to cut
            if (scn.Page.Length > 0)
            {
                string verificationRoot = EnsureVerificationRoot(), verification = Path.Combine(verificationRoot, PlatformName()), media = Path.Combine(verification, "media");
                SeedPlatformFolder(verificationRoot, verification);
                Directory.CreateDirectory(media);
                WriteScenarioPage(scn, verification, media);
            }
        }
    }

    /// <summary>True while the Host films the open session's page for the whole run (ARSHU_PAGE_ONLY=1): one recording, cut into a clip per scenario between its marks at the end.</summary>
    static bool PageFilming, PageFilmTried;
    static string PageFilmFile = "", PageHostUrl = "", PageHostToken = "";

    /// <summary>
    /// Starts the run's film of the page: the Host (ArshuHostAST, started here when none answers) records the browser alone (POST /video/start?target=browser), so no desktop film is
    /// needed and no window is minimised. Null when it films, else why not (the run then goes on without clips).
    /// </summary>
    static string? StartPageFilm(Ctx ctx)
    {
        using (var status = Call(ctx, HttpMethod.Get, "/status", out _)) { if (status == null && StartHost(ctx, 60) is { } why) return why; }
        using var doc = Call(ctx, HttpMethod.Post, "/video/start?target=browser", out string error);
        if (doc == null || !doc.RootElement.TryGetProperty("file", out var file) || file.GetString() is not { Length: > 0 } path) return "no page film: " + (doc == null ? error : doc.RootElement.ToString());
        // the Host's address and token are kept now: at the end of the case the engine no longer knows the session's folder, and a stop sent to the wrong place would leave the recording running
        using (var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)))) { PageHostUrl = session.RootElement.GetProperty("capture").GetString()!; PageHostToken = session.RootElement.GetProperty("captureToken").GetString()!; }
        Marks.Clear();
        filmStart = DateTime.UtcNow;
        PageFilmFile = path;
        PageFilming = true;
        return null;
    }

    /// <summary>Ends the run's page film; the film file once the Host has finished it, else "".</summary>
    static string StopPageFilm(Ctx ctx)
    {
        if (!PageFilming) return "";
        PageFilming = false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(PageHostUrl), "/video/stop")) { Content = new StringContent("") };
            request.Headers.Add("X-Arshu-Capture-Token", PageHostToken);
            using var response = Http.Send(request);
            if (!response.IsSuccessStatusCode) Console.WriteLine($"   the Host refused /video/stop: {(int)response.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Console.WriteLine($"   the page film was not stopped: {e.Message}"); }
        return WaitFor(() => File.Exists(PageFilmFile) && new FileInfo(PageFilmFile).Length > 0, 15) ? PageFilmFile : "";
    }

    /// <summary>
    /// A desktop-app scenario that passed is published like a terminal one: the recorder's clip (its GIF and its screen video) is copied into the platform folder's media/ as
    /// launcher-&lt;agent&gt;-&lt;Media&gt;[-&lt;gif&gt;].gif|mp4, and the scenario's page and its row in the index are written (WriteScenarioPage). Null when published, else the reason.
    /// </summary>
    static string? PublishAppScenario(Ctx ctx, string agent, Scn scn, string script)
    {
        string name;
        using (var doc = JsonDocument.Parse(File.ReadAllText(script), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            name = Str(doc.RootElement, "Name");
        string from = Path.Combine(ctx.Root, "CI", "Analysis", "runToolsRecord", name);
        string verificationRoot = EnsureVerificationRoot(), verification = Path.Combine(verificationRoot, PlatformName()), media = Path.Combine(verification, "media");
        SeedPlatformFolder(verificationRoot, verification);
        Directory.CreateDirectory(media);
        string baseName = $"launcher-{agent}-{scn.Media}";
        string gif = Path.Combine(from, name + ".gif"), video = Path.Combine(from, "screen.mp4");
        if (!File.Exists(gif) || !File.Exists(video)) return $"the recorder left no {name}.gif or screen.mp4 in {from}";
        string gifName = scn.Gifs.Count > 0 ? scn.Gifs[0].Name : "clip";
        File.Copy(gif, Path.Combine(media, $"{baseName}-{gifName}.gif"), true);
        File.Copy(video, Path.Combine(media, baseName + ".mp4"), true);
        if (scn.Page.Length > 0) WriteScenarioPage(scn, verification, media);
        Console.WriteLine($"   verification: {agent}-{scn.Id} published to {media}");
        return null;
    }

    static void RunScenario(Ctx ctx, string agent, Scn scn)
    {
        if (IsAppAgent(agent) && OwnCatalog == null && AppNotApplicable.TryGetValue(scn.Id, out var naWhy)) { Console.WriteLine($"   NOT APPLICABLE  [{agent}-{scn.Id}] {scn.Title}: {naWhy}"); return; }
        bool appHarness = IsAppAgent(agent) && OwnCatalog == null && scn.AppScript.Length == 0 && !scn.OnSession;   // a Launcher scenario in a desktop app: the terminal loop below, the app's way
        if ((IsAppAgent(agent) && !appHarness) || OwnCatalog != null) { if (scn.OnSession) RunSessionScenario(ctx, agent, scn); else RunAppScenario(ctx, agent, scn); return; }
        string tag = $"[{agent}-{scn.Id}]";
        string pre = $"{agent}-{scn.Id}";
        string appLabel = agent == "codexapp" ? "Codex" : "Claude";   // what the step names say
        string appName = agent == "codexapp" ? "ChatGPT" : "Claude";   // the Codex desktop app's window is titled ChatGPT
        string appUrl = agent == "codexapp" ? "shell:AppsFolder\\OpenAI.Codex_2p2nqsd0c76g0!App" : "shell:AppsFolder\\com.squirrel.AnthropicClaude.claude";
        var scnStarted = DateTime.Now;
        PageFilter = "";
        if (agent == "codex") EnsureCodexSandboxAccess(ScnRepo);   // before codex's first command in this folder, not while it races with its own setup
        if (!ctx.Check($"{tag} clean start: nothing of an earlier test is left", () =>
            {
                if (ScnHasDocuments && Subject.Prepare != null) WriteScenarioDocuments(ScnRepo);
                // the launcher saves the last --skill, --position and --ratio in its (git-ignored) runArshuLauncher.json; a scenario starts from the defaults, not from the one before
                string defaultsFile = Path.Combine(ScnRepo, Subject.DefaultsFile);
                if (File.Exists(defaultsFile))
                {
                    var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(defaultsFile))!.AsObject();
                    node["DefaultSkill"] = ""; node["DefaultPosition"] = "left:right"; node["DefaultRatio"] = "1:2";
                    File.WriteAllText(defaultsFile, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                }
                foreach (string ended in EndLeftoverTools(ScnRepo)) Console.WriteLine($"   clean start: {ended} of an earlier scenario was still running; it is ended (it holds the tool's compiled file, so a changed tool could not be built)");
                var cleanWatch = Stopwatch.StartNew();
                // The folder's own .arshu, and the one beside the tool file: an agent told to run the tool by its path may cd there first (pi, 2026-12-08: that browser kept the port and failed
                // the clean start of every scenario after it).
                foreach (string workspace in new[] { ScnRepo, Path.GetDirectoryName(Path.Combine(ScnRepo, Subject.ToolOf().File))! }.Distinct())
                    if (ReleaseBrowserProfile(Path.Combine(workspace, ".arshu"), Subject.ToolOf().Folder) is { } held) return held;
                double released = cleanWatch.Elapsed.TotalSeconds;
                cleanWatch.Restart();
                if (!WaitFor(() => !PortAnswers(CdpPort), 30)) return $"127.0.0.1:{CdpPort} still answers";
                Console.WriteLine($"   clean start: the profile release took {released:0.0} s in all, the wait for port {CdpPort} {cleanWatch.Elapsed.TotalSeconds:0.0} s");
                int stray = Windows("Chrome_WidgetWin_1").Count(IsArshuBrowser);
                return stray == 0 ? null : $"{stray} Arshu browser window(s) are still open";
            })) return;
        if (File.Exists(SessionFile(ctx))) File.Delete(SessionFile(ctx));
        var terminalsBefore = TerminalSnapshot();
        Win? term = null;
        Win? firstTerm = null;                 // the terminal the scenario opened first, once the launcher has opened another (a harness named inside a harness): it is never moved, so it may lie over the browser
        // LoadScenarios allows only the targets "term" and "pane". The pane is typed into through the page's window, as a person does, and its text is read from its pseudo console (PaneText)
        Win? Pick(string target) { if (target != "pane") return term; var page = Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser); PaneWindow = page?.Handle ?? IntPtr.Zero; return page; }
        // the page's window opens a moment after session.json is written: a step on the pane waits for it (30 s), as a step on the terminal has its window from the start
        Win? Awaited(string target) { Win? found = null; WaitFor(() => (found = Pick(target)) != null, 30); return found; }
        bool ok = true, approved = false, asked = false;
        // the app's window (exact title first; never one of the Arshu browser's)
        bool OnApp() => appHarness && firstTerm == null;
        // A command that starts a session (a `session` step follows it) runs on as the Launcher; the harness screen a terminal scenario then waits on (a menu, a reply) does not exist for an app:
        // the app is the harness already and the Launcher starts none (skipHarness true). Those steps have no counterpart and are left out, said in the log, never counted as passed.
        bool HarnessScreenStep(ScnStep step)
        {
            int at = scn.Steps.FindIndex(x => ReferenceEquals(x, step));
            for (int k = at - 1; k >= 0 && scn.Steps[k].Do != "type"; k--) if (scn.Steps[k].Do == "session") return true;
            return false;
        }
        Win? AppWin() => Windows("Chrome_WidgetWin_1").Where(w => !IsArshuBrowser(w)).OrderBy(w => w.Title == appName ? 0 : 1).FirstOrDefault(w => w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));
        try
        {
            foreach (var step in scn.Steps)
            {
                if (!ok) break;
                switch (step.Do)
                {
                    case "mark": Mark($"{pre}-{step.Name}"); break;
                    case "waitText" or "quiet" or "pick" or "absent" when OnApp() && HarnessScreenStep(step):
                        Console.WriteLine($"   {tag} step '{step.Do}' left out: it reads the harness's own screen, and the {appLabel} app is the harness (the Launcher starts none)");
                        break;
                    case "terminal" when OnApp():
                        ok = ctx.Check($"{tag} the {appLabel} app opens on a new session", () =>
                        {
                            var wa = WorkArea();
                            foreach (string call in new[] { AppJson("app", appName, "open", url: appUrl, dwell: 0.2), AppJson("app", appName, $"place:{wa.Left},{wa.Top},{wa.Right - wa.Left},{wa.Bottom - wa.Top}", dwell: 0.2), AppJson("app", appName, "newsession", dwell: 0.2) })
                                if (AppDo(call, 60) is { } failed) return failed;
                            if (!WaitFor(() => (term = AppWin()) != null, 15)) return $"no {appName} window";
                            return Shot(ctx, pre + "-1-terminal");
                        });
                        break;
                    case "type" when OnApp() && step.Text == "${harness}": break;   // a terminal starts its harness by typing its name; the app is the harness already
                    case "type" when OnApp():
                    {
                        // The terminal shows a command's output as it is; the app shows the assistant's reply, which paraphrases it. So the assistant is asked to answer in a fixed form
                        // (result=yes or result=no) about the text the next waitText expects; the prompt never holds "result=yes", so the wait cannot match the prompt itself.
                        string cmd = Expand(step.Text, agent);
                        var expect = scn.Steps.Skip(scn.Steps.FindIndex(x => ReferenceEquals(x, step)) + 1).TakeWhile(x => x.Do != "type" && x.Do != "session").FirstOrDefault(x => x.Do == "waitText");
                        if (cmd.Contains("reply with", StringComparison.OrdinalIgnoreCase)) expect = null;   // the scenario says how the assistant is to answer: its text is waited for as it is
                        asked = expect != null;
                        string ask = expect == null ? "" : " Then reply exactly result=<yes or no>: yes only if the output contains " + string.Join(" or ", AppExpected(expect.Text, agent).Split('|').Select(t => $"'{t}'")) + ".";
                        ok = ctx.Check($"{tag} asked the app to run: {cmd}", () => AppDo(AppJson("keys", appName, keys: $"In {ctx.Deploy} run: {cmd}.{ask}" + (step.Enter ? "{Enter}" : "")), 90));
                        break;
                    }
                    case "waitText" when OnApp():
                    {
                        // the wait ends at the assistant's answer, yes or no (a "no" is a real result, not a reason to wait out the time)
                        string want = asked ? "result=yes" : Expand(step.Text, agent);
                        bool answer = asked; asked = false;
                        ok = ctx.Check($"{tag} the {appLabel} app shows '{want}'", () =>
                        {
                            string? missing = AppDo(AppJson("waitapp", appName, text: answer ? "result=yes|result=no" : want, seconds: step.Seconds, dwell: 0), step.Seconds + 15);
                            if (missing == null && answer && AppDo(AppJson("absentapp", appName, text: "result=no", dwell: 0), 10) != null) missing = "the assistant answered result=no: the output does not contain the expected text";
                            return missing == null ? null : $"{missing}; screenshot: {Shot(ctx, pre + "-wait-failed") ?? pre + "-wait-failed.png"}";
                        });
                        break;
                    }
                    case "quiet" when OnApp():
                        ok = ctx.Check($"{tag} the {appLabel} app is quiet for {Math.Max(1, step.Quiet)} s", () => { Thread.Sleep(Math.Max(1, step.Quiet) * 1000); return null; });
                        break;
                    case "waitUp" when OnApp():
                        ok = ctx.Check($"{tag} the {appLabel} app is up", () => WaitFor(() => (term = AppWin()) != null, Math.Max(5, step.Seconds)) ? null : $"no {appName} window");
                        break;
                    case "pick" when OnApp():
                        ok = ctx.Check($"{tag} '{Expand(step.Text, agent)}' is chosen in the {appLabel} app (typed as the answer)", () => AppDo(AppJson("keys", appName, keys: Expand(step.Text, agent) + "{Enter}"), 60));
                        break;
                    case "absent" when OnApp():
                        ok = ctx.Check($"{tag} the {appLabel} app shows none of '{Expand(step.Text, agent)}'", () =>
                        {
                            var shown = Expand(step.Text, agent).Split('|').Where(a => AppDo(AppJson("absentapp", appName, text: a, dwell: 0), 20) != null).ToList();
                            return shown.Count == 0 ? null : $"the app shows '{string.Join("', '", shown)}'";
                        });
                        break;
                    case "settle" when OnApp():
                        // the terminal's text is not read for an app: the browser is watched every second for the time the terminal would have needed to settle
                        ok = ctx.Check($"{tag} the browser stays open while the {appLabel} app settles ({Math.Max(step.Quiet, 3)} s)", () =>
                        {
                            if (!WaitFor(() => Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 30)) return "no Arshu browser window in 30 s";
                            var start = DateTime.UtcNow; var timeline = new StringBuilder();
                            while ((DateTime.UtcNow - start).TotalSeconds < Math.Max(step.Quiet, 3))
                            {
                                if (BrowserPoll(start, timeline) is { } gone) { Console.WriteLine("   browser timeline:" + timeline); return gone; }
                                Thread.Sleep(1000);
                            }
                            Console.WriteLine("   browser timeline:" + timeline);
                            return null;
                        });
                        break;
                    case "terminal":
                        ok = ctx.Check($"{tag} a plain terminal opens in the launcher repository", () =>
                        {
                            if (OperatingSystem.IsLinux()) { if (LinuxDesk.OpenTerminal(ctx.Deploy) is { } notOpened) return notOpened; }
                            else if (OperatingSystem.IsMacOS()) { if (MacDesk.OpenTerminal(ctx.Deploy) is { } notOpenedMac) return notOpenedMac; }
                            else Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true, WorkingDirectory = ctx.Deploy, Arguments = $"-w new -d \"{ctx.Deploy}\" cmd{CdpSetKeep}" })?.Dispose();
                            if (!WaitFor(() => (term = NewTerminals(terminalsBefore).FirstOrDefault()) != null, 30)) return "no new terminal window";
                            return Shot(ctx, pre + "-1-terminal");
                        });
                        break;
                    case "type":
                        ok = Pick(step.Target) is { } typing
                            ? ctx.Check($"{tag} typed: {Expand(step.Text, agent)}", () => TypeInto(typing, Expand(step.Text, agent), step.Ms, step.Enter))
                            : ctx.Check($"{tag} typed into the {step.Target} terminal", () => $"there is no {step.Target} terminal yet");
                        break;
                    case "waitUp":
                        ok = ctx.Check($"{tag} {agent} starts (its own screen is drawn)", () => WaitAgentUp(term!, ReadyText(agent), step.Seconds));
                        break;
                    case "waitNewTerminal":
                        // the terminal the launcher opened for a harness it starts itself: the steps after this one read and place that terminal
                        ok = ctx.Check($"{tag} the launcher opens a terminal of its own", () =>
                        {
                            Win? found = null; var first = term;
                            if (!WaitFor(() => (found = NewTerminals(terminalsBefore).FirstOrDefault(w => w.Handle != first!.Handle)) != null, step.Seconds)) return "no second terminal window";
                            firstTerm = first; term = found; return null;
                        });
                        break;
                    case "waitText":
                        // text may name alternatives ("a|b"): any of them
                        ok = ctx.Check($"{tag} the {step.Target} terminal shows '{Expand(step.Text, agent)}'", () =>
                        {
                            var any = Expand(step.Text, agent).Split('|');
                            string seen = "";
                            // claude asks once per new folder "Yes, I trust this folder / No, exit" (default No): Down, Enter answers yes
                            bool trusted = false;       // pi asks once per folder "Trust project folder?" and codex "Trust this folder?" (default Trust): a person presses Enter
                            // "transcript": the agents whose terminal cannot draw this text at this window size (codex in a five-row window shows only its composer and footer);
                            // or that may put its own summary over it (pi after a doctor run: the marks had left the pane, 2026-12-09);
                            // for them the same text is looked for in what the agent itself said, which is still a measurement of the same fact, not a skipped one. "transcriptText" is looked for there
                            // instead of "text" where the transcript also holds a skill's own words (the doctor skill names "[ok]": only a doctor run prints "[ok] platform").
                            if (step.Transcript.Split(',').Contains(agent))
                            {
                                string wanted = step.TranscriptText.Length > 0 ? Expand(step.TranscriptText, agent) : Expand(step.Text, agent);
                                return WaitFor(() => { seen = AgentSaid(agent, scnStarted); return wanted.Split('|').Any(a => Flat(seen).Contains(Flat(a), StringComparison.OrdinalIgnoreCase)); }, step.Seconds)
                                    ? null : $"none of '{wanted}' in the {agent} transcript within {step.Seconds} s; it said: {(seen.Length > 600 ? seen[^600..] : seen)}";
                            }
                            return WaitFor(() => { seen = TerminalText(Pick(step.Target)?.Handle ?? IntPtr.Zero); if (!trusted && (seen.Contains("Trust project folder?", StringComparison.Ordinal) || seen.Contains("Trust this folder?", StringComparison.Ordinal) || (seen.Contains("Trust parent folder", StringComparison.Ordinal) && seen.Contains("Do not trust", StringComparison.Ordinal)))) trusted = TypeInto(Pick(step.Target)!, "", 0, enter: true) == null; if (!trusted && (seen.Contains("Yes, I trust this folder", StringComparison.Ordinal) || seen.Contains("Yes, I trust this repository", StringComparison.Ordinal))) trusted = PressKeys(Pick(step.Target)!, 0x28, 0x0D) == null; return any.Any(a => Flat(seen).Contains(Flat(a), StringComparison.OrdinalIgnoreCase)); }, step.Seconds)
                                ? null : $"none of '{Expand(step.Text, agent)}' showed within {step.Seconds} s; the whole terminal text is kept in {KeepText(ctx, tag, seen)}; screenshot: {Shot(ctx, pre + "-wait-failed") ?? pre + "-wait-failed.png"}; it ended: {Tail(seen)}; the agent's own words: {AgentTranscript(ctx, agent, pre + "-wait", scnStarted)}";
                        });
                        break;
                    case "absent":
                        // a failure that must not be on screen (any of the texts "a|b")
                        ok = ctx.Check($"{tag} the {step.Target} terminal shows none of '{Expand(step.Text, agent)}'", () =>
                        {
                            if (Awaited(step.Target) is not { } shown) return $"no {step.Target} window in 30 s";
                            string seen = TerminalText(shown.Handle);
                            var found = Expand(step.Text, agent).Split('|').Where(a => Flat(seen).Contains(Flat(a), StringComparison.OrdinalIgnoreCase)).ToList();
                            if (found.Count == 0) return null;
                            var lines = seen.Split('\n').Where(l => found.Any(f => l.Contains(f, StringComparison.OrdinalIgnoreCase))).Select(l => l.Trim()).Take(6);
                            return $"the terminal shows '{string.Join("', '", found)}' in: {string.Join(" / ", lines)}; it ends: {Tail(seen)}";
                        });
                        break;
                    case "quiet":
                        // the text of the terminal has stopped changing for step.Quiet seconds (a reply being written, a spinner, a timer all keep it changing); fails at the limit
                        ok = ctx.Check($"{tag} the {step.Target} terminal is quiet for {step.Quiet} s", () =>
                        {
                            if (Awaited(step.Target) is not { } target) return $"no {step.Target} window in 30 s";
                            string seen = QuietText(TerminalText(target.Handle));
                            var changed = DateTime.UtcNow;
                            var limit = DateTime.UtcNow.AddSeconds(step.Seconds);
                            while (true)
                            {
                                Thread.Sleep(1000);
                                string now = QuietText(TerminalText(target.Handle));
                                if (now != seen) { seen = now; changed = DateTime.UtcNow; }
                                if ((DateTime.UtcNow - changed).TotalSeconds >= step.Quiet) return null;
                                if (DateTime.UtcNow >= limit) return $"the terminal kept changing for {step.Seconds} s; it showed: {Tail(seen)}";
                            }
                        });
                        break;
                    case "settle":
                        // The browser is watched at every second for the whole wait (its window and page must be there) while the terminal text is left to change: the step ends when the text has not
                        // changed for step.Quiet s (at least 3 s of watching), or after step.Seconds s. Reaching the cap passes: the harness's reply is not what the scenario tests, and waiting for
                        // it costs minutes and the agent's tokens; the detail says which of the two ended it. A browser that went away fails at once.
                        string settled = "";
                        ok = ctx.Check($"{tag} the browser stays open while the {step.Target} terminal settles (idle {Math.Max(step.Quiet, 3)} s, at most {step.Seconds} s)", () =>
                        {
                            if (!WaitFor(() => Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 30)) return "no Arshu browser window in 30 s";
                            if (Awaited(step.Target) is not { } target) return $"no {step.Target} window in 30 s";
                            var start = DateTime.UtcNow;
                            var timeline = new StringBuilder();
                            string seen = QuietText(TerminalText(target.Handle));
                            var changed = start;
                            while (true)
                            {
                                string? gone = BrowserPoll(start, timeline);
                                if (gone != null) { Console.WriteLine("   browser timeline:" + timeline); return gone; }
                                string now = QuietText(TerminalText(target.Handle));
                                if (now != seen) { seen = now; changed = DateTime.UtcNow; }
                                double waited = (DateTime.UtcNow - start).TotalSeconds;
                                if ((DateTime.UtcNow - changed).TotalSeconds >= Math.Max(step.Quiet, 3)) { settled = $"the {step.Target} terminal was idle after {waited:0.#} s"; break; }
                                if (waited >= step.Seconds) { settled = $"the {step.Target} terminal was still changing at the {step.Seconds} s cap (the harness was still answering)"; break; }
                                Thread.Sleep(1000);
                            }
                            Console.WriteLine("   browser timeline:" + timeline);
                            return null;
                        }, detail: () => settled);
                        break;
                    case "wait": Thread.Sleep(step.Seconds * 1000); break;
                    case "session":
                        ok = ctx.Check($"{tag} session.json appears", () =>
                        {
                            bool Written()
                            {
                                // the file exists and holds a complete JSON document (the tool truncates and rewrites it: an empty read is a write in progress)
                                if (File.Exists(SessionFile(ctx)))
                                {
                                    try { using var whole = JsonDocument.Parse(ReadShared(SessionFile(ctx))); return true; }
                                    catch (JsonException) { return false; }
                                    catch (IOException) { return false; }
                                }
                                // the agent asked to run the command and the person says yes (once)
                                if (!approved && term != null && TerminalText(term.Handle).Contains("Do you want to proceed", StringComparison.Ordinal)) approved = TypeInto(term, "", 0, enter: true) == null;
                                return false;
                            }
                            // The wait ends early when the file cannot come any more: the harness has ended its turn (AgentFinished: codex) and no process of the tool has run for
                            // 30 s (a `dotnet run` that still builds has no tool process yet, hence the time). codex ends what its command started in the background, and each such
                            // failure waited the whole 180 s (2026-12-09).
                            Stopwatch? nothingRuns = null;
                            bool written = false, gaveUp = false;
                            bool GivenUp()
                            {
                                if (!AgentFinished(agent, scnStarted) || ToolRuns()) { nothingRuns = null; return false; }
                                nothingRuns ??= Stopwatch.StartNew();
                                return gaveUp = nothingRuns.Elapsed.TotalSeconds >= 30;
                            }
                            // a harness that changed into the tool's folder before running it (pi, 2026-12-09) has the session written there: no file comes here, so the wait ends at once and says so
                            string toolFolder = Path.GetDirectoryName(Path.Combine(ScnRepo, Subject.ToolOf().File))!;
                            string elsewhere = Path.Combine(toolFolder, ".arshu", Subject.ToolOf().Folder, "session.json");
                            bool Elsewhere() => !string.Equals(Path.GetFullPath(elsewhere), Path.GetFullPath(SessionFile(ctx)), StringComparison.OrdinalIgnoreCase) && File.Exists(elsewhere) && File.GetLastWriteTime(elsewhere) >= scnStarted;
                            bool strayed = false;
                            WaitFor(() => (written = Written()) || (strayed = Elsewhere()) || GivenUp(), step.Seconds);
                            if (written) return null;
                            if (strayed) return $"no session.json in the folder: {agent} ran the tool from {toolFolder}, so the session is recorded in {elsewhere}; the terminal showed: {Tail(TerminalText(term!.Handle))}";
                            string why = gaveUp ? $"no session.json: {agent} ended its turn and no process of the tool has run for 30 s" : $"no session.json within {step.Seconds} s";
                            return $"{why}; the terminal showed: {Tail(TerminalText(term!.Handle))}";
                        });
                        break;
                    case "host":
                        // runArshuHost on the session.json the Launcher recorded (the host tool: the Launcher AST launches, the host serves capture, layout, restart and quit); it runs in the background of the scenario
                        ok = ctx.Check($"{tag} runArshuHost attaches to the recorded session and prints its ready line", () => StartHost(ctx, step.Seconds));
                        break;
                    case "editor":
                        // ArshuEditorAST --serve on the same session.json (the Editor is the page server only: the Launcher opened the terminal and the browser); it runs in the background of the scenario
                        {
                            string[] evidence = { "" };
                            ok = ctx.Check($"{tag} ArshuEditorAST --serve records its address in the session and serves: the page answers 200, a foreign Host 400, a write from a foreign Origin 403",
                                () => StartEditor(ctx, step.Seconds, text => evidence[0] = text), detail: () => evidence[0]);
                        }
                        break;
                    case "video":
                        // the Host's recording routes (the browser alone: no capture tool is needed to refuse, ffmpeg only to record); step.Text is the target, "browser" when empty
                        {
                            string[] evidence = { "" };
                            string target = step.Text.Length > 0 ? step.Text : "browser";
                            ok = ctx.Check($"{tag} POST /video/stop with nothing recording is refused; POST /video/start?target={target} records and POST /video/stop ends it with a file in the capture folder (or is refused with the host's reason when it offers no video)",
                                () => VideoRoutes(ctx, target, text => evidence[0] = text), detail: () => evidence[0]);
                        }
                        break;
                    case "skipHarness":
                        // an app is the harness already: the launcher starts none, whatever a terminal scenario expects; --newterminal is the one option that starts a harness of its own
                        bool wantSkip = step.Value || (OnApp() && !scn.Steps.Where(x => x.Do == "type").Any(x => x.Text.Contains("--newterminal", StringComparison.Ordinal) || x.Text.Contains("${other}", StringComparison.Ordinal)));
                        ok = ctx.Check($"{tag} the tool {(wantSkip ? "did not start" : "started")} a harness of its own (skipHarness {wantSkip.ToString().ToLowerInvariant()})", () =>
                        {
                            using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
                            bool skip = session.RootElement.GetProperty("skipHarness").GetBoolean();
                            return skip == wantSkip ? null : $"skipHarness is {skip.ToString().ToLowerInvariant()}";
                        });
                        break;
                    case "sessionValue":
                        // a value the tool recorded in session.json (the Launcher Web's harness and skill: its page holds them, there is no terminal window to read)
                        ok = ctx.Check($"{tag} session.json records {step.Name} {Expand(step.Text, agent)}", () =>
                        {
                            using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
                            string have = session.RootElement.TryGetProperty(step.Name, out var value) ? value.ToString() : "(no such value)";
                            return have == Expand(step.Text, agent) ? null : $"{step.Name} is '{have}'";
                        });
                        break;
                    case "port": ok = ctx.Check($"{tag} the DevTools port answers", () => WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer"); break;
                    case "noPort": ok = ctx.Check($"{tag} no DevTools port answers (nothing was opened)", () => PortAnswers(CdpPort) ? $"{CdpPort} answers: a browser was opened" : null); break;
                    case "placed" when step.Target == "pane":
                        // the Launcher Web: the two panes of its page, as the page itself was served (the position and the two shares of the split)
                        ok = ctx.Check($"{tag} the page holds the terminal pane and the browser pane {(step.Position.Length > 0 ? step.Position : "left:right")} {(step.Ratio.Length > 0 ? step.Ratio : "1:2")}", () =>
                            PagePanes(ctx, step.Position.Length > 0 ? step.Position : "left:right", step.Ratio.Length > 0 ? step.Ratio : "1:2"));
                        break;
                    case "placed":
                        ok = ctx.Check($"{tag} the {(OnApp() ? appLabel + " app" : "terminal")} and the browser are placed {(step.Position.Length > 0 ? step.Position : "left:right")}{(OnApp() ? " 1:1" : step.Ratio.Length > 0 ? " " + step.Ratio : "")}", () =>
                        {
                            var work = WorkArea();
                            const int Slack = 24;
                            string seen = "";
                            var target = Pick(step.Target)!;
                            string position = step.Position.Length > 0 ? step.Position : "left:right";
                            var parts = (OnApp() ? "1:1" : step.Ratio.Length > 0 ? step.Ratio : "1:2").Split(':').Select(double.Parse).ToArray();   // an app and the browser share the work area 1:1 (the Launcher keeps --position, not --ratio)
                            double fraction = parts[0] / (parts[0] + parts[1]);                       // the terminal's share of the work area
                            int wd = work.Right - work.Left, ht = work.Bottom - work.Top;
                            // the terminal's and the browser's rectangle for the position (terminal first, as --position names them)
                            (int L, int T, int R, int B) term, browserRect;
                            switch (position)
                            {
                                case "left:right": term = (work.Left, work.Top, work.Left + (int)(wd * fraction), work.Bottom); browserRect = (term.R, work.Top, work.Right, work.Bottom); break;
                                case "right:left": term = (work.Right - (int)(wd * fraction), work.Top, work.Right, work.Bottom); browserRect = (work.Left, work.Top, term.L, work.Bottom); break;
                                case "top:bottom": term = (work.Left, work.Top, work.Right, work.Top + (int)(ht * fraction)); browserRect = (work.Left, term.B, work.Right, work.Bottom); break;
                                case "bottom:top": term = (work.Left, work.Bottom - (int)(ht * fraction), work.Right, work.Bottom); browserRect = (work.Left, work.Top, work.Right, term.T); break;
                                default: return $"unknown position '{position}'";
                            }
                            // the Codex app does not shrink below 900 px high (seen: asked 764, got 900): it keeps the edge the Launcher anchors and grows past the share it was given
                            if (OnApp() && agent == "codexapp" && term.B - term.T < 900) term.B = term.T + 900;
                            bool Near((int L, int T, int R, int B) want, int l, int t, int r, int b) =>
                                Math.Abs(l - want.L) <= Slack && Math.Abs(t - want.T) <= Slack && Math.Abs(r - want.R) <= Slack && Math.Abs(b - want.B) <= Slack;
                            bool Placed()
                            {
                                var chrome = Windows("Chrome_WidgetWin_1").Where(IsArshuBrowser).ToList();
                                var mine = Windows(OnApp() ? "Chrome_WidgetWin_1" : "CASCADIA_HOSTING_WINDOW_CLASS").FirstOrDefault(w => w.Handle == target.Handle);
                                seen = $"work {work.Left},{work.Top},{work.Right},{work.Bottom}; want terminal {term.L},{term.T},{term.R},{term.B} and browser {browserRect.L},{browserRect.T},{browserRect.R},{browserRect.B}; chrome " +
                                       string.Join("; ", chrome.Select(w => $"{w.Left},{w.Top},{w.Right},{w.Bottom}")) + "; the terminal " + (mine == null ? "gone" : $"{mine.Left},{mine.Top},{mine.Right},{mine.Bottom}");
                                return mine != null && Near(term, mine.Left, mine.Top, mine.Right, mine.Bottom) && chrome.Any(w => Near(browserRect, w.Left, w.Top, w.Right, w.Bottom));
                            }
                            if (WaitFor(Placed, 45)) return null;
                            // diagnostic only (the check is unchanged): what the launcher printed in the terminal it failed to place
                            return "not placed: " + seen + "; the terminal text is kept in " + KeepText(ctx, tag + "-placed", TerminalText(target.Handle));
                        });
                        break;
                    case "pick":
                        ok = ctx.Check($"{tag} '{Expand(step.Text, agent)}' is chosen in the menu", () => Pick(step.Target) is not { } menuWindow ? $"there is no {step.Target} window"
                            : PickMenu(menuWindow, agent, Expand(step.Text, agent)));
                        break;
                    case "page":
                        ok = ctx.Check($"{tag} the shared browser shows a page of {step.Text}", () =>
                        {
                            string urls = "";
                            return WaitFor(() => (urls = string.Join(" ", PageUrls())).Contains(step.Text, StringComparison.OrdinalIgnoreCase), step.Seconds) ? null : $"no page of {step.Text} within {step.Seconds} s; the pages: {urls}{(PageError.Length > 0 ? "; the last read failed: " + PageError : "")}; the terminal shows: {Tail(TerminalText(term!.Handle))}";
                        }, detail: () => string.Join(" ", PageUrls()));
                        break;
                    case "pageEval":
                        // wait until the page's own JavaScript says true (an expression that clicks something and returns true is a step that does it); name = what it checks
                        ok = ctx.Check($"{tag} the page: {step.Name}", () =>
                        {
                            string last = "";
                            PageError = "";      // only a read failure of this check is reported, not one left by an earlier step
                            if (WaitFor(() => { var (done, value) = CdpEval(step.Text); last = value; return done && Truthy(value); }, step.Seconds)) return null;
                            string diag = "";
                            if (step.Diag.Length > 0) { var (dd, dv) = CdpEval(step.Diag); diag = dd ? "; page state: " + Tail(dv) : "; the diagnostic could not be read: " + PageError; }
                            return $"not within {step.Seconds} s (last answer '{Tail(last)}'){diag}{(PageError.Length > 0 ? "; the last read failed: " + PageError : "")}{(term != null ? "; the terminal shows: " + Tail(TerminalText(term.Handle)) : "")}";
                        });
                        break;
                    case "pageUse":
                        // the page steps that follow talk to the tab whose URL contains the text ("=" and a whole URL: that tab only; empty: the first tab); the tab must exist (it may take a moment to open)
                        PageFilter = Expand(step.Text, agent);
                        ok = ctx.Check($"{tag} the page steps use the tab {(PageFilter.Length == 0 ? "first" : PageFilter)}", () =>
                            WaitFor(() => CdpEval("1").Ok, step.Seconds) ? null : $"no such tab within {step.Seconds} s: {PageError}");
                        break;
                    case "pageClose":
                        ok = ctx.Check($"{tag} the tab {(PageFilter.Length == 0 ? "first" : PageFilter)} was closed", () =>
                        {
                            string name = PageFilter;
                            if (!CdpCall("Page.close", "{}").Ok) return $"the tab could not be closed: {PageError}";
                            PageFilter = "";
                            return WaitFor(() => name.Length == 0 || !PageUrls().Any(u => name[0] == '=' ? u == name.Substring(1) : u.Contains(name, StringComparison.Ordinal)), 10) ? null : $"the tab '{name}' is still open after 10 s";
                        });
                        break;
                    case "pageGoto":
                        ok = ctx.Check($"{tag} the page goes to {step.Text}", () => CdpCall("Page.navigate", "{\"url\":\"" + JsonEncodedText.Encode(step.Text) + "\"}").Ok ? null : $"the page could not be told to navigate: {PageError}");
                        break;
                    case "pageScroll":
                        // moves in small steps, never in one jump (step.Y pixels over step.Seconds seconds)
                        ok = ctx.Check($"{tag} the page scrolls {step.Y} px over {step.Seconds} s", () =>
                        {
                            int n = Math.Max(1, step.Seconds * 4);
                            for (int i = 0; i < n; i++) { if (!CdpEval($"window.scrollBy(0,{step.Y / (double)n});true", 40).Ok) return $"the page could not be scrolled: {PageError}"; Thread.Sleep(250); }
                            return null;
                        });
                        break;
                    case "form":
                        // the question form the assistant writes (different at every launch): for each question the option containing one of the texts "a|b" is chosen, else the default is kept; the review is submitted
                        ok = ctx.Check($"{tag} the question form is answered ({Expand(step.Text, agent)})", () =>
                        {
                            // claude draws its menu a moment after the terminal went quiet: wait for it (seconds, 30 by default); codex and pi print the question, the answer is typed
                            if (agent == "claude") WaitFor(() => { string screen = TerminalText(term!.Handle); return screen.Contains("Enter to select", StringComparison.OrdinalIgnoreCase) || screen.Contains("Ready to submit", StringComparison.OrdinalIgnoreCase); }, step.Seconds);
                            return AnswerForm(term!, agent, Expand(step.Text, agent).Split('|'));
                        });
                        break;
                    case "pageText":
                        ok = ctx.Check($"{tag} the shared browser's page says '{Expand(step.Text, agent)}'", () =>
                        {
                            string seen = "";
                            return WaitFor(() => (seen = PageText()).Contains(Expand(step.Text, agent), StringComparison.OrdinalIgnoreCase), step.Seconds) ? null : $"not within {step.Seconds} s; the page says: {Tail(seen)}{(PageError.Length > 0 ? "; the last read failed: " + PageError : "")}";
                        });
                        break;
                    case "stays": ok = ctx.Check($"{tag} the browser stays open and shows its page (3 s)", () => WaitFor(() => Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 30) ? BrowserStays(3) : "no Arshu browser window in 30 s"); break;
                    case "drawn":
                        // a window that exists may not have painted yet (a still-white page failed W4 once): the browser is measured again until it is drawn, for DrawnSeconds, and the last reason is reported
                        ok = ctx.Check($"{tag} the browser's page is drawn (not blank)", () => Settled(() =>
                            Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser) is { } b ? Rendered(ctx, b, 130, "the browser", UncoverBrowser(firstTerm)) : "no Arshu browser window", DrawnSeconds))
                          && (step.Text == "browser" || (Subject.ToolOf().Web
                            // the web tool's harness terminal is the page's pane (the plain terminal only ran the tool, and the page window opens over it): drawn when its screen holds text
                            ? ctx.Check($"{tag} the harness terminal (the page's pane) is drawn (not blank)", () => Pick("pane") is null ? "no page window" : TerminalText(PaneWindow).Trim().Length > 0 && !TerminalText(PaneWindow).StartsWith("(", StringComparison.Ordinal) ? null : $"the pane's screen is blank: {TerminalText(PaneWindow)}")
                            : ctx.Check($"{tag} the harness terminal is drawn (not blank)", () =>
                            Windows(OnApp() ? "Chrome_WidgetWin_1" : "CASCADIA_HOSTING_WINDOW_CLASS").FirstOrDefault(w => w.Handle == term!.Handle) is { } t ? Rendered(ctx, t, 60, OnApp() ? "the app" : "the terminal") : "the terminal is gone")));   // Text "browser": only the page
                        break;
                    case "http":
                        // a request to the tool's capture endpoint (url and token from session.json): "GET /status"; the reply says 'expect' (any of "a|b", whitespace ignored), the call itself must be answered
                        ok = ctx.Check($"{tag} {step.Text} answers with {(step.Expect.Length > 0 ? step.Expect : "a reply")}", () =>
                        {
                            var parts = step.Text.Split(' ', 2);
                            using var doc = Call(ctx, new HttpMethod(parts[0]), parts[1], out string error);
                            if (doc == null) return error;
                            string reply = Regex.Replace(doc.RootElement.ToString(), @"\s+", "");
                            return step.Expect.Length == 0 || step.Expect.Split('|').Any(e => reply.Contains(Regex.Replace(Expand(e, agent), @"\s+", ""), StringComparison.OrdinalIgnoreCase)) ? null : $"the reply was {Tail(reply)}";
                        });
                        break;
                    case "capture" when step.Text.StartsWith("window:", StringComparison.Ordinal):
                        // step.Text "window:terminal" or "window:browser": that window of the session by itself (the host grabs it by its handle), also while the other one covers it
                        {
                            string[] evidence = { "" };
                            string which = step.Text["window:".Length..];
                            ok = ctx.Check($"{tag} POST /screenshot?window={which} writes a png of that window by itself, and the same picture while the session's other window covers it",
                                () => WindowShot(ctx, which, term, text => evidence[0] = text), detail: () => evidence[0]);
                        }
                        break;
                    case "capture":
                        // step.Text: "browser" (the page through the DevTools protocol, works anywhere) or "session" (the terminal and the browser together: Windows refuses
                        // desktop duplication to a Remote Desktop session, so there the step says UNMEASURED instead of failing on the machine)
                        bool rdpRefused = false;
                        ok = ctx.Check($"{tag} POST /screenshot?target={step.Text} writes a png file in the capture folder", () =>
                        {
                            string? folder = Str(ctx, "folder");
                            if (folder == null) return "no capture folder in /status";
                            int before = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.png").Length : 0;
                            string target = Subject.ToolOf().Web ? "browser" : step.Text;
                            if (Post(ctx, "/screenshot?target=" + target, out _) is string refused)
                            {
                                if (target == "session" && OperatingSystem.IsWindows() && GetSystemMetrics(0x1000) != 0 && refused.Contains("Failed duplicating output")) { rdpRefused = true; return null; }
                                return refused;
                            }
                            int after = Directory.GetFiles(folder, "*.png").Length;
                            return after == before + 1 ? null : $"png files {before} -> {after}";
                        }, detail: () => rdpRefused ? "UNMEASURED: this is a Remote Desktop session and Windows refuses desktop duplication to it; the tool said so (Failed duplicating output)" : "");
                        break;
                    case "webPage":
                        // the web tool's page is behind the session's token: refused without it, the token's address sets the cookie
                        ok = ctx.Check($"{tag} the page is behind the session's token: refused without it (403), the token's address answers 303", () =>
                        {
                            using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
                            if (!session.RootElement.TryGetProperty("web", out var webAddress)) return "no web address in session.json";
                            string address = webAddress.GetString()!;
                            using var plain = Http.Send(new HttpRequestMessage(HttpMethod.Get, address));
                            if ((int)plain.StatusCode != 403) return $"GET without the token answered {(int)plain.StatusCode}, not 403";
                            string token = PageToken(ctx);
                            using var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
                            using var offered = noRedirect.Send(new HttpRequestMessage(HttpMethod.Get, address.TrimEnd('/') + "/?token=" + token));
                            return (int)offered.StatusCode == 303 ? null : $"GET with the token answered {(int)offered.StatusCode}";
                        });
                        break;
                    case "groupLedger":
                        // --group named inside a running harness (AST tools): the launch ledger of the workspace holds an Attach line of that group, and the cost reader's --groups lists the group
                        ok = ctx.Check($"{tag} --group {step.Text} is kept: an Attach line in the launch ledger and ArshuCostAST --groups lists it", () =>
                        {
                            string ledger = Path.Combine(ctx.Deploy, ".arshu-cost", "launches.jsonl");
                            if (!File.Exists(ledger)) return $"no launch ledger at {ledger}";
                            bool attached = File.ReadAllLines(ledger).Any(line =>
                            {
                                try { using var entry = JsonDocument.Parse(line); return Str(entry.RootElement, "kind") == "Attach" && Str(entry.RootElement, "group") == step.Text; }
                                catch (JsonException) { return false; }
                            });
                            if (!attached) return $"no Attach line of group '{step.Text}' in {ledger}";
                            string stagedCost = Path.Combine(ctx.Deploy, StagedBinary("ArshuCost", "ArshuCostAST").Replace('/', Path.DirectorySeparatorChar));
                            var (code, output) = File.Exists(stagedCost) ? Run(Start(stagedCost, ctx.Deploy, "--groups"), step.Seconds) : Run(Start("dotnet", ctx.Deploy, "run", "ArshuCostAST.cs", "--", "--groups"), step.Seconds);
                            if (code != 0) return $"ArshuCostAST --groups exited {code}: {Tail(output)}";
                            return output.Contains(step.Text, StringComparison.Ordinal) ? null : $"--groups does not list '{step.Text}': {Tail(output)}";
                        });
                        break;
                    case "keepToken":
                        // --keep-token: the token lives in web.token beside session.json (32 hex digits); that it is the page's own token is what webPage measures
                        ok = ctx.Check($"{tag} --keep-token keeps a 32-hex-digit token in web.token beside session.json", () =>
                        {
                            string tokenFile = Path.Combine(Path.GetDirectoryName(SessionFile(ctx))!, "web.token");
                            if (!File.Exists(tokenFile)) return "no web.token beside session.json";
                            return Regex.IsMatch(File.ReadAllText(tokenFile).Trim(), "^[0-9a-f]{32}$") ? null : "web.token does not hold 32 hex digits";
                        });
                        break;
                    case "restart":
                        ok = ctx.Check($"{tag} POST /restart opens a new browser: new pid, the old one gone, the port answers again", () =>
                        {
                            int oldPid = BrowserOfSession(ctx)?.Pid ?? 0;
                            if (oldPid == 0) return "no browserPid in session.json";
                            if (Post(ctx, "/restart", out string said) is string refused) return refused;
                            if (!WaitFor(() => (BrowserOfSession(ctx)?.Pid ?? 0) is int now && now != 0 && now != oldPid, step.Seconds)) return $"browserPid is still {oldPid} {step.Seconds} s after /restart (reply: {said})";
                            if (!WaitFor(() => !ProcessAlive(oldPid), 20)) return $"the old browser {oldPid} still runs 20 s after /restart";
                            return WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer after /restart";
                        });
                        break;
                    case "quit":
                        ok = ctx.Check($"{tag} POST /quit ends the session: port freed, session.json removed, browser window closed", () =>
                        {
                            if (Post(ctx, "/quit", out string said) is string refused) return refused;
                            if (!WaitFor(() => !PortAnswers(CdpPort), 60)) return $"{CdpPort} still answers 60 s after /quit (reply: " + said + ")";
                            if (!WaitFor(() => !File.Exists(SessionFile(ctx)), 30)) return "session.json is still there 30 s after /quit";
                            return WaitFor(() => !Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 20) ? null : "an Arshu browser window is still open 20 s after /quit";
                        });
                        break;
                    case "noPanel":
                        ok = ctx.Check($"{tag} the tool started no panel (no Arshu panel window for {step.Seconds} s)", () =>
                            WaitFor(() => WindowsTitled("Arshu panel").Count > 0, step.Seconds) ? "an Arshu panel window appeared although nobody started a panel" : null);
                        break;
                    case "panelStart":
                        ok = ctx.Check($"{tag} the panel is started as a user starts it, and its window is up in the corner", () =>
                        {
                            var (code, output) = Panel(ctx, 240);
                            if (code != 0 || !output.Contains("running in the background")) return $"exit {code}: {output.Trim()}";
                            return PanelWindowSeen();
                        });
                        break;
                    case "panelQuit":
                        ok = ctx.Check($"{tag} click Quit: only the panel ends", () =>
                        {
                            if (ClickRow(ctx, "Quit") is string refused) return refused;
                            if (!WaitFor(() => WindowsTitled("Arshu panel").Count == 0, 20)) return "the Arshu panel window is still there 20 s after the click on Quit";
                            string pidFile = Path.Combine(ctx.Deploy, ".arshu", "panel", "panel.pid");
                            if (!int.TryParse(ReadShared(pidFile).Trim(), out int panelPid)) return "panel.pid holds no pid";
                            if (!WaitFor(() => !ProcessAlive(panelPid), 20)) return $"the panel process {panelPid} still runs 20 s after Quit";
                            return PortAnswers(CdpPort) && File.Exists(SessionFile(ctx)) ? null : "the session ended with the panel";
                        });
                        break;
                    case "costPadding":
                        // the cost bar text's right padding: "14" (nothing in the corner) or ">=50" (it keeps clear of the panel)
                        ok = ctx.Check($"{tag} the cost bar text's right padding is {step.Text} px", () =>
                        {
                            int px = -1;
                            bool atLeast = step.Text.StartsWith(">=");
                            int want = int.Parse(step.Text.TrimStart('>', '='));
                            return WaitFor(() => (px = CostBarPadding(ctx)) is var p && (atLeast ? p >= want : p == want), step.Seconds) ? null : $"the padding is {px} px {step.Seconds} s later";
                        });
                        break;
                    case "screenshot": ok = ctx.Check($"{tag} screenshot of the result", () => Shot(ctx, pre), detail: () => "the terminal ends: " + Tail(TerminalText(term!.Handle))); break;
                }
            }
            if (ok) ScenarioRuns.Add((agent, scn));
        }
        finally
        {
            // The cleanup never stops half way: ending the session can fail, and the terminals the test opened are closed all the same.
            try
            {
                string? endFailed = null;
                try
                {
                    if (File.Exists(SessionFile(ctx))) endFailed = EndSession(ctx, Subject.ToolOf());
                    // no session file in the folder and the port answers: the harness started the tool from another folder (pi changed into the tool's, 2026-12-09), so the
                    // browser is the scenario's all the same and is asked to close; before, the step below waited its whole 60 s for a browser nobody had ended
                    else if (PortAnswers(CdpPort)) Console.WriteLine($"   session end: no session.json in the folder, the browser on port {CdpPort} was asked to close{(CloseBrowser() is { Length: > 0 } refused ? " (" + refused + ")" : "")}");
                }
                catch (Exception e) { endFailed = $"ending the session threw {e.GetType().Name}: {e.Message}"; }
                finally { StopHost(); StopEditor(); }   // the host and the editor of a scenario that started one (the steps host and editor) end with the scenario, whatever it did
                ctx.Check($"{tag} the session ends: port freed, browser window closed", () =>
                {
                    if (endFailed != null) return endFailed;
                    if (!WaitFor(() => !PortAnswers(CdpPort), 60)) return $"127.0.0.1:{CdpPort} still answers 60 s after the browser was killed";
                    return WaitFor(() => !Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 20) ? null : "an Arshu browser window is still open 20 s after the end";
                });
            }
            finally
            {
                if (appHarness && AppDo(AppJson("app", appName, "deletesession", dwell: 0.2), 20) is { } notDeleted) Console.WriteLine($"   the {appLabel} session was not deleted: {notDeleted}");
                if (Subject != LauncherSubject) { StopPanel(ctx); CostBar(ctx, "stop"); }   // the panel and the bar's daemon of this folder belong to the scenario
                foreach (var w in NewTerminals(terminalsBefore)) PostMessage(w.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE: a harness goes with its window
                ctx.Check($"{tag} the terminals the test opened are closed", () =>
                    WaitFor(() => NewTerminals(terminalsBefore).Count == 0, 15) ? null
                        : $"still open 15 s after the close request: {string.Join(" | ", NewTerminals(terminalsBefore).Select(w => w.Title))}; screenshot {Shot(ctx, pre + "-close-stuck") ?? pre + "-close-stuck.png"}");
            }
        }
    }

    /// <summary>The Launcher Web's page as it is served to its own window (the token's address sets the cookie and leads to the page): its main element names the position of the two panes
    /// and the two shares of the split. Null when they are the position and ratio asked for, else what the page holds.</summary>
    static string? PagePanes(Ctx ctx, string position, string ratio)
    {
        using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
        if (!session.RootElement.TryGetProperty("web", out var webAddress)) return "no web address in session.json";
        using var client = new HttpClient(new HttpClientHandler { CookieContainer = new System.Net.CookieContainer(), AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(30) };
        using var answer = client.Send(new HttpRequestMessage(HttpMethod.Get, webAddress.GetString()!.TrimEnd('/') + "/?token=" + PageToken(ctx)));
        if ((int)answer.StatusCode != 200) return $"the page answered {(int)answer.StatusCode}";
        return PanesProblem(answer.Content.ReadAsStringAsync().GetAwaiter().GetResult(), position, ratio);
    }

    /// <summary>The panes a served page declares against the position and ratio asked for: null when they agree. Pure.</summary>
    internal static string? PanesProblem(string html, string position, string ratio)
    {
        var main = Regex.Match(html, "<main[^>]*>");
        if (!main.Success) return "the page has no main element";
        string Attr(string name) => Regex.Match(main.Value, name + "=\"([^\"]*)\"") is { Success: true } m ? m.Groups[1].Value : "";
        string have = Attr("data-position"), share = Attr("data-terminal") + ":" + Attr("data-browser");
        return have == position && share == ratio ? null : $"the page holds its panes {have} {share}, not {position} {ratio}";
    }

    /// <summary>Presses keys (virtual-key codes) in the terminal after bringing it to the front; null when pressed, else why not.</summary>
    static string? PressKeys(Win window, params byte[] keys)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.Keys((long)window.Handle, keys);
        if (OperatingSystem.IsMacOS()) return MacDesk.Keys((long)window.Handle, keys);
        if (FocusTerminal(window) is { } failed) return failed;
        foreach (byte k in keys) { keybd_event(k, 0, 0, UIntPtr.Zero); keybd_event(k, 0, 2, UIntPtr.Zero); Thread.Sleep(250); }
        return null;
    }

    /// <summary>Presses one key (a virtual-key code) with Shift held, in the terminal after bringing it to the front; null when pressed, else why not.</summary>
    static string? PressShifted(Win window, byte key)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.ShiftKey((long)window.Handle, key);
        if (OperatingSystem.IsMacOS()) return MacDesk.ShiftKey((long)window.Handle, key);
        if (FocusTerminal(window) is { } failed) return failed;
        keybd_event(0x10, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 0, UIntPtr.Zero); keybd_event(key, 0, 2, UIntPtr.Zero);
        keybd_event(0x10, 0, 2, UIntPtr.Zero);
        Thread.Sleep(250);
        return null;
    }

    /// <summary>Whether codex holds questions of its question tool, folded under the composer ("? 3 questions", "shift+← to answer"; codex 0.174 and 0.177): text typed then
    /// goes to the composer and is only queued ("Queued follow-up inputs"), never taken as the answer. Pure.</summary>
    internal static bool CodexQuestionPending(string screen) =>
        Regex.IsMatch(screen, @"\? \d+ questions?\b") && screen.Contains("to answer", StringComparison.Ordinal);

    /// <summary>Whether codex's question form is open (Shift+Left moved the focus from the composer into it): it names the question ("1 of 3") above its options and its
    /// footer reads "enter submit   ctrl+] skip   shift+→ main prompt" (codex 0.177.1, owner's run 20261212151325-d96002). Pure.</summary>
    internal static bool CodexFormOpen(string screen) =>
        Regex.IsMatch(screen, @"(?m)^\s*\d+ of \d+\s*$") && Regex.IsMatch(screen, @"enter submit\b.*main prompt", RegexOptions.IgnoreCase);

    /// <summary>
    /// The terminal text a quiet or settle step compares. While codex waits for the answer to its question ("? 1 question", "shift+← to answer"; codex 0.174) its turn timer, the
    /// question's age and the "Action Required" mark keep ticking although the screen is finished, so they are left out then, and only then: without a pending question a ticking
    /// "Working" line is the harness working.
    /// </summary>
    internal static string QuietText(string screen)
    {
        if (!CodexQuestionPending(screen)) return screen;
        screen = Regex.Replace(screen, @"[^\r\n]*Working \([^\r\n]*esc to interrupt\)", "Working");
        screen = Regex.Replace(screen, @"(\? \d+ questions?)[ \t]*[·•][ \t]*(?:\d+h )?(?:\d+m )?\d+s", "$1");
        return Regex.Replace(screen, @"\[ [!.] \] Action Required", "Action Required");
    }

    /// <summary>
    /// Chooses an entry of the assistant's menu as a person does, by the entry's NAME (never by position). claude draws either a single-choice menu (the cursor is moved to the
    /// entry and Enter pressed) or checkboxes ("[ ] 1. ...": the entry is ticked with Space, then the question is submitted through its Submit entry, and a review screen
    /// "Ready to submit your answers?" is answered with Submit); the screen is read again after every key group. codex and pi print a list and wait for typed input: the
    /// entry's name is typed and sent. Null when done, else why not.
    /// </summary>
    static string? PickMenu(Win window, string agent, string entry, bool form = false)
    {
        if (agent != "claude" && !form) return TypeInto(window, entry, 40, enter: true);
        // the skill lets claude list the choices as text ("with your question tool if you have one, else as a numbered list"): no menu is drawn, so the entry is typed as for codex and pi
        if (!form && !TerminalText(window.Handle).Contains("Enter to select", StringComparison.OrdinalIgnoreCase) && TerminalText(window.Handle).Contains(entry, StringComparison.OrdinalIgnoreCase)) return TypeInto(window, entry, 40, enter: true);
        var option = new Regex(@"^\s*(?<cur>[❯>›»]\s*)?(?:\[(?<box>[ xX✓☒☐])\]\s*)?(?<n>\d+)\.\s");
        for (int round = 0; round < 6; round++)
        {
            string screen = TerminalText(window.Handle);
            var lines = screen.Replace("\r", "").Split('\n').ToList();
            while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);   // the empty rows of a tall terminal must not push the menu out of the 30-line window
            int footer = lines.FindLastIndex(l => l.Contains("Enter to select", StringComparison.OrdinalIgnoreCase));
            if (footer < 0) footer = lines.Count;            // the review screen has options but no footer line
            var options = new List<(bool Cursor, bool Box, bool Ticked, string Line)>();
            for (int i = Math.Max(0, footer - 30); i < footer; i++)
                if (option.Match(lines[i]) is { Success: true } m)
                    options.Add((m.Groups["cur"].Success, m.Groups["box"].Success, m.Groups["box"].Success && m.Groups["box"].Value.Trim().Length > 0, lines[i]));
            if (options.Count == 0) return round == 0 ? "the menu is not on screen (no numbered option lines); the terminal showed: " + Tail(screen) : null;     // after a pick the menu is gone: done
            int cursor = options.FindIndex(o => o.Cursor);
            if (cursor < 0) return $"the menu shows no cursor on any option: {string.Join(" | ", options.Select(o => o.Line.Trim()))}";
            bool checkboxes = options.Any(o => o.Box), review = screen.Contains("Ready to submit", StringComparison.OrdinalIgnoreCase) || screen.Contains("Submit answers", StringComparison.OrdinalIgnoreCase);
            string? Go(int to, bool press)
            {
                var keys = new List<byte>();
                for (int k = 0; k < Math.Abs(to - cursor); k++) keys.Add(to > cursor ? (byte)0x28 : (byte)0x26);   // Down / Up
                keys.Add(press ? (byte)0x0D : (byte)0x20);                                                          // Enter / Space
                return PressKeys(window, keys.ToArray());
            }
            int Find(string text) => options.FindIndex(o => o.Line.Contains(text, StringComparison.OrdinalIgnoreCase));
            if (review) { int submit = Find("Submit"); return submit < 0 ? $"the review screen has no Submit option: {string.Join(" | ", options.Select(o => o.Line.Trim()))}" : Go(submit, true); }
            int target = Find(entry);
            if (!checkboxes)
                return target < 0 ? $"no option contains '{entry}'; the options are: {string.Join(" | ", options.Select(o => o.Line.Trim()))}" : Go(target, true);
            // checkboxes: tick the entry, then submit
            if (target >= 0 && !options[target].Ticked) { if (Go(target, false) is { } failed) return failed; Thread.Sleep(600); continue; }
            int send = Find("Submit"); if (send < 0) send = Find("Next");
            if (target < 0 && send < 0) return $"no option contains '{entry}'; the options are: {string.Join(" | ", options.Select(o => o.Line.Trim()))}";
            if (Go(send >= 0 ? send : cursor, true) is { } stuck) return stuck;
            Thread.Sleep(800);
        }
        return $"the menu did not accept '{entry}' after 6 rounds: {Tail(TerminalText(window.Handle))}";
    }

    /// <summary>Why the last read of the shared browser's pages failed (empty when it did not): the failure messages of the page steps carry it.</summary>
    static string PageError = "";

    /// <summary>The URLs of the pages of the shared browser (its DevTools port 9222).</summary>
    static List<string> PageUrls()
    {
        try
        {
            using var doc = JsonDocument.Parse(Http.GetStringAsync($"http://127.0.0.1:{CdpPort}/json/list").GetAwaiter().GetResult());
            return doc.RootElement.EnumerateArray().Where(e => Str(e, "type") == "page").Select(e => Str(e, "url")).ToList();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { PageError = $"{e.GetType().Name}: {e.Message}"; return new List<string>(); }
    }

    /// <summary>The tab the page steps talk to: empty (the first tab), a part of its URL, or "=" and its whole URL. Set by the pageUse step, reset by pageClose and at the start of a scenario.</summary>
    static string PageFilter = "";

    /// <summary>The socket of the tab the page steps use. With a filter, a tab that does not match is an error (null): another tab is never used instead.</summary>
    static string? ChoosePage(IReadOnlyList<(string Url, string Socket)> pages, string filter)
    {
        if (filter.Length == 0) return pages.Select(p => p.Socket).FirstOrDefault();
        var match = filter[0] == '=' ? pages.Where(p => p.Url == filter.Substring(1)) : pages.Where(p => p.Url.Contains(filter, StringComparison.Ordinal));
        return match.Select(p => p.Socket).FirstOrDefault();
    }

    /// <summary>Evaluates a JavaScript expression in the chosen tab (the first one unless pageUse chose another) of the shared browser over its DevTools port; Ok false when it could not be done (PageError says why).</summary>
    static (bool Ok, string Value) CdpEval(string expression, int timeoutSeconds = 10) => CdpCall("Runtime.evaluate", "{\"expression\":\"" + JsonEncodedText.Encode(expression) + "\",\"returnByValue\":true,\"awaitPromise\":true}", timeoutSeconds);      // awaitPromise: an async expression (a bridge call) is waited for, a plain value is unchanged

    /// <summary>One DevTools command of the first page of the shared browser (Runtime.evaluate answers with the value; any other command with an empty value).</summary>
    static (bool Ok, string Value) CdpCall(string method, string parameters, int timeoutSeconds = 10)
    {
        try
        {
            using var doc = JsonDocument.Parse(Http.GetStringAsync($"http://127.0.0.1:{CdpPort}/json/list").GetAwaiter().GetResult());
            var pages = doc.RootElement.EnumerateArray().Where(e => Str(e, "type") == "page").Select(e => (Url: Str(e, "url"), Socket: Str(e, "webSocketDebuggerUrl"))).ToList();
            string? socket = ChoosePage(pages, PageFilter);
            if (string.IsNullOrEmpty(socket)) { PageError = PageFilter.Length == 0 ? "the shared browser has no page" : $"no tab of the shared browser matches '{PageFilter}' (tabs: {string.Join(", ", pages.Select(p => p.Url))})"; return (false, ""); }
            using var ws = new ClientWebSocket();
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            ws.ConnectAsync(new Uri(socket), cts.Token).GetAwaiter().GetResult();
            var request = Encoding.UTF8.GetBytes("{\"id\":1,\"method\":\"" + method + "\",\"params\":" + parameters + "}");
            ws.SendAsync(request, WebSocketMessageType.Text, true, cts.Token).GetAwaiter().GetResult();
            var buffer = new byte[1 << 16];
            while (true)
            {
                var message = new MemoryStream();
                WebSocketReceiveResult result;
                do { result = ws.ReceiveAsync(buffer, cts.Token).GetAwaiter().GetResult(); message.Write(buffer, 0, result.Count); } while (!result.EndOfMessage);
                using var answer = JsonDocument.Parse(message.ToArray());
                if (answer.RootElement.TryGetProperty("id", out var id) && id.GetInt32() == 1)
                {
                    if (answer.RootElement.TryGetProperty("error", out var cdpError)) { PageError = $"{method} failed: {cdpError.GetProperty("message").GetString()}"; return (false, ""); }
                    var inner = answer.RootElement.GetProperty("result");
                    if (method != "Runtime.evaluate") return (true, "");
                    if (inner.TryGetProperty("exceptionDetails", out var ex)) { PageError = "the page's script threw: " + (ex.TryGetProperty("exception", out var thrown) && thrown.TryGetProperty("description", out var what) ? what.GetString() : ex.GetProperty("text").GetString()); return (false, ""); }
                    return (true, inner.GetProperty("result").TryGetProperty("value", out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "");
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or WebSocketException or OperationCanceledException or KeyNotFoundException) { PageError = $"{e.GetType().Name}: {e.Message}"; return (false, ""); }
    }

    static bool Truthy(string value) => value.Length > 0 && !value.Equals("false", StringComparison.OrdinalIgnoreCase) && value != "0" && value != "null";

    /// <summary>The visible text of the first page of the shared browser, read over its DevTools port (empty when it cannot be read).</summary>
    static string PageText() { var (ok, text) = CdpEval("document.body.innerText"); return ok ? text : ""; }

    /// <summary>
    /// Answers the question form an assistant draws (the questions differ at every launch): claude shows arrow-key menus, one question after the other and a review; every question
    /// takes the first of the preferred texts one of its options contains, else the default (Enter), and the review is submitted. codex and pi print the questions: the preferred
    /// texts are typed as the answer, except codex's question tool, whose form is opened with Shift+Left and answered as claude's menus (AnswerCodexForm). Null when the
    /// form is gone, else why not.
    /// </summary>
    static string? AnswerForm(Win window, string agent, string[] prefer)
    {
        if (agent != "claude")
        {
            // codex and pi print the question; the waitText step matched its first words, but the rest is still being written and the agent still working: text typed then was lost (pi HN, devpc 2026-11-17). Type only when the screen has not changed for 3 s.
            // The screen is compared as QuietText, as the quiet and settle steps compare it: codex 0.177 asks HN's three questions with its question tool, whose turn timer keeps
            // ticking while it waits, so the raw screen never settled and codex HN and HNC failed after 90 s (owner's run, devpc 2026-12-12).
            string last = QuietText(TerminalText(window.Handle));
            var changedAt = DateTime.UtcNow;
            var until = DateTime.UtcNow.AddSeconds(90);
            while ((DateTime.UtcNow - changedAt).TotalSeconds < 3)
            {
                if (DateTime.UtcNow >= until) return $"the question did not settle for 90 s: {Tail(last)}";
                Thread.Sleep(500);
                string now = QuietText(TerminalText(window.Handle));
                if (now != last) { last = now; changedAt = DateTime.UtcNow; }
            }
            // codex 0.177 folds the questions of its question tool under the composer: typed text was only queued and the form never answered (codex HN, HNC and HNA,
            // owner's run, devpc 2026-12-12), so the form is opened and answered
            if (agent == "codex" && CodexQuestionPending(TerminalText(window.Handle))) return AnswerCodexForm(window, prefer);
            return TypeInto(window, string.Join(", ", prefer), 40, enter: true);
        }
        for (int round = 0; round < 14; round++)
        {
            string screen = TerminalText(window.Handle);
            bool review = screen.Contains("Ready to submit", StringComparison.OrdinalIgnoreCase) || screen.Contains("Submit answers", StringComparison.OrdinalIgnoreCase);
            if (!review && !screen.Contains("Enter to select", StringComparison.OrdinalIgnoreCase)) return round == 0 ? $"no question form on screen; the terminal shows: {Tail(screen)}" : null;
            // the preferred text is looked for in the options of the menu on screen now, never in the whole screen: an earlier question's answer ("Reader") stays on screen while
            // the next question ("Frugal, Balanced, Thorough") is asked, and choosing it there failed HN ("no option contains 'Reader'", devpc 2026-12-10)
            var options = MenuOptionLines(screen);
            string? chosen = review ? "Submit" : prefer.FirstOrDefault(t => options.Any(o => o.Contains(t, StringComparison.OrdinalIgnoreCase)));
            string? failed = chosen != null ? PickMenu(window, agent, chosen) : PressKeys(window, 0x0D);
            if (failed != null) return failed;
            Thread.Sleep(900);
        }
        return $"the form was not finished after 14 rounds: {Tail(TerminalText(window.Handle))}";
    }

    /// <summary>
    /// Answers codex's question tool: Shift+Left moves the focus from the composer into the form, then every question takes the first preferred text one of its options
    /// contains (the cursor is moved to it, Enter submits that answer and shows the next question), else its preselected first option (Enter). Null when the form has
    /// closed and no question is pending any more, else why not; a form that does not open, or questions still pending after it closed, fail with the screen.
    /// </summary>
    static string? AnswerCodexForm(Win window, string[] prefer)
    {
        if (PressShifted(window, 0x25) is { } notPressed) return notPressed;
        Thread.Sleep(900);
        for (int round = 0; round < 14; round++)
        {
            string screen = TerminalText(window.Handle);
            if (!CodexFormOpen(screen))
            {
                if (round == 0) return $"Shift+Left did not open codex's question form; the terminal shows: {Tail(screen)}";
                return CodexQuestionPending(screen) ? $"codex's question form closed with its questions still pending: {Tail(screen)}" : null;
            }
            var options = MenuOptionLines(screen);
            string? chosen = prefer.FirstOrDefault(t => options.Any(o => o.Contains(t, StringComparison.OrdinalIgnoreCase)));
            string? failed = chosen != null ? PickMenu(window, "codex", chosen, form: true) : PressKeys(window, 0x0D);
            if (failed != null) return failed;
            Thread.Sleep(900);
        }
        return $"codex's question form was not finished after 14 rounds: {Tail(TerminalText(window.Handle))}";
    }

    /// <summary>The numbered option lines of the menu claude draws now: the up to 30 lines above its "Enter to select" footer (the whole screen's end when there is none) that start
    /// with an option number, as PickMenu reads them. Pure.</summary>
    internal static List<string> MenuOptionLines(string screen)
    {
        var option = new Regex(@"^\s*(?<cur>[❯>›»]\s*)?(?:\[(?<box>[ xX✓☒☐])\]\s*)?(?<n>\d+)\.\s");
        var lines = screen.Replace("\r", "").Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        int footer = lines.FindLastIndex(l => l.Contains("Enter to select", StringComparison.OrdinalIgnoreCase));
        if (footer < 0) footer = lines.Count;
        var found = new List<string>();
        for (int i = Math.Max(0, footer - 30); i < footer; i++) if (option.IsMatch(lines[i])) found.Add(lines[i]);
        return found;
    }

    // ---- timings: how long each scenario took, per harness and platform, kept with the verification --------------------------------------------

    /// <summary>
    /// After a launcher case: the seconds each scenario took for each agent (the sum of its steps' milliseconds) and whether it passed, merged into
    /// Verification/&lt;platform&gt;/timings.json (a run of one agent or one scenario keeps the rest), and the platform README's Timings section rewritten from it.
    /// A scenario that drifts toward minutes is a defect (repository rule), so a slow one is named in the run's output.
    /// </summary>
    static void RecordTimings(Ctx ctx)
    {
        string verificationRoot = EnsureVerificationRoot();
        string verification = Path.Combine(verificationRoot, PlatformName());
        SeedPlatformFolder(verificationRoot, verification);
        var measured = new Dictionary<(string Agent, string Id), (long Ms, bool Pass)>();
        foreach (var step in ctx.Steps)
        {
            var m = Regex.Match(step.Name, @"^\[(\w+)-(\w+)\]");
            if (!m.Success) continue;
            var key = (m.Groups[1].Value, m.Groups[2].Value);
            measured[key] = measured.TryGetValue(key, out var cur) ? (cur.Ms + step.Ms, cur.Pass && step.Pass) : (step.Ms, step.Pass);
        }
        if (measured.Count == 0) return;
        string file = Path.Combine(verification, "timings.json");
        var all = ReadTimings(file);
        foreach (var ((agent, id), (ms, pass)) in measured)
        {
            if (!all.TryGetValue(agent, out var perAgent)) all[agent] = perAgent = new(StringComparer.Ordinal);
            perAgent[id] = (Math.Round(ms / 1000.0, 1), pass, DateTime.Now.ToString("yyyy-MM-dd"), Environment.MachineName);
            // every scenario is a few steps
            long slowAt = 180_000;
            if (ms > slowAt) Console.WriteLine($"   SLOW  [{agent}-{id}] took {ms / 1000.0:0.#} s, over {slowAt / 1000} s (a scenario that takes minutes is a defect: compare its steps in the report)");
        }
        WriteTimings(file, all);
        RewriteTimingsSection(Path.Combine(verification, "README.md"), PlatformName(), all);
        Console.WriteLine($"   timings: {measured.Count} scenario time(s) recorded in {file}");
        BuildIndex(verificationRoot);       // the root index carries the timings of every platform side by side
    }

    /// <summary>--timings: rewrites this platform's README Timings section from its timings.json (after the file was edited or merged by hand).</summary>
    internal static bool RewriteTimings()
    {
        string verification = Path.Combine(VerificationRepo, "Verification", PlatformName());
        string file = Path.Combine(verification, "timings.json");
        if (!File.Exists(file)) { Console.WriteLine($"   timings: {file} does not exist"); return false; }
        RewriteTimingsSection(Path.Combine(verification, "README.md"), PlatformName(), ReadTimings(file));
        Console.WriteLine($"   timings: README of {PlatformName()} rewritten");
        return true;
    }

    internal static SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>> ReadTimings(string file)
    {
        var all = new SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>>(StringComparer.Ordinal);
        if (!File.Exists(file)) return all;
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        foreach (var agent in doc.RootElement.EnumerateObject())
        {
            var perAgent = new SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>(StringComparer.Ordinal);
            foreach (var scenario in agent.Value.EnumerateObject())
                perAgent[scenario.Name] = (scenario.Value.GetProperty("seconds").GetDouble(), scenario.Value.GetProperty("pass").GetBoolean(),
                    Str(scenario.Value, "date"), Str(scenario.Value, "host"));
            all[agent.Name] = perAgent;
        }
        return all;
    }

    static void WriteTimings(string file, SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>> all)
    {
        var sb = new StringBuilder("{\n");
        int a = 0;
        foreach (var (agent, perAgent) in all)
        {
            sb.Append($"  \"{agent}\": {{\n");
            int s = 0;
            foreach (var (id, t) in perAgent.OrderBy(x => ScenarioOrder(x.Key)))
                sb.Append($"    \"{id}\": {{ \"seconds\": {t.Seconds.ToString("0.0", CultureInfo.InvariantCulture)}, \"pass\": {(t.Pass ? "true" : "false")}, \"date\": \"{t.Date}\", \"host\": \"{t.Host}\" }}{(++s < perAgent.Count ? "," : "")}\n");
            sb.Append($"  }}{(++a < all.Count ? "," : "")}\n");
        }
        File.WriteAllText(file, sb.Append("}\n").ToString());
    }

    /// <summary>
    /// How many results a scenario of this step list reports: a mark and a wait report nothing, a drawn step reports two (the page and the terminal), every other step one, and the runner adds
    /// three of its own (clean start, session ends, terminals closed). The run page shows results against this number, not against the length of the list. Pure.
    /// </summary>
    internal static int ReportedSteps(IEnumerable<string> kinds) => DesktopCatalog.ReportedSteps(kinds);

    /// <summary>H1-H3, T1-T13: the order the scenarios are listed in.</summary>
    internal static int ScenarioOrder(string id)
    {
        string digits = new string(id.Where(char.IsDigit).ToArray());
        int n = digits.Length > 0 ? int.Parse(digits, CultureInfo.InvariantCulture) : 0;
        return id.StartsWith('H') ? n : id.StartsWith('T') ? 100 + n : 5000;
    }

    /// <summary>The Timings table: one row per scenario, one column per platform and agent ("30.5 s", "30.5 s FAIL" when that run failed, "not measured"), a total per column
    /// (the scenarios measured so far, said with their number), and the date and machine of each column's newest measurement.</summary>
    internal static string TimingsMarkdown(SortedDictionary<string, SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>>> byPlatform)
    {
        var columns = (from p in byPlatform from a in p.Value select (Platform: p.Key, Agent: a.Key, Times: a.Value)).ToList();
        if (columns.Count == 0) return "No timings recorded yet.";
        var ids = columns.SelectMany(c => c.Times.Keys).Distinct().OrderBy(ScenarioOrder).ToList();
        var sb = new StringBuilder();
        sb.Append("| Scenario | " + string.Join(" | ", columns.Select(c => $"{c.Platform} {c.Agent}")) + " |\n");
        sb.Append("|---|" + string.Join("|", columns.Select(_ => "---")) + "|\n");
        foreach (string id in ids)
            sb.Append($"| {id} | " + string.Join(" | ", columns.Select(c => c.Times.TryGetValue(id, out var t) ? $"{t.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s{(t.Pass ? "" : " FAIL")}" : IsAppAgent(c.Agent) && AppNotApplicable.ContainsKey(id) ? "not applicable" : "not measured")) + " |\n");
        sb.Append("| **total** | " + string.Join(" | ", columns.Select(c => $"{(c.Times.Values.Sum(t => t.Seconds) / 60).ToString("0.0", CultureInfo.InvariantCulture)} min ({c.Times.Count} of {ids.Count})")) + " |\n");
        sb.Append("| measured | " + string.Join(" | ", columns.Select(c => { var newest = c.Times.Values.OrderByDescending(t => t.Date, StringComparer.Ordinal).First(); return $"{newest.Date} {newest.Host}"; })) + " |\n");
        return sb.ToString();
    }

    const string TimingsStart = "<!-- timings:start -->", TimingsEnd = "<!-- timings:end -->";

    /// <summary>The text with its Timings section (between the two markers; appended when there is none) replaced by the table.</summary>
    internal static string WithTimingsSection(string text, string table)
    {
        string eol = text.Contains("\r\n") ? "\r\n" : "\n";
        string section = (TimingsStart + "\n\n" + table.TrimEnd() + "\n\n" + TimingsEnd).Replace("\n", eol);
        int start = text.IndexOf(TimingsStart, StringComparison.Ordinal), end = text.IndexOf(TimingsEnd, StringComparison.Ordinal);
        if (start >= 0 && end > start) return text[..start] + section + text[(end + TimingsEnd.Length)..];
        return text.TrimEnd() + eol + eol + "## Timings" + eol + eol + "Seconds each scenario took (the sum of its steps), per platform and harness; written by runToolsLocal after every run." + eol + eol + section + eol;
    }

    static void RewriteTimingsSection(string readme, string platform, SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>> all)
    {
        if (!File.Exists(readme)) return;
        var byPlatform = new SortedDictionary<string, SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>>>(StringComparer.Ordinal) { [platform] = all };
        File.WriteAllText(readme, WithTimingsSection(File.ReadAllText(readme), TimingsMarkdown(byPlatform)));
    }

    // ---- the verification output: GIFs, mp4, png, the page and the index row, in the ArshuLauncher repository ---------------------------------

    /// <summary>
    /// After a run, for every scenario that passed for an agent: the GIFs between the marks, the clip as mp4 and the screenshot as png in LauncherRepo/Verification/media;
    /// then the pages and the index rows, written from the media that exist (a run of one agent keeps the evidence of the others). Nothing is committed.
    /// </summary>
    static void PublishLauncherScenarios(Ctx ctx, string film)
    {
        if (!recorderWas || !File.Exists(film)) { Console.WriteLine("   verification: no film of this run; nothing written"); return; }
        var publishing = Stopwatch.StartNew();
        string verificationRoot = EnsureVerificationRoot();
        // Each test machine writes only under its own platform folder (Verification/win64, linux64, osx64, ...), so machines never touch the same file.
        string verification = Path.Combine(verificationRoot, PlatformName()), media = Path.Combine(verification, "media");
        SeedPlatformFolder(verificationRoot, verification);
        double seeded = publishing.Elapsed.TotalSeconds;
        double At(string name) => Marks.Where(m => m.Name == name).Select(m => m.T).DefaultIfEmpty(-1).First();
        var pages = new HashSet<Scn>();
        // First every cut of the run is planned, then all of them run in parallel (ffmpeg, four at a time), then each scenario is judged by its own cuts.
        var plan = new List<(string Agent, Scn Scn, string Pre, string BaseName, bool Valid, List<(double From, double To, string Output, bool Gif)> Jobs)>();
        foreach (var (agent, scn) in ScenarioRuns)
        {
            string pre = $"{agent}-{scn.Id}", baseName = $"launcher-{agent}-{scn.Media}";
            var jobs = new List<(double From, double To, string Output, bool Gif)>();
            bool valid = true;
            double start = At(pre + "-start"), end = At(pre + "-end");
            if (start < 0 || end < 0) valid = false;
            else jobs.Add((Math.Max(0, start - 0.5), end + (scn.OnSession ? 0.5 : 3), Path.Combine(media, baseName + ".mp4"), false));
            foreach (var gif in scn.Gifs)
            {
                double from = At($"{pre}-{gif.From}"), to = At($"{pre}-{gif.To}");
                if (from < 0 || to < 0) { valid = false; continue; }
                jobs.Add((from, to + gif.Pad, Path.Combine(media, $"{baseName}-{gif.Name}.gif"), true));
            }
            plan.Add((agent, scn, pre, baseName, valid, jobs));
        }
        // --defer-recordings: the scenarios with a page of their own are not cut now. The film, the screenshots and the plan of the cuts are kept in the platform folder's
        // pending folder, and --recordings cuts them and writes their pages (owner, 2026-12-08: the cuts took 10 to 60 s after the last step of a run started from the page).
        var deferred = DeferRecordings ? plan.Where(x => x.Valid).ToList() : new();
        if (deferred.Count > 0)
        {
            plan = plan.Except(deferred).ToList();
            KeepPending(ctx, film, Path.Combine(verification, "pending"), deferred.Select(x => (x.Agent, x.Scn, x.Pre, x.BaseName, x.Jobs)).ToList());
            foreach (var x in deferred) Console.WriteLine($"   verification: {x.Pre} is kept in {Path.Combine(verification, "pending")}; its recordings are cut and its page written by --recordings");
        }
        var cutOk = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var allJobs = new List<(double From, double To, string Output, bool Gif)>();
        foreach (var p in plan) if (p.Valid) allJobs.AddRange(p.Jobs);
        Parallel.ForEach(allJobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, j => cutOk[j.Output] = Cut(film, j.From, j.To, j.Output, j.Gif));
        double cut = publishing.Elapsed.TotalSeconds;
        foreach (var p in plan)
        {
            bool ok = p.Valid && p.Jobs.All(j => cutOk.TryGetValue(j.Output, out bool r) && r);
            string shot = Path.Combine(ShotDir(ctx), p.Pre + ".png");
            if (ok && File.Exists(shot)) File.Copy(shot, Path.Combine(media, p.BaseName + ".png"), true);
            Console.WriteLine($"   verification: {p.Pre} {(ok ? "published to " + media : "NOT published (a mark is missing or ffmpeg failed)")}");
            if (ok) pages.Add(p.Scn);
        }
        foreach (var scn in pages.Where(s => s.Page.Length > 0)) WriteScenarioPage(scn, verification, media);   // a scenario without a page (C1, the cost bar) has only its recording
        double paged = publishing.Elapsed.TotalSeconds;
        BuildIndex(verificationRoot);       // the root index lists every scenario any platform folder recorded (--index, now run by the recording itself)
        Console.WriteLine($"   verification: the folder was made ready in {seeded:0.0} s, {allJobs.Count} recording(s) cut in {cut - seeded:0.0} s, the pages written in {paged - cut:0.0} s, the index in {publishing.Elapsed.TotalSeconds - paged:0.0} s");
    }

    /// <summary>--defer-recordings: a run keeps its film and the plan of its cuts, and does not cut.</summary>
    static bool DeferRecordings;

    /// <summary>Keeps what --recordings needs of a run: a copy of the film, each scenario's screenshot and one JSON file with the cuts and the texts of the scenario's page.</summary>
    static void KeepPending(Ctx ctx, string film, string pending, List<(string Agent, Scn Scn, string Pre, string BaseName, List<(double From, double To, string Output, bool Gif)> Jobs)> scenarios)
    {
        Directory.CreateDirectory(pending);
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        File.Copy(film, Path.Combine(pending, stamp + ".mp4"), true);
        using var stream = File.Create(Path.Combine(pending, stamp + ".json.part"));
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("film", stamp + ".mp4");
            json.WriteStartArray("scenarios");
            foreach (var x in scenarios)
            {
                string shot = Path.Combine(ShotDir(ctx), x.Pre + ".png");
                if (File.Exists(shot)) File.Copy(shot, Path.Combine(pending, $"{stamp}-{x.Pre}.png"), true);
                json.WriteStartObject();
                json.WriteString("pre", x.Pre);
                json.WriteString("baseName", x.BaseName);
                json.WriteString("shot", File.Exists(shot) ? $"{stamp}-{x.Pre}.png" : "");
                foreach (var (name, value) in new[] { ("id", x.Scn.Id), ("group", x.Scn.Group), ("row", x.Scn.Row), ("media", x.Scn.Media), ("page", x.Scn.Page), ("title", x.Scn.Title), ("task", x.Scn.Task),
                             ("what", x.Scn.What), ("who", x.Scn.Who), ("cost", x.Scn.Cost), ("mustNot", x.Scn.MustNot), ("automated", x.Scn.Automated) })
                    json.WriteString(name, value);
                json.WriteStartArray("verify");
                foreach (string v in x.Scn.Verify) json.WriteStringValue(v);
                json.WriteEndArray();
                json.WriteStartArray("gifs");
                foreach (var g in x.Scn.Gifs) json.WriteStringValue(g.Name);
                json.WriteEndArray();
                json.WriteStartArray("jobs");
                foreach (var j in x.Jobs)
                {
                    json.WriteStartObject();
                    json.WriteNumber("from", j.From);
                    json.WriteNumber("to", j.To);
                    json.WriteString("file", Path.GetFileName(j.Output));
                    json.WriteBoolean("gif", j.Gif);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        stream.Dispose();
        File.Move(Path.Combine(pending, stamp + ".json.part"), Path.Combine(pending, stamp + ".json"), true);   // the plan is whole or absent: --recordings reads only *.json
    }

    /// <summary>
    /// --recordings: every run kept by --defer-recordings in the platform folder's pending folder is cut (oldest first, so a later run of a scenario is the one that stays), the
    /// screenshots are put beside the recordings, the scenario pages and the index are written, and what was kept is deleted. A run whose cut failed stays and the answer is false.
    /// </summary>
    internal static bool CutPendingRecordings()
    {
        string verificationRoot = EnsureVerificationRoot();
        string verification = Path.Combine(verificationRoot, PlatformName()), media = Path.Combine(verification, "media"), pending = Path.Combine(verification, "pending");
        string[] plans = Directory.Exists(pending) ? Directory.GetFiles(pending, "*.json").OrderBy(x => x, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        if (plans.Length == 0) { Console.WriteLine($"   recordings: nothing is kept in {pending}"); return true; }
        SeedPlatformFolder(verificationRoot, verification);
        bool all = true;
        foreach (string planFile in plans)
        {
            var watch = Stopwatch.StartNew();
            using var doc = JsonDocument.Parse(File.ReadAllText(planFile));
            string film = Path.Combine(pending, doc.RootElement.GetProperty("film").GetString()!);
            if (!File.Exists(film)) { Console.WriteLine($"   recordings: {planFile} names the film {film}, which does not exist; kept"); all = false; continue; }
            var scenarios = doc.RootElement.GetProperty("scenarios").EnumerateArray().ToList();
            var jobs = scenarios.SelectMany(x => x.GetProperty("jobs").EnumerateArray()).ToList();
            var cutOk = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
            Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4 }, j =>
                cutOk[j.GetProperty("file").GetString()!] = Cut(film, j.GetProperty("from").GetDouble(), j.GetProperty("to").GetDouble(), Path.Combine(media, j.GetProperty("file").GetString()!), j.GetProperty("gif").GetBoolean()));
            bool planOk = true;
            foreach (var x in scenarios)
            {
                string text(string name) => x.GetProperty(name).GetString() ?? "";
                bool ok = x.GetProperty("jobs").EnumerateArray().All(j => cutOk.TryGetValue(j.GetProperty("file").GetString()!, out bool r) && r);
                string shot = text("shot");
                if (ok && shot.Length > 0 && File.Exists(Path.Combine(pending, shot))) File.Copy(Path.Combine(pending, shot), Path.Combine(media, text("baseName") + ".png"), true);
                Console.WriteLine($"   recordings: {text("pre")} {(ok ? "published to " + media : "NOT published (ffmpeg failed)")}");
                if (!ok) { planOk = false; continue; }
                var scn = new Scn(text("id"), text("group"), text("row"), text("media"), text("page"), text("title"), text("task"), text("what"), text("who"), text("cost"),
                    x.GetProperty("verify").EnumerateArray().Select(v => v.GetString() ?? "").ToList(), text("mustNot"), text("automated"), new List<ScnStep>(),
                    x.GetProperty("gifs").EnumerateArray().Select(g => new ScnGif(g.GetString() ?? "", "", "", 0, "", "")).ToList());
                if (scn.Page.Length > 0) WriteScenarioPage(scn, verification, media);
            }
            Console.WriteLine($"   recordings: {jobs.Count} recording(s) of {Path.GetFileName(planFile)} cut in {watch.Elapsed.TotalSeconds:0.0} s");
            if (!planOk) { all = false; continue; }
            string stamp = Path.GetFileNameWithoutExtension(planFile);
            foreach (string kept in Directory.GetFiles(pending, stamp + "*")) File.Delete(kept);
        }
        if (all && Directory.GetFileSystemEntries(pending).Length == 0) Directory.Delete(pending);
        return BuildIndex(verificationRoot) && all;
    }

    /// <summary>
    /// --publish, on a test machine: the platform's Verification folder in the tool folder is complete and stays there; git is not involved (owner, 2026-11-20: Verification
    /// lives on the dev PC only). The dev PC collects it with CI/runToolsCollect.cs, which copies it, checks the files and deletes the box's copy.
    /// </summary>
    internal static bool PublishVerification(string summary)
    {
        string path = Path.Combine(VerificationRepo, "Verification", PlatformName());
        if (!Directory.Exists(path)) { Console.WriteLine($"   publish: {path} does not exist; nothing was recorded"); return false; }
        Console.WriteLine($"   publish: {summary}; {path} is kept in the tool folder for the dev PC to collect (runToolsCollect --box <this box>)");
        return true;
    }

    /// <summary>
    /// The terminal the test started in (the one a person is in when the launcher opens another harness's terminal) stays where it is and may lie over the browser's page
    /// text; the pixels it leaves uncovered can then be the plain dark part of the page, which reads as blank. The check is about the browser, so on Windows that terminal is
    /// minimised before the browser is measured (it is closed by its handle at the end, minimised or not) and nothing is left to exclude. Elsewhere it stays the excluded window.
    /// </summary>
    static Win? UncoverBrowser(Win? caller)
    {
        if (caller == null || !OperatingSystem.IsWindows()) return caller;
        ShowWindow(caller.Handle, 6);   // SW_MINIMIZE
        Thread.Sleep(500);
        return null;
    }

    /// <summary>
    /// --index, on the dev PC after the test machines' results arrived: rewrites the media, result and date cells of the root Verification/README.md rows from the platform
    /// folders' own README.md rows (win64, linux64, osx64, ...), one entry per platform that recorded the row. The document cell keeps its link to a root page when the page
    /// exists there (the hand-written ones, 01-11); otherwise it lists the platforms' pages. A row no platform recorded says so. Nothing else in the file changes.
    /// </summary>
    const string MediaStart = "<!-- media:start -->", MediaEnd = "<!-- media:end -->";

    /// <summary>One line of a scenario's media: the operating system's folder, the harness, and the links (gifs, mp4, png) as Markdown.</summary>
    internal sealed record MediaEntry(string Os, string Harness, string Links);

    /// <summary>
    /// The "## Media" section of a README: one "### Media NN" heading per scenario number, each with a table `| OS | Harness | Links |` (one line per operating system and harness), between
    /// the media:start and media:end marks. The scenario table keeps one short cell that links to its section. Pure.
    /// </summary>
    internal static SortedDictionary<string, List<MediaEntry>> ReadMedia(string text)
    {
        var result = new SortedDictionary<string, List<MediaEntry>>(StringComparer.Ordinal);
        int start = text.IndexOf(MediaStart, StringComparison.Ordinal), end = text.IndexOf(MediaEnd, StringComparison.Ordinal);
        if (start < 0 || end < start) return result;
        List<MediaEntry>? current = null;
        foreach (string line in text[start..end].Replace("\r\n", "\n").Split('\n'))
        {
            var heading = Regex.Match(line, @"^### Media (\d+)\s*$");
            if (heading.Success) { current = result[heading.Groups[1].Value] = new List<MediaEntry>(); continue; }
            if (current == null || !line.StartsWith('|')) continue;
            string[] cells = line.Split('|');                // "", os, harness, links, ""
            if (cells.Length < 5) continue;
            string os = cells[1].Trim().Trim('*'), harness = cells[2].Trim().Trim('`');
            if (os == "OS" || os.Length == 0 || os.All(c => c is '-' or ':' or ' ')) continue;
            current.Add(new MediaEntry(os, harness, cells[3].Trim()));
        }
        return result;
    }

    /// <summary>
    /// The text with its "## Media" section replaced by the given media (removed when there is none). The section stays where it was; a new one goes before "## Timings", else at the end.
    /// A text with no section and no media is returned as it is. Pure.
    /// </summary>
    internal static string WithMedia(string text, SortedDictionary<string, List<MediaEntry>> media)
    {
        bool any = media.Values.Any(v => v.Count > 0);
        int start = text.IndexOf(MediaStart, StringComparison.Ordinal), end = text.IndexOf(MediaEnd, StringComparison.Ordinal);
        bool had = start >= 0 && end > start;
        if (!had && !any) return text;
        string eol = text.Contains("\r\n") ? "\r\n" : "\n";
        string t = text.Replace("\r\n", "\n");
        int at = -1;
        if (had)
        {
            start = t.IndexOf(MediaStart, StringComparison.Ordinal); end = t.IndexOf(MediaEnd, StringComparison.Ordinal);
            int heading = t.LastIndexOf("## Media", start, StringComparison.Ordinal);
            at = heading >= 0 ? heading : start;
            int after = end + MediaEnd.Length;
            while (after < t.Length && t[after] == '\n') after++;
            t = t[..at] + t[after..];
        }
        if (any)
        {
            var sb = new System.Text.StringBuilder("## Media\n\n" + MediaStart + "\n\n");
            foreach (var (number, entries) in media)
            {
                if (entries.Count == 0) continue;
                sb.Append($"### Media {number}\n\n| OS | Harness | Links |\n|----|---------|-------|\n");
                foreach (var e in entries) sb.Append($"| **{e.Os}** | `{e.Harness}` | {e.Links} |\n");
                sb.Append('\n');
            }
            sb.Append(MediaEnd + "\n\n");
            if (at < 0) at = t.IndexOf("## Timings", StringComparison.Ordinal);
            if (at >= 0 && at >= t.Length) at = -1;   // nothing follows: the section ends the file with one newline
            t = at >= 0 ? t[..at] + sb + t[at..] : t.TrimEnd('\n') + "\n\n" + sb.ToString().TrimEnd('\n') + "\n";
        }
        return eol == "\n" ? t : t.Replace("\n", eol);
    }

    internal static bool BuildIndex(string root)
    {
        string index = Path.Combine(root, "README.md");
        if (!File.Exists(index)) { Console.WriteLine($"   index: {index} does not exist"); return false; }
        var platforms = new SortedDictionary<string, Dictionary<string, string[]>>(StringComparer.Ordinal);
        var platformMedia = new Dictionary<string, SortedDictionary<string, List<MediaEntry>>>();
        var rootMedia = new SortedDictionary<string, List<MediaEntry>>(StringComparer.Ordinal);
        foreach (string dir in Directory.GetDirectories(root))
        {
            string name = Path.GetFileName(dir), readme = Path.Combine(dir, "README.md");
            if (name == "media" || name == "recordings" || !File.Exists(readme)) continue;
            var rows = new Dictionary<string, string[]>();
            string readmeText = File.ReadAllText(readme);
            foreach (string line in readmeText.Replace("\r\n", "\n").Split('\n'))
            {
                string[] cells = line.Split('|');                // "", #, task, document, media, result, date, ""
                if (cells.Length >= 8 && IsRowNumber(cells[1])) rows[cells[1].Trim()] = cells;
            }
            platforms[name] = rows;
            platformMedia[name] = ReadMedia(readmeText);
        }
        string text = File.ReadAllText(index);
        string eol = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = new List<string>(text.Replace("\r\n", "\n").Split('\n'));
        // A row some platform recorded that the root does not list yet is added here (its task from the platform's row), so the index of a fresh folder fills itself; the loop below
        // then writes the document, media, result and date cells of every row from the platforms.
        var recorded = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var platform in platforms) foreach (string number in platform.Value.Keys) recorded.Add(number);
        foreach (string number in recorded)
        {
            if (lines.Exists(l => l.StartsWith($"| {number} |", StringComparison.Ordinal))) continue;
            string task = "";
            foreach (var platform in platforms) if (task.Length == 0 && platform.Value.TryGetValue(number, out string[]? known)) task = known[2].Trim();
            lines.Insert(RowInsertAt(lines, number), $"| {number} | {task} |  |  |  |  |");
        }
        for (int i = 0; i < lines.Count; i++)
        {
            string[] cells = lines[i].Split('|');
            if (cells.Length < 8 || !IsRowNumber(cells[1])) continue;
            string number = cells[1].Trim();
            var media = new List<string>(); var results = new List<string>(); var dates = new List<string>(); var docs = new List<string>();
            bool anyMedia = false;
            foreach (var platform in platforms)
            {
                bool hasEntries = platformMedia[platform.Key].TryGetValue(number, out var entries) && entries.Count > 0;
                if (!platform.Value.TryGetValue(number, out string[]? row)) continue;
                bool onPage = row[5].Contains("checked on the open page", StringComparison.Ordinal);      // a check of the open session's page: a result without a film of its own
                if (row[4].Trim().Length == 0 && !hasEntries && !onPage) continue;
                if (!onPage || hasEntries) anyMedia = true;
                if (hasEntries)      // the links are in the Media section; the row's cell only points to it
                {
                    if (!rootMedia.TryGetValue(number, out var all)) rootMedia[number] = all = new List<MediaEntry>();
                    all.AddRange(entries!.Select(e => e with { Links = e.Links.Replace("](media/", $"]({platform.Key}/media/") }));
                }
                else if (row[4].Trim().Length > 0) media.Add($"**{platform.Key}** <br> " + row[4].Trim().Replace("](media/", $"]({platform.Key}/media/"));
                results.Add($"{platform.Key}: " + row[5].Trim());
                dates.Add($"{platform.Key}: " + row[6].Trim());
                int open = row[3].IndexOf("](", StringComparison.Ordinal), close = open < 0 ? -1 : row[3].IndexOf(')', open);
                if (close > 0) docs.Add($"[{number} {platform.Key}]({platform.Key}/{row[3].Substring(open + 2, close - open - 2)})");
            }
            int rootOpen = cells[3].IndexOf("](", StringComparison.Ordinal), rootClose = rootOpen < 0 ? -1 : cells[3].IndexOf(')', rootOpen);
            string target = rootClose > 0 ? cells[3].Substring(rootOpen + 2, rootClose - rootOpen - 2) : "";
            bool rootPage = target.Length > 0 && !target.Contains('/') && File.Exists(Path.Combine(root, target));
            if (!rootPage && docs.Count > 0) cells[3] = " " + string.Join(", ", docs) + " ";
            if (rootMedia.ContainsKey(number)) media.Add($"[media](#media-{number})");
            cells[4] = anyMedia ? " " + string.Join(" <br> <br> ", media) + " " : " ";
            bool checkedOnPage = results.Any(r => r.Contains("checked on the open page", StringComparison.Ordinal));
            cells[5] = anyMedia || checkedOnPage ? " " + string.Join(" <br> ", results) + " " : " not recorded ";
            cells[6] = anyMedia || checkedOnPage ? " " + string.Join(" <br> ", dates) + " " : " ";
            lines[i] = string.Join("|", cells);
        }
        string updated = WithMedia(string.Join(eol, lines), rootMedia);
        // the timings of every platform and harness, side by side
        var timings = new SortedDictionary<string, SortedDictionary<string, SortedDictionary<string, (double Seconds, bool Pass, string Date, string Host)>>>(StringComparer.Ordinal);
        foreach (string dir in Directory.GetDirectories(root))
            if (File.Exists(Path.Combine(dir, "timings.json"))) timings[Path.GetFileName(dir)] = ReadTimings(Path.Combine(dir, "timings.json"));
        if (timings.Count > 0) updated = WithTimingsSection(updated, TimingsMarkdown(timings));
        if (updated != text) File.WriteAllText(index, updated);
        Console.WriteLine($"   index: {index} from {platforms.Count} platform(s): {string.Join(", ", platforms.Keys)}{(updated == text ? " (unchanged)" : "")}");
        return true;
    }

    static bool IsRowNumber(string cell) { string t = cell.Trim(); return t.Length > 0 && t.All(char.IsDigit); }

    /// <summary>
    /// --cleanup [--yes]: what an aborted run (killed task, closed console) leaves behind on a Windows test machine. Found by command line, from the desktop session
    /// (the process list is not readable over ssh): the Arshu browser (Chrome or Edge with --remote-debugging-port=9222 and a .arshu profile), and the dotnet and node
    /// processes of an Arshu tool (runArshuLauncher, runArshuHost, runArshuSession (the Web tools), runArshuEditor, a deploy under ArshuToolsDeploy).
    /// Without --yes it only lists them; with --yes it ends each with its children. It also lists what a person's own live Arshu session would match, so run it only
    /// on a test machine, with nothing of yours open.
    /// </summary>
    internal static bool CleanupLeftovers(bool end)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.Cleanup(end);
        if (OperatingSystem.IsMacOS()) return MacDesk.Cleanup(end);
        if (!OperatingSystem.IsWindows()) { Console.WriteLine("   cleanup: written for Windows, Linux and macOS so far"); return false; }
        string script = "$found = Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.ProcessId -ne $PID -and (" +
            "($_.Name -match '^(chrome|msedge)\\.exe$' -and $_.CommandLine -match 'remote-debugging-port=9222' -and $_.CommandLine -match '[.]arshu') -or " +
            "($_.Name -match '^(dotnet|node)\\.exe$' -and $_.CommandLine -match 'runArshu(Launcher|Host|Session|Editor)|ArshuToolsDeploy')) }; " +
            "foreach ($p in $found) { $c = $p.CommandLine; if ($c.Length -gt 110) { $c = $c.Substring(0, 110) }; \"$($p.ProcessId) $($p.Name) $c\" }; " +
            (end ? "foreach ($p in $found) { & taskkill /F /T /PID $p.ProcessId | Out-Null }; " : "") + "\"count=$(@($found).Count)\"";
        var (code, output) = Run(Start("powershell", Path.GetTempPath(), "-NoProfile", "-Command", script), 120);
        foreach (string line in output.Replace("\r\n", "\n").Split('\n')) if (line.Trim().Length > 0) Console.WriteLine("   cleanup: " + line.Trim());
        if (code != 0) return false;
        Console.WriteLine(end ? "   cleanup: ended" : "   cleanup: listed only (add --yes to end them)");
        return true;
    }

    /// <summary>Terminal text with every run of whitespace (a wrapped line's break included) turned into one space, so a phrase the terminal wrapped is still found.</summary>
    internal static string Flat(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");

    /// <summary>The folder name of this machine's results: win64, winarm64, linux64, linuxarm64, osx64 or osxarm64.</summary>
    internal static string PlatformName()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsLinux() ? "linux" : "other";
        return os + System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch { System.Runtime.InteropServices.Architecture.X64 => "64", System.Runtime.InteropServices.Architecture.Arm64 => "arm64", var x => x.ToString().ToLowerInvariant() };
    }

    /// <summary>
    /// The Verification folder of the tool folder, created when it is missing (a fresh folder, such as the ArshuToolsTest ones, starts without it) with a first README.md: the index
    /// the platform folders are seeded from (SeedPlatformFolder copies it, the scenario pages add their rows to it). A run records its evidence there by default; nothing is committed.
    /// </summary>
    static string EnsureVerificationRoot()
    {
        string root = Path.Combine(VerificationRepo, "Verification");
        Directory.CreateDirectory(root);
        string index = Path.Combine(root, "README.md");
        if (!File.Exists(index))
        {
            File.WriteAllText(index,
                "# Verification\n\n" +
                "How the tool is verified: one row per scenario, written by `runToolsLocal` from `CI/Scenarios.json` when a scenario ran with a recording. Each platform that ran\n" +
                "keeps its own folder (`win64`, `linux64`, `osxarm64`) with the same table, the scenario pages, the recordings (`media/`) and the seconds each scenario took (`timings.json`).\n\n" +
                "| # | Task | Document | Media | Result | Date |\n" +
                "|---|------|----------|-------|--------|------|\n");
            Console.WriteLine($"   verification: created {root} (a first README.md)");
        }
        return root;
    }

    /// <summary>
    /// Makes the platform folder usable the first time: the hand-written pages (NN-*.md) and the index (README.md) of the Verification root are copied in when missing,
    /// so the Evidence sections and index rows written later have something to edit. The copied index has its media, result and date cells emptied
    /// (the root's rows describe another platform's recordings); nothing already in the platform folder is overwritten.
    /// </summary>
    internal static void SeedPlatformFolder(string root, string platform)
    {
        Directory.CreateDirectory(Path.Combine(platform, "media"));
        foreach (string f in Directory.GetFiles(root, "*.md"))
        {
            string name = Path.GetFileName(f), target = Path.Combine(platform, name);
            if (File.Exists(target)) continue;
            if (name != "README.md" && !(name.Length > 3 && char.IsDigit(name[0]) && char.IsDigit(name[1]) && name[2] == '-')) continue;
            if (name != "README.md") { File.Copy(f, target); continue; }
            string text = File.ReadAllText(f);
            string eol = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            for (int i = 0; i < lines.Count; i++)
            {
                var cells = lines[i].Split('|').ToList();        // "", #, task, document, media, result, date, ""
                if (cells.Count >= 8 && cells[1].Trim().Length > 0 && cells[1].Trim().All(char.IsDigit)) { cells[4] = " "; cells[5] = " not recorded on this platform "; cells[6] = " "; lines[i] = string.Join("|", cells); }
            }
            File.WriteAllText(target, WithMedia(string.Join(eol, lines), new SortedDictionary<string, List<MediaEntry>>()));   // the root's Media section describes other platforms
        }
    }

    static bool Cut(string film, double from, double to, string output, bool gif)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string inv(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var args = new List<string> { "-y", "-loglevel", "error", "-ss", inv(from), "-to", inv(to), "-i", film };
        if (gif) args.AddRange(new[] { "-vf", "fps=8,scale=900:-1:flags=bilinear,split[a][b];[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=bayer:bayer_scale=5" });
        else args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p" });
        args.Add(output);
        var (code, text) = Run(Start("ffmpeg", Path.GetDirectoryName(output)!, args.ToArray()), 180);
        if (code != 0) Console.WriteLine($"   ffmpeg: {text.Trim()}");
        // an empty output is a failed cut (ffmpeg can leave a 0-byte file and still end 0): it is removed, so no page or index links a recording that has no picture
        bool made = code == 0 && File.Exists(output) && new FileInfo(output).Length > 0;
        if (!made && File.Exists(output)) { Console.WriteLine($"   ffmpeg: {output} is empty or was not finished; removed"); File.Delete(output); }
        return made;
    }

    /// <summary>
    /// Where the first row of a README's scenario table goes: the line after the table's separator line (|---|), else after its header line (| # |); the end of the file only
    /// when the README has no table. A fresh platform README has the table, then the Timings section: appending at the end put the row below that section, outside the table. Pure.
    /// </summary>
    internal static int TableTop(List<string> lines)
    {
        int separator = lines.FindIndex(l => Regex.IsMatch(l, @"^\|[\s:|-]*-[\s:|-]*\|\s*$"));
        if (separator >= 0) return separator + 1;
        int header = lines.FindIndex(l => l.StartsWith("| #", StringComparison.Ordinal));
        return header >= 0 ? header + 1 : lines.Count;
    }

    /// <summary>Where a new row with this number goes in a README's scenario table: after the last row with a smaller number, else at the top of the table (TableTop). Pure.</summary>
    internal static int RowInsertAt(List<string> lines, string number)
    {
        int last = lines.FindLastIndex(l => Regex.Match(l, @"^\| (\d\d) \|") is { Success: true } m && string.CompareOrdinal(m.Groups[1].Value, number) < 0);
        return last >= 0 ? last + 1 : TableTop(lines);
    }

    static void WriteScenarioPage(Scn scn, string verification, string media)
    {
        string date = DateTime.Now.ToString("yyyy-MM-dd");
        var agents = new[] { "claude", "codex", "pi", "claudeapp", "codexapp" }.Where(a => File.Exists(Path.Combine(media, $"launcher-{a}-{scn.Media}.mp4"))).ToList();
        string Links(string a) => string.Join(" / ",
            scn.Gifs.Select(g => (g.Name, $"-{g.Name}.gif")).Concat(new[] { ("mp4", ".mp4"), ("png", ".png") })
               .Where(x => File.Exists(Path.Combine(media, $"launcher-{a}-{scn.Media}{x.Item2}"))).Select(x => $"[{x.Item1}](media/launcher-{a}-{scn.Media}{x.Item2})"));
        string evidence = string.Join("\n", agents.Select(a => $"- {a}: {Links(a)}"));
        string verify = string.Join("\n", scn.Verify.Select((v, i) => $"{i + 1}. {v}"));
        string page = $"# {scn.Row} {scn.Title}\n\n## What it does\n{scn.What}\n\n## Who gets it\n{scn.Who}\n\n## Cost\n{scn.Cost}\n\n## How to verify\n{verify}\n\n## What must NOT happen\n{scn.MustNot}\n\n## Evidence\n{evidence}\n\n" +
                      (agents.Count == 0 ? $"No recording of its own: it reads the open session's page, which the film of the first scenario shows being started. Checked {date} by runToolsLocal from CI/Scenarios.json (scenario {scn.Id}); only a scenario whose every step passed is written.\n\n## Automated check\n{scn.Automated}\n" : "") + (agents.Count == 0 ? "" : $"Recording: generated {date} by runToolsLocal from CI/Scenarios.json (scenario {scn.Id}): one film of the run, cut between the marks of the steps; only an agent whose every step passed is written.\n\n## Automated check\n{scn.Automated}\n");
        File.WriteAllText(Path.Combine(verification, scn.Page), page);
        string index = Path.Combine(verification, "README.md");
        if (!File.Exists(index)) return;
        string text = File.ReadAllText(index);
        string eol = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        string row = agents.Count == 0
            ? $"| {scn.Row} | {scn.Task} | [{scn.Row}]({scn.Page}) |  | checked on the open page; asserted by runToolsLocal | {date} |"
            : $"| {scn.Row} | {scn.Task} | [{scn.Row}]({scn.Page}) | [media](#media-{scn.Row}) | recorded ({string.Join(", ", agents)}); asserted by runToolsLocal | {date} |";
        int at = lines.FindIndex(l => l.StartsWith($"| {scn.Row} |", StringComparison.Ordinal));
        if (at >= 0) lines[at] = row;
        else
        {
            lines.Insert(RowInsertAt(lines, scn.Row), row);
        }
        string updated = string.Join(eol, lines);
        var section = ReadMedia(updated);
        section[scn.Row] = agents.Select(a => new MediaEntry(Path.GetFileName(verification), a, Links(a))).ToList();   // the links, one line per harness, in the README's Media section
        File.WriteAllText(index, WithMedia(updated, section));
    }

}

/// <summary>
/// The Linux (X11) side of the desktop helpers of runToolsLocal, the counterpart of its Win32 calls: the window list and its geometry (wmctrl, xprop), real keys and
/// mouse clicks (XTEST through libXtst, the way xdotool sends them), the terminal's text (AT-SPI, which a VTE terminal such as xfce4-terminal and gnome-terminal
/// exposes) and the screen capture (ffmpeg x11grab). Nothing here hides an error: a tool that is missing or a display that cannot be opened is reported by name.
/// The runner is started over ssh on the test machine; the display and the session bus are those of the user's desktop session (an xrdp session), found from the
/// session's own process, and exported to this process so every child (terminal, launcher, browser) inherits them.
/// </summary>
static class LinuxDesk
{
    [DllImport("libX11.so.6")] static extern IntPtr XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] static extern int XFlush(IntPtr display);
    [DllImport("libX11.so.6")] static extern int XIconifyWindow(IntPtr display, ulong window, int screen);
    [DllImport("libX11.so.6")] static extern int XDefaultScreen(IntPtr display);
    [DllImport("libX11.so.6")] static extern int XSync(IntPtr display, int discard);
    [DllImport("libX11.so.6")] static extern uint XKeysymToKeycode(IntPtr display, ulong keysym);
    [DllImport("libX11.so.6")] static extern ulong XKeycodeToKeysym(IntPtr display, uint keycode, int index);
    [DllImport("libXtst.so.6")] static extern int XTestFakeKeyEvent(IntPtr display, uint keycode, int press, ulong delay);
    [DllImport("libXtst.so.6")] static extern int XTestFakeButtonEvent(IntPtr display, uint button, int press, ulong delay);
    [DllImport("libXtst.so.6")] static extern int XTestFakeMotionEvent(IntPtr display, int screen, int x, int y, ulong delay);

    /// <summary>A top-level window: the X window id, the process (_NET_WM_PID), WM_CLASS ("instance.Class"), the geometry and the title.</summary>
    internal sealed record XWin(long Id, int Pid, string Class, int Left, int Top, int Right, int Bottom, string Title);

    static string? displayName;
    static IntPtr display;

    /// <summary>The environment variable of the user's desktop session process (xfce4-session, gnome-session, ...), or null.</summary>
    static string? SessionVariable(string name)
    {
        foreach (string session in new[] { "xfce4-session", "gnome-session-binary", "mate-session", "plasmashell", "xrdp-chansrv" })
        {
            var (code, output) = Capture("pgrep", "-u", Environment.UserName, "-n", session);
            if (code != 0 || !int.TryParse(output.Trim().Split('\n')[0], out int pid)) continue;
            try
            {
                foreach (string entry in File.ReadAllText($"/proc/{pid}/environ").Split('\0'))
                    if (entry.StartsWith(name + "=", StringComparison.Ordinal)) return entry[(name.Length + 1)..];
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>True when the process was started on a display of its own (DISPLAY is set and is not the desktop session's): a test lane. Pure.</summary>
    internal static bool IsLane(string? presetDisplay, string? sessionDisplay) =>
        !string.IsNullOrEmpty(presetDisplay) && !string.IsNullOrEmpty(sessionDisplay) && !SameDisplay(presetDisplay, sessionDisplay);

    /// <summary>:10 and :10.0 are the same display (the screen number after the dot is not a different desktop). Pure.</summary>
    internal static bool SameDisplay(string a, string b) => DisplayNumber(a) == DisplayNumber(b);

    static string DisplayNumber(string display) { int dot = display.IndexOf('.'); return dot >= 0 ? display[..dot] : display; }

    /// <summary>Null when the desktop can be driven (DISPLAY, XAUTHORITY and the session bus exported, the display opens), else why not.</summary>
    internal static string? Problem()
    {
        if (display != IntPtr.Zero) return null;
        // A lane: DISPLAY names another display than the desktop session's (an Xvfb or Xephyr of its own, with its own session bus): its variables are kept, nothing is taken from the session.
        string? presetDisplay = Environment.GetEnvironmentVariable("DISPLAY"), sessionDisplay = SessionVariable("DISPLAY");
        bool lane = IsLane(presetDisplay, sessionDisplay);
        foreach (string name in new[] { "DISPLAY", "XAUTHORITY", "DBUS_SESSION_BUS_ADDRESS" })
        {
            // The session bus is always the desktop session's: an ssh login exports its own (/run/user/<uid>/bus), and a terminal started with that one
            // makes the gnome-terminal a launcher opens inside the harness talk to a D-Bus server that has no window on this desktop.
            bool takeSession = !lane && (name == "DBUS_SESSION_BUS_ADDRESS" || string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));
            if (takeSession && SessionVariable(name) is { } value) Environment.SetEnvironmentVariable(name, value);
        }
        displayName = Environment.GetEnvironmentVariable("DISPLAY");
        if (string.IsNullOrEmpty(displayName)) return "no DISPLAY, and no desktop session of this user (xfce4-session, gnome-session) to take it from: sign in at the machine or over xrdp first";
        foreach (string tool in new[] { "wmctrl", "xprop", "ffmpeg", "python3" })
            if (Capture("which", tool).Code != 0) return $"{tool} is not installed (sudo apt install {tool})";
        try { display = XOpenDisplay(displayName); }
        catch (DllNotFoundException e) { return $"libX11 or libXtst is missing: {e.Message}"; }
        if (display == IntPtr.Zero) return $"the display {displayName} cannot be opened (no desktop session on it, or XAUTHORITY is wrong)";
        var (code, text) = Capture("python3", "-c", "import gi; gi.require_version('Atspi','2.0'); from gi.repository import Atspi");
        if (code != 0) return "python3 cannot load AT-SPI, which is how the terminal's text is read (sudo apt install python3-gi gir1.2-atspi-2.0): " + text.Trim();
        // a lane has a desktop of its own; on the user's desktop a program that runs out of descriptors aborts, and with xfce4-session the whole session ends
        if (!lane)
            foreach (string program in new[] { "xfce4-session", "xfce4-panel", "xfdesktop" })
                if (Descriptors(program) is { } used && DescriptorProblem(program, used.Open, used.Limit) is { } full) return full;
        return null;
    }

    /// <summary>The open descriptors of the user's newest process of that name and its soft limit, or null when there is none or it cannot be read.</summary>
    static (int Open, int Limit)? Descriptors(string program)
    {
        var (code, output) = Capture("pgrep", "-u", Environment.UserName, "-n", "-x", program);
        if (code != 0 || !int.TryParse(output.Trim().Split('\n')[0], out int pid)) return null;
        try
        {
            int open = Directory.GetFileSystemEntries($"/proc/{pid}/fd").Length;
            return ParseOpenFilesLimit(File.ReadAllText($"/proc/{pid}/limits")) is { } limit ? (open, limit) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>The soft limit of the 'Max open files' line of /proc/&lt;pid&gt;/limits, or null (no such line, or unlimited). Pure.</summary>
    internal static int? ParseOpenFilesLimit(string limits)
    {
        var m = Regex.Match(limits, @"^Max open files\s+(\d+)\s", RegexOptions.Multiline);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int limit) ? limit : null;
    }

    /// <summary>Null while the program has more than half of its descriptors free, else why the desktop must not be driven. Pure.</summary>
    internal static string? DescriptorProblem(string program, int open, int limit) =>
        open * 2 <= limit ? null
        : $"{program} has {open} of its {limit} file descriptors open: AT-SPI clients leave descriptors open in it for good, and when none is left it aborts, which ends the desktop session. Sign out of the desktop and in again, then run this";

    internal static string Display => displayName ?? Environment.GetEnvironmentVariable("DISPLAY") ?? ":0";

    static (int Code, string Output) Capture(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string a in args) start.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(start)!;
            var err = p.StandardError.ReadToEndAsync();
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(30000)) { p.Kill(true); return (-1, output + "timed out"); }
            return (p.ExitCode, output + err.GetAwaiter().GetResult());
        }
        catch (System.ComponentModel.Win32Exception e) { return (127, $"{file}: {e.Message}"); }
    }

    // ---- windows ----------------------------------------------------------------------------------------------------------------

    /// <summary>The class names the Windows code asks for, as WM_CLASS patterns of this desktop (the terminal and the browser under test).</summary>
    internal static bool ClassMatches(string wanted, string wmClass) => wanted switch
    {
        "CASCADIA_HOSTING_WINDOW_CLASS" => Regex.IsMatch(wmClass, @"^(xfce4-terminal|gnome-terminal-server|org\.gnome\.Terminal|xterm|konsole|mate-terminal|lxterminal)", RegexOptions.IgnoreCase),
        "Chrome_WidgetWin_1" => Regex.IsMatch(wmClass, @"chrom|msedge", RegexOptions.IgnoreCase),
        _ => wmClass == wanted,
    };

    /// <summary>True when a failed wmctrl listing only says the window manager has set no client list, which it does not until the first window exists. Pure.</summary>
    internal static bool NoWindowsYet(string wmctrlOutput) => wmctrlOutput.Contains("Cannot get client list properties");

    /// <summary>True when a failed wmctrl listing says a window was destroyed while it was read (X error BadWindow or BadDrawable): asking again is right. Pure.</summary>
    internal static bool WindowVanishedWhileListing(string wmctrlOutput) => wmctrlOutput.Contains("BadWindow") || wmctrlOutput.Contains("BadDrawable");

    /// <summary>Every top-level window of the desktop session (wmctrl -lGpx); windows of the panel and the desktop (sticky, desktop -1) are left out.</summary>
    internal static List<XWin> All()
    {
        var found = new List<XWin>();
        // a window that closes while wmctrl lists them makes it fail with BadWindow or BadDrawable (the geometry of a window that is gone): the list is asked again (a failure of any other kind is an error)
        int code = 0; string output = "";
        for (int attempt = 0; attempt < 5; attempt++)
        {
            (code, output) = Capture("wmctrl", "-lGpx");
            if (code == 0 || !WindowVanishedWhileListing(output)) break;
            Thread.Sleep(100);
        }
        if (code != 0 && NoWindowsYet(output)) return found;   // a display with no window on it (a new test lane) has no client list at all
        if (code != 0) throw new InvalidOperationException("wmctrl -lGpx failed: " + output.Trim());
        return ParseWindowList(output, FrameExtents);
    }

    /// <summary>The windows of a wmctrl -lGpx listing, with the frame correction; frameExtents gives the extents of a window id. Pure: no process is started here.</summary>
    internal static List<XWin> ParseWindowList(string wmctrlOutput, Func<long, (int L, int R, int T, int B)> frameExtents)
    {
        var found = new List<XWin>();
        foreach (string line in wmctrlOutput.Split('\n'))
        {
            // id desktop pid x y w h class host title (the title may be empty or hold spaces)
            var m = Regex.Match(line, @"^(0x[0-9a-f]+)\s+(-?\d+)\s+(\d+)\s+(-?\d+)\s+(-?\d+)\s+(\d+)\s+(\d+)\s+(\S+)\s+(\S+)\s?(.*)$");
            if (!m.Success || m.Groups[2].Value == "-1") continue;
            int x = int.Parse(m.Groups[4].Value), y = int.Parse(m.Groups[5].Value), w = int.Parse(m.Groups[6].Value), h = int.Parse(m.Groups[7].Value);
            // wmctrl -G reports the client's size and a position that already includes the frame's left and top extents once too often (measured with xwininfo:
            // client at 5,56 with extents 5,5,29,5 is listed at 10,85). The window as Windows' GetWindowRect gives it is the outer frame: client position minus the extents.
            long id = Convert.ToInt64(m.Groups[1].Value, 16);
            var (el, er, et, eb) = frameExtents(id);
            x -= 2 * el; y -= 2 * et; w += el + er; h += et + eb;
            found.Add(new XWin(id, int.Parse(m.Groups[3].Value), m.Groups[8].Value, x, y, x + w, y + h, m.Groups[10].Value));
        }
        return found;
    }

    /// <summary>The window manager's frame around the client (left, right, top, bottom); zeros for a window that draws its own frame.</summary>
    static (int L, int R, int T, int B) FrameExtents(long id)
        => ParseFrameExtents(Capture("xprop", "-id", "0x" + id.ToString("x"), "_NET_FRAME_EXTENTS").Output);

    /// <summary>Left, right, top, bottom of an xprop _NET_FRAME_EXTENTS line; zeros when there is none.</summary>
    internal static (int L, int R, int T, int B) ParseFrameExtents(string xpropOutput)
    {
        var m = Regex.Match(xpropOutput, @"=\s*(\d+),\s*(\d+),\s*(\d+),\s*(\d+)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value)) : (0, 0, 0, 0);
    }

    internal static List<XWin> OfClass(string className) => All().Where(w => ClassMatches(className, w.Class) && !Iconic(w.Id)).ToList();

    internal static List<XWin> Titled(string title) => All().Where(w => w.Title == title && !Iconic(w.Id)).ToList();

    internal static bool Iconic(long id) => Capture("xprop", "-id", "0x" + id.ToString("x"), "_NET_WM_STATE").Output.Contains("_NET_WM_STATE_HIDDEN");

    /// <summary>The work area (the screen without the panel) in pixels: _NET_WORKAREA of the root window.</summary>
    internal static (int Left, int Top, int Right, int Bottom) WorkArea()
    {
        var (code, output) = Capture("xprop", "-root", "_NET_WORKAREA");
        if (code != 0 || ParseWorkArea(output) is not { } area) throw new InvalidOperationException("xprop -root _NET_WORKAREA gave no work area: " + output.Trim());
        return area;
    }

    /// <summary>The first work area (left, top, right, bottom) of an xprop _NET_WORKAREA line, or null.</summary>
    internal static (int Left, int Top, int Right, int Bottom)? ParseWorkArea(string xpropOutput)
    {
        var m = Regex.Match(xpropOutput, @"=\s*(-?\d+),\s*(-?\d+),\s*(\d+),\s*(\d+)");
        if (!m.Success) return null;
        int l = int.Parse(m.Groups[1].Value), t = int.Parse(m.Groups[2].Value);
        return (l, t, l + int.Parse(m.Groups[3].Value), t + int.Parse(m.Groups[4].Value));
    }

    /// <summary>The topmost window that contains the point (the window manager's stacking list, bottom to top), or null.</summary>
    internal static XWin? TopAt(int x, int y)
    {
        var all = All().ToDictionary(w => w.Id);
        var (code, output) = Capture("xprop", "-root", "_NET_CLIENT_LIST_STACKING");
        var ids = Regex.Matches(output, @"0x[0-9a-f]+").Select(m => Convert.ToInt64(m.Value, 16)).Reverse();
        foreach (long id in ids)
            if (all.TryGetValue(id, out var w) && x >= w.Left && x < w.Right && y >= w.Top && y < w.Bottom && !Iconic(id)) return w;
        return null;
    }

    /// <summary>Brings the window to the front (the window manager activates it); null when it is the active window, else why not.</summary>
    internal static string? Focus(long id)
    {
        Capture("wmctrl", "-ia", "0x" + id.ToString("x"));
        for (int i = 0; i < 20; i++)
        {
            if (Active() == id) { Thread.Sleep(500); return null; }
            Thread.Sleep(100);
        }
        return "could not bring the terminal to the front; nothing was sent";
    }

    internal static long Active()
        => ParseActive(Capture("xprop", "-root", "_NET_ACTIVE_WINDOW").Output);

    /// <summary>The window id of an xprop _NET_ACTIVE_WINDOW line, or 0.</summary>
    internal static long ParseActive(string xpropOutput)
    {
        var m = Regex.Match(xpropOutput, @"0x[0-9a-f]+");
        return m.Success ? Convert.ToInt64(m.Value, 16) : 0;
    }

    /// <summary>Minimises every visible application window (the desktop and the panels are not in the list) so a film shows only the test; returns their ids for Restore.</summary>
    internal static List<long> MinimiseOthers()
    {
        RequireDisplay();
        var hidden = new List<long>();
        foreach (var w in All())
        {
            if (w.Title.Length == 0 || w.Class.StartsWith("xfdesktop") || w.Class.StartsWith("xfce4-panel") || Iconic(w.Id)) continue;
            XIconifyWindow(display, (ulong)w.Id, XDefaultScreen(display));
            hidden.Add(w.Id);
        }
        XFlush(display);
        Thread.Sleep(1000);
        return hidden;
    }

    /// <summary>Minimises one window (an owner's terminal that must not stand in the way of the placement checks and the film).</summary>
    internal static void Minimise(long id)
    {
        RequireDisplay();
        XIconifyWindow(display, (ulong)id, XDefaultScreen(display));
        XFlush(display);
    }

    internal static void Restore(IEnumerable<long> ids)
    {
        foreach (long id in ids) Capture("wmctrl", "-ia", "0x" + id.ToString("x"));
    }

    /// <summary>Asks the window to close (the window manager's close request, as the window's close button does).</summary>
    internal static void Close(long id)
    {
        var win = All().FirstOrDefault(w => w.Id == id);
        Capture("wmctrl", "-ic", "0x" + id.ToString("x"));
        // xfce4-terminal asks "Close this window? There are still processes running" (a Warning dialog of the same process) where Windows Terminal closes at once:
        // the harness goes with its window, so when the window is still there after two seconds the terminal process is ended, which is what answering that dialog does.
        for (int i = 0; i < 20; i++) { if (All().All(w => w.Id != id)) return; Thread.Sleep(100); }
        if (win == null || win.Pid <= 0) return;
        // Only a process that has no other window: gnome-terminal's server (and an xfce4-terminal without --disable-server) owns every terminal window of the desktop,
        // the owner's own among them, and ending it would close them all. Such a window is left open and said so; the check that the test's terminals are closed then fails.
        var others = All().Where(w => w.Pid == win.Pid && w.Id != id).Select(w => (w.Id, TransientFor(w.Id))).ToList();
        if (!OwnsOnlyThatWindow(id, others)) { Console.WriteLine($"   the terminal window 0x{id:x} did not close and its process {win.Pid} owns {others.Count} other window(s): the process is not ended"); return; }
        Console.WriteLine($"   the terminal {win.Pid} asked before closing (running processes): it is ended");
        Capture("kill", "-TERM", win.Pid.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>True when the other windows of a window's process are all dialogs of that window (transient for it), so ending the process closes nothing else. Pure.</summary>
    internal static bool OwnsOnlyThatWindow(long window, IEnumerable<(long Id, long TransientFor)> othersOfTheProcess) =>
        othersOfTheProcess.All(other => other.TransientFor == window);

    /// <summary>The window a window is a dialog of (WM_TRANSIENT_FOR), or 0.</summary>
    static long TransientFor(long id) => ParseTransientFor(Capture("xprop", "-id", "0x" + id.ToString("x"), "WM_TRANSIENT_FOR").Output);

    /// <summary>The window id of an xprop WM_TRANSIENT_FOR line, or 0 when the property is not set. Pure.</summary>
    internal static long ParseTransientFor(string xpropOutput)
    {
        var m = Regex.Match(xpropOutput, @"window id # 0x([0-9a-f]+)", RegexOptions.IgnoreCase);
        return m.Success ? long.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0;
    }

    // ---- input ------------------------------------------------------------------------------------------------------------------

    static void RequireDisplay()
    {
        if (display == IntPtr.Zero && Problem() is { } why) throw new InvalidOperationException(why);
    }

    /// <summary>A real left click at a screen pixel: the pointer moves there first so the window under it sees the mouse arrive.</summary>
    internal static void Click(int x, int y)
    {
        RequireDisplay();
        XTestFakeMotionEvent(display, -1, x, y, 0); XFlush(display);
        Thread.Sleep(250);
        XTestFakeButtonEvent(display, 1, 1, 0); XFlush(display);
        Thread.Sleep(120);
        XTestFakeButtonEvent(display, 1, 0, 0); XFlush(display);
        Thread.Sleep(250);
    }

    /// <summary>The X keysym of a Windows virtual-key code the runner presses (Enter, Space, the arrows, Escape, Tab, Backspace), or 0.</summary>
    internal static ulong KeysymOfVirtualKey(byte vk) => vk switch
    {
        0x0D => 0xff0d, 0x20 => 0x20, 0x26 => 0xff52, 0x28 => 0xff54, 0x25 => 0xff51, 0x27 => 0xff53, 0x1B => 0xff1b, 0x09 => 0xff09, 0x08 => 0xff08, _ => 0,
    };

    internal static ulong KeysymOfChar(char c) => c switch { '\n' => 0xff0d, '\t' => 0xff09, _ => c < 0x100 ? c : 0x01000000UL + c };

    static string? Press(ulong keysym, string what)
    {
        uint code = XKeysymToKeycode(display, keysym);
        if (code == 0) return $"no key for {what} on this keyboard layout";
        bool shift = XKeycodeToKeysym(display, code, 0) != keysym;           // the symbol sits on the key's second level
        uint shiftCode = XKeysymToKeycode(display, 0xffe1);
        if (shift) XTestFakeKeyEvent(display, shiftCode, 1, 0);
        XTestFakeKeyEvent(display, code, 1, 0);
        XTestFakeKeyEvent(display, code, 0, 0);
        if (shift) XTestFakeKeyEvent(display, shiftCode, 0, 0);
        XFlush(display);
        return null;
    }

    /// <summary>Types the text key by key (delayMs between keys) into the window that has the focus, then Enter if asked. The window must be the active one for every key.</summary>
    internal static string? Type(long window, string text, int delayMs, bool enter)
    {
        RequireDisplay();
        if (Focus(window) is { } failed) return failed;
        for (int n = 0; n < text.Length; n++)
        {
            if (Active() != window) return $"the terminal lost the focus after '{text[..n]}'";
            if (Press(KeysymOfChar(text[n]), $"'{text[n]}'") is { } nokey) return nokey;
            Thread.Sleep(delayMs);
        }
        if (enter) { Thread.Sleep(300); return Press(0xff0d, "Enter"); }
        return null;
    }

    /// <summary>Presses the keys (Windows virtual-key codes) in the window after bringing it to the front.</summary>
    /// <summary>Presses one key (a virtual-key code) with Shift held, in the window after focusing it; null when pressed, else why not.</summary>
    internal static string? ShiftKey(long window, byte key)
    {
        RequireDisplay();
        if (Focus(window) is { } failed) return failed;
        ulong sym = KeysymOfVirtualKey(key);
        if (sym == 0) return $"virtual key 0x{key:x2} has no X key in the runner's table";
        uint code = XKeysymToKeycode(display, sym), shiftCode = XKeysymToKeycode(display, 0xffe1);
        if (code == 0 || shiftCode == 0) return $"no key for virtual key 0x{key:x2} or Shift on this keyboard layout";
        XTestFakeKeyEvent(display, shiftCode, 1, 0);
        XTestFakeKeyEvent(display, code, 1, 0);
        XTestFakeKeyEvent(display, code, 0, 0);
        XTestFakeKeyEvent(display, shiftCode, 0, 0);
        XFlush(display);
        Thread.Sleep(250);
        return null;
    }

    internal static string? Keys(long window, byte[] keys)
    {
        RequireDisplay();
        if (Focus(window) is { } failed) return failed;
        foreach (byte k in keys)
        {
            ulong sym = KeysymOfVirtualKey(k);
            if (sym == 0) return $"virtual key 0x{k:x2} has no X key in the runner's table";
            if (Press(sym, $"virtual key 0x{k:x2}") is { } nokey) return nokey;
            Thread.Sleep(250);
        }
        return null;
    }

    // ---- the terminal's text ----------------------------------------------------------------------------------------------------

    // One reader for the whole run, not one a read: every AT-SPI client that connects leaves three process descriptors (pidfd) open for good in each GTK program of the
    // desktop (measured on aishpc 2026-12-24, at-spi2-core 2.60.4, libdbus 1.16.2: xfce4-session, xfce4-panel and xfdesktop each +3 a client, also after the client ended).
    // A python3 process a read filled the 1024 descriptors of xfce4-session within one run of a group; its next icon load then failed and libwnck aborted the session
    // (xutils.c default_icon_at_size), which closed the desktop. The reader answers a line 'pid TAB base64(title)' with a line base64(text).
    const string TextScript = @"
import sys, base64, gi
gi.require_version('Atspi', '2.0')
from gi.repository import Atspi, GLib
def texts(node, out, depth=0):
    if depth > 12: return
    try:
        if node.get_role_name() == 'terminal':
            out.append(Atspi.Text.get_text(node, 0, Atspi.Text.get_character_count(node)))
            return
        for i in range(node.get_child_count()):
            texts(node.get_child_at_index(i), out, depth + 1)
    except Exception:
        pass
def read(pid, title):
    # the reader lives across reads: take in what changed on the desktop since the last one (programs that came and went), and keep nothing cached
    context = GLib.MainContext.default()
    while context.iteration(False): pass
    desktop = Atspi.get_desktop(0)
    desktop.clear_cache()
    out = []
    for i in range(desktop.get_child_count()):
        app = desktop.get_child_at_index(i)
        try: same = app.get_process_id() == pid
        except Exception: same = False
        try: windows = [app.get_child_at_index(j) for j in range(app.get_child_count())]
        except Exception: windows = []
        titled = []
        for w in windows:
            try:
                if w.get_name() == title: titled.append(w)
            except Exception: pass
        # a terminal server (gnome-terminal) owns several windows, the owner's own among them: only the window with the title is read, never the others.
        # A program with one window is read whole when the process is the one asked for (its accessible name need not be the window's title).
        if titled:
            for w in titled: texts(w, out)
        elif same and len(windows) <= 1:
            texts(app, out)
    return '\n'.join(out)
for line in sys.stdin:
    pid, _, title = line.rstrip('\n').partition('\t')
    try: text = read(int(pid), base64.b64decode(title).decode('utf-8'))
    except Exception: text = ''
    sys.stdout.write(base64.b64encode(text.encode('utf-8')).decode('ascii') + '\n')
    sys.stdout.flush()
";

    /// <summary>The most readers one run may start: each start costs every GTK program of the desktop three descriptors for good, so a reader that keeps failing must stop the run, not the desktop.</summary>
    internal const int TextReaderStarts = 20;

    static readonly object textReaderLock = new();
    static Process? textReader;
    static int textReaderStarted;

    /// <summary>The request line of the reader for a terminal of the process with the title (base64, so a tab or a line end in a title cannot break the line). Pure.</summary>
    internal static string TextRequest(int pid, string title) =>
        pid.ToString(CultureInfo.InvariantCulture) + "\t" + Convert.ToBase64String(Encoding.UTF8.GetBytes(title)) + "\n";

    /// <summary>The text of a reply line of the reader, or null when the line is not one (the reader ended, or wrote something else). Pure.</summary>
    internal static string? TextReply(string? line)
    {
        if (line == null) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(line.Trim())); }
        catch (FormatException) { return null; }
    }

    static Process StartTextReader()
    {
        if (++textReaderStarted > TextReaderStarts)
            throw new InvalidOperationException($"the AT-SPI reader of the terminal's text ended or hung {TextReaderStarts} times in this run; no further one is started, since each start leaves descriptors open in the desktop's programs");
        string script = Path.Combine(Path.GetTempPath(), "arshutools-terminal-text.py");
        File.WriteAllText(script, TextScript);
        var start = new ProcessStartInfo("python3") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
        start.ArgumentList.Add(script);
        var reader = Process.Start(start)!;
        reader.ErrorDataReceived += (_, _) => { };
        reader.BeginErrorReadLine();
        return reader;
    }

    /// <summary>The text on the terminal window's screen and in its scrollback, read through AT-SPI (empty when it cannot be read).</summary>
    internal static string TerminalText(long window)
    {
        var win = All().FirstOrDefault(w => w.Id == window);
        if (win == null) return "";
        lock (textReaderLock)
        {
            if (textReader == null || textReader.HasExited) { textReader?.Dispose(); textReader = StartTextReader(); }
            try
            {
                textReader.StandardInput.Write(TextRequest(win.Pid, win.Title));
                textReader.StandardInput.Flush();
                var reply = textReader.StandardOutput.ReadLineAsync();
                if (reply.Wait(30000) && TextReply(reply.Result) is { } text) return text;
            }
            catch (IOException) { }
            // no answer within 30 s, or the reader ended: this read gives nothing, as before, and the next one starts a new reader (counted in StartTextReader)
            try { textReader.Kill(true); } catch (InvalidOperationException) { }
            textReader.Dispose();
            textReader = null;
            return "";
        }
    }

    /// <summary>The rows of the test terminal: the longest text a scenario judges must be on the screen whole, with the typed command, an error line above it and the prompt below.</summary>
    internal const int TerminalRows = 120;
    internal const int TerminalColumns = 200;

    /// <summary>The arguments a terminal of the test is opened with. Pure.</summary>
    internal static string[] TerminalArguments(string terminal, string folder) => terminal switch
    {
        // A VTE terminal hands AT-SPI only the rows on its screen, where Windows Terminal's UI Automation also gives the scrollback, so the window has to hold the
        // whole of a long usage text: its first line and the error line above it are judged. The published launcher's usage is 103 rows at 200 columns (2026-12-24;
        // at 75 rows T9, T11 and T12 failed). Zoomed out four steps a row is 10.3 pixels on the aishpc xrdp desktop (12.4 at three steps, measured on 2560x1600),
        // so 120 rows are about 1270 pixels with the frame and fit its 1546-pixel work area. A text longer than the screen would still be cut at the top and fail its wait, never pass.
        "xfce4-terminal" => new[] { "--disable-server", "--working-directory=" + folder, "--zoom=-4", $"--geometry={TerminalColumns}x{TerminalRows}" },
        "gnome-terminal" => new[] { "--working-directory=" + folder },
        _ => Array.Empty<string>(),
    };

    /// <summary>A terminal window of its own in the folder, the way a user opens one; null when it was started, else why not. The window is found afterwards as a new terminal.</summary>
    internal static string? OpenTerminal(string folder)
    {
        foreach (string terminal in new[] { "xfce4-terminal", "gnome-terminal", "xterm" })
        {
            if (Capture("which", terminal).Code != 0) continue;
            var start = new ProcessStartInfo(terminal) { UseShellExecute = false, WorkingDirectory = folder };
            foreach (string argument in TerminalArguments(terminal, folder)) start.ArgumentList.Add(argument);
            try { Process.Start(start)?.Dispose(); return null; }
            catch (System.ComponentModel.Win32Exception e) { return $"{terminal} did not start: {e.Message}"; }
        }
        return "no terminal (xfce4-terminal, gnome-terminal or xterm) is installed";
    }

    // ---- the screen -------------------------------------------------------------------------------------------------------------

    /// <summary>The ffmpeg input arguments that grab the desktop (x11grab here, gdigrab on Windows), with an optional frame rate.</summary>
    internal static string[] GrabInput(int framerate = 0) =>
        (framerate > 0 ? new[] { "-f", "x11grab", "-framerate", framerate.ToString(CultureInfo.InvariantCulture), "-i", Display } : new[] { "-f", "x11grab", "-i", Display });

    // ---- leftovers --------------------------------------------------------------------------------------------------------------

    /// <summary>One line of ps -eo pid=,ppid=,comm=,args=.</summary>
    internal static bool ParsePsLine(string line, out int pid, out int ppid, out string name, out string args)
    {
        pid = ppid = 0; name = args = "";
        var m = Regex.Match(line, @"^\s*(\d+)\s+(\d+)\s+(\S+)\s+(.*)$");
        if (!m.Success) return false;
        pid = int.Parse(m.Groups[1].Value); ppid = int.Parse(m.Groups[2].Value);
        name = m.Groups[3].Value; args = m.Groups[4].Value;
        return true;
    }

    /// <summary>Whether a process (command name, arguments) is the Arshu browser or an Arshu tool's dotnet/node process.</summary>
    internal static bool IsLeftover(string name, string args)
    {
        bool browser = Regex.IsMatch(name, @"chrom|msedge", RegexOptions.IgnoreCase) && args.Contains("remote-debugging-port=9222") && args.Contains(".arshu");
        bool tool = Regex.IsMatch(name, @"^(dotnet|node)$") && Regex.IsMatch(args, @"runArshu(Launcher|Host|Session|Editor)|ArshuToolsDeploy");
        return browser || tool;
    }

    /// <summary>The processes an Arshu test leaves behind: the Arshu browser (--remote-debugging-port=9222, a .arshu profile) and the dotnet and node processes of an Arshu tool.</summary>
    internal static bool Cleanup(bool end)
    {
        var (code, output) = Capture("ps", "-eo", "pid=,ppid=,comm=,args=");
        if (code != 0) { Console.WriteLine("   cleanup: ps failed: " + output.Trim()); return false; }
        int me = Environment.ProcessId, count = 0;
        var parents = new Dictionary<int, int>();
        var found = new List<(int Pid, string Line)>();
        foreach (string line in output.Split('\n'))
        {
            if (!ParsePsLine(line, out int pid, out int ppid, out string name, out string args)) continue;
            parents[pid] = ppid;
            if (pid == me || args.Contains("runToolsLocal")) continue;
            if (IsLeftover(name, args)) found.Add((pid, $"{pid} {name} {(args.Length > 110 ? args[..110] : args)}"));
        }
        foreach (var (pid, line) in found) { Console.WriteLine("   cleanup: " + line); count++; }
        if (end)
            foreach (var (pid, _) in found)
            {
                var tree = new List<int> { pid };
                for (int i = 0; i < tree.Count; i++) tree.AddRange(parents.Where(p => p.Value == tree[i]).Select(p => p.Key));
                foreach (int victim in Enumerable.Reverse(tree)) Capture("kill", "-9", victim.ToString(CultureInfo.InvariantCulture));
            }
        Console.WriteLine($"   cleanup: count={count}");
        return true;
    }
}

/// <summary>
/// The macOS side of the desktop helpers of runToolsLocal, the counterpart of LinuxDesk and of its Win32 calls: the window list and its geometry (Core Graphics
/// through JavaScript for Automation, which ships with macOS), the terminal (Terminal.app through AppleScript: its windows, text, focus and close), real keys
/// (System Events) and mouse clicks (CGEvent), the work area (NSScreen) and the screen capture (ffmpeg avfoundation). It needs no program that macOS does not
/// bring, except ffmpeg. Three permissions are asked of the user ONCE on the machine's own desktop and cannot be answered over ssh: Accessibility (keys and
/// clicks), Automation (Terminal and System Events) and Screen Recording (the capture, and other programs' window titles). Nothing here hides an error: a missing
/// permission or tool is reported by name, with where it is granted.
/// Window ids: the ids of Terminal.app's windows are its own AppleScript ids plus TerminalTag (they are what every terminal action needs, and they do not clash
/// with Core Graphics window numbers); the ids of all other windows are Core Graphics window numbers. A window is the shared record LinuxDesk.XWin
/// (id, pid, class = the owner's name, geometry in points, title). The display must be at scale 1 (points are pixels): the capture crops by window coordinates.
/// </summary>
static class MacDesk
{
    /// <summary>Added to the id of a Terminal.app window so it cannot be taken for a Core Graphics window number.</summary>
    internal const long TerminalTag = 1L << 40;

    static bool ready;

    // ---- running scripts --------------------------------------------------------------------------------------------------------

    static (int Code, string Output, string Error) Run(string file, int seconds, params string[] args)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string a in args) start.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(start)!;
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(seconds * 1000)) { p.Kill(true); return (-1, output.GetAwaiter().GetResult(), "timed out after " + seconds + " s"); }
            return (p.ExitCode, output.GetAwaiter().GetResult(), err.GetAwaiter().GetResult());
        }
        catch (System.ComponentModel.Win32Exception e) { return (127, "", $"{file}: {e.Message}"); }
    }

    /// <summary>Runs an AppleScript (on run argv) or a JavaScript for Automation script (function run(argv)); the script's result is the output. A failure throws with osascript's message.</summary>
    static string Osa(bool javascript, string name, string script, int seconds, params string[] args)
    {
        string file = Path.Combine(Path.GetTempPath(), "arshutools-mac-" + name + (javascript ? ".js" : ".applescript"));
        if (!File.Exists(file) || File.ReadAllText(file) != script) File.WriteAllText(file, script);
        var all = javascript ? new[] { "-l", "JavaScript", file } : new[] { file };
        var (code, output, error) = Run("osascript", seconds, all.Concat(args).ToArray());
        if (code != 0) throw new InvalidOperationException($"osascript {name} failed (exit {code}): {error.Trim()}");
        return output.TrimEnd('\n');
    }

    // ---- the scripts ------------------------------------------------------------------------------------------------------------

    const string WindowsScript = @"
function run(argv) {
  ObjC.import('CoreGraphics');
  const all = ObjC.deepUnwrap(ObjC.castRefToObject($.CGWindowListCopyWindowInfo($.kCGWindowListOptionAll | $.kCGWindowListExcludeDesktopElements, 0)));
  const out = [];
  for (const w of all) {
    if (w.kCGWindowLayer !== 0) continue;
    const b = w.kCGWindowBounds;
    if (b.Width < 40 || b.Height < 40) continue;
    out.push([w.kCGWindowNumber, w.kCGWindowOwnerPID, w.kCGWindowOwnerName, w.kCGWindowIsOnscreen ? 1 : 0, Math.round(b.X), Math.round(b.Y), Math.round(b.Width), Math.round(b.Height), (w.kCGWindowName || '').replace(/[\t\n]/g, ' ')].join('\t'));
  }
  return out.join('\n');
}";

    const string PermissionsScript = @"
function run(argv) {
  ObjC.import('ApplicationServices'); ObjC.import('CoreGraphics'); ObjC.import('AppKit');
  ObjC.bindFunction('CGPreflightScreenCaptureAccess', ['bool', []]);
  return [$.AXIsProcessTrusted() ? 1 : 0, $.CGPreflightScreenCaptureAccess() ? 1 : 0, $.NSScreen.screens.objectAtIndex(0).backingScaleFactor].join('\t');
}";

    const string LockedScript = @"
function run(argv) {
  ObjC.import('CoreGraphics');
  const d = ObjC.deepUnwrap(ObjC.castRefToObject($.CGSessionCopyCurrentDictionary()));
  return d && d.CGSSessionScreenIsLocked ? '1' : '0';
}";

    const string WorkAreaScript = @"
function run(argv) {
  ObjC.import('AppKit');
  const s = $.NSScreen.screens.objectAtIndex(0), f = s.frame, v = s.visibleFrame;
  const top = f.size.height - (v.origin.y + v.size.height);
  return [Math.round(v.origin.x), Math.round(top), Math.round(v.origin.x + v.size.width), Math.round(top + v.size.height)].join('\t');
}";

    const string ClickScript = @"
function run(argv) {
  ObjC.import('CoreGraphics');
  const app = Application.currentApplication(); app.includeStandardAdditions = true;
  const p = { x: +argv[0], y: +argv[1] };
  const post = (type) => $.CGEventPost($.kCGHIDEventTap, $.CGEventCreateMouseEvent(null, type, p, $.kCGMouseButtonLeft));
  post($.kCGEventMouseMoved); app.delay(0.25);
  post($.kCGEventLeftMouseDown); app.delay(0.12);
  post($.kCGEventLeftMouseUp); app.delay(0.25);
  return '';
}";

    const string TerminalListScript = @"
on run argv
  if not (application ""Terminal"" is running) then return """"
  set tb to character id 9
  tell application ""System Events"" to set tpid to unix id of process ""Terminal""
  set out to ""PID"" & tb & tpid & linefeed
  tell application ""Terminal""
    repeat with w in windows
      -- Terminal keeps the object of a window that is already closed (no tab, not on the screen): it is not a window
      set t to missing value
      try
        set t to selected tab of w
      end try
      if t is not missing value then
      set b to bounds of w
      set out to out & (id of w) & tb & (miniaturized of w) & tb & (item 1 of b) & tb & (item 2 of b) & tb & (item 3 of b) & tb & (item 4 of b) & tb & (name of w) & linefeed
      end if
    end repeat
  end tell
  return out
end run";

    const string ActiveScript = @"
on run argv
  tell application ""System Events"" to set p to name of first process whose frontmost is true
  if p is not ""Terminal"" then return 0
  tell application ""Terminal"" to return id of front window
end run";

    const string FocusScript = @"
on run argv
  set wid to (item 1 of argv) as integer
  tell application ""Terminal""
    activate
    set miniaturized of window id wid to false
    set index of window id wid to 1
  end tell
end run";

    const string TypeScript = @"
on run argv
  set wid to (item 1 of argv) as integer
  set txt to item 2 of argv
  set gap to ((item 3 of argv) as integer) / 1000
  set n to 0
  repeat with ch in characters of txt
    tell application ""System Events"" to set p to name of first process whose frontmost is true
    tell application ""Terminal"" to set fw to id of front window
    if p is not ""Terminal"" or fw is not wid then return ""LOST "" & n
    set c to ch as text
    tell application ""System Events""
      if c is (ASCII character 10) then
        key code 36
      else if c is (ASCII character 9) then
        key code 48
      else
        keystroke c
      end if
    end tell
    set n to n + 1
    delay gap
  end repeat
  if (item 4 of argv) is ""1"" then
    delay 0.3
    tell application ""System Events"" to key code 36
  end if
  return """"
end run";

    const string KeyScript = @"
on run argv
  tell application ""System Events"" to key code ((item 1 of argv) as integer)
end run";

    const string ShiftKeyScript = @"
on run argv
  tell application ""System Events"" to key code ((item 1 of argv) as integer) using shift down
end run";

    const string TextScript = @"
on run argv
  tell application ""Terminal"" to return history of selected tab of window id ((item 1 of argv) as integer)
end run";

    const string TtyScript = @"
on run argv
  tell application ""Terminal"" to return tty of selected tab of window id ((item 1 of argv) as integer)
end run";

    const string CloseScript = @"
on run argv
  tell application ""Terminal"" to close window id ((item 1 of argv) as integer) saving no
end run";

    const string MiniaturiseScript = @"
on run argv
  tell application ""Terminal"" to set miniaturized of window id ((item 1 of argv) as integer) to (item 2 of argv is ""1"")
end run";

    const string OpenTerminalScript = @"
on run argv
  set cmd to ""cd "" & quoted form of (item 1 of argv)
  set wasRunning to application ""Terminal"" is running
  tell application ""Terminal""
    activate
    if wasRunning or (count of windows) is 0 then
      do script cmd
    else
      do script cmd in front window
    end if
    set bounds of front window to {60, 80, 1380, 900}
  end tell
end run";

    const string HideScript = @"
on run argv
  set out to """"
  tell application ""System Events""
    -- the list is taken once: looped over directly, the filter is asked again at every step and has lost the processes already hidden
    set shown to (processes whose background only is false and visible is true)
    repeat with p in shown
      set n to name of p
      if n is not in {""Finder"", ""Terminal"", ""SystemUIServer""} then
        set visible of p to false
        set out to out & (unix id of p) & linefeed
      end if
    end repeat
  end tell
  return out
end run";

    const string UnhideScript = @"
on run argv
  tell application ""System Events""
    repeat with a in argv
      try
        set visible of (first process whose unix id is (a as integer)) to true
      end try
    end repeat
  end tell
end run";

    // ---- readiness ----------------------------------------------------------------------------------------------------------------

    /// <summary>Null when the desktop can be driven (the tools exist, the three permissions are granted, the display is at scale 1), else why not.</summary>
    internal static string? Problem()
    {
        if (ready) return null;
        if (!OperatingSystem.IsMacOS()) return "not macOS";
        foreach (string tool in new[] { "osascript", "ffmpeg" })
            if (Run("which", 10, tool).Code != 0) return tool == "ffmpeg" ? "ffmpeg is not installed (brew install ffmpeg)" : $"{tool} is not available";
        string perms;
        try { perms = Osa(true, "permissions", PermissionsScript, 30); }
        catch (InvalidOperationException e) { return "the permissions cannot be read: " + e.Message; }
        var (accessibility, screen, scale) = ParsePermissions(perms);
        if (!accessibility) return "Accessibility is not granted to the program that runs this runner (over ssh: /usr/libexec/sshd-keygen-wrapper; System Settings > Privacy & Security > Accessibility, + then Cmd+Shift+G to type the path), granted once on the machine's desktop: keys and clicks cannot be sent";
        if (!screen) return "Screen Recording is not granted to the program that runs this runner (over ssh: /usr/libexec/sshd-keygen-wrapper; System Settings > Privacy & Security > Screen & System Audio Recording), granted once on the machine's desktop: the capture and the windows' titles are not available";
        if (scale != 1) return $"the main display is at scale {scale.ToString(CultureInfo.InvariantCulture)}: the capture crops by window coordinates, which this backend only supports at scale 1";
        try { if (Osa(true, "locked", LockedScript, 30) == "1") return "the console is locked (the lock screen takes the keys and hides every window): unlock it on the machine's desktop, and set System Settings > Lock Screen > 'Require password after screen saver begins or display is turned off' to Never for the test run"; }
        catch (InvalidOperationException e) { return "the lock state cannot be read: " + e.Message; }
        try { Osa(false, "terminal-list", TerminalListScript, 30); Osa(false, "active", ActiveScript, 30); }
        catch (InvalidOperationException e) { return "Automation of Terminal and System Events is not granted to the program that runs this runner (over ssh: sshd-keygen-wrapper, its Terminal switch under System Settings > Privacy & Security > Automation), granted once on the machine's desktop: " + e.Message; }
        KeepAwake();
        ready = true;
        return null;
    }

    /// <summary>
    /// A display that went to sleep captures as black, and a locked console draws nothing: the display is woken (declaring user activity) and held awake for as long as this
    /// process lives (caffeinate -w), so a long run is not filmed black. A failure to start caffeinate is reported by Problem, never ignored.
    /// </summary>
    static void KeepAwake()
    {
        Run("caffeinate", 15, "-u", "-t", "3");
        var start = new ProcessStartInfo("caffeinate") { UseShellExecute = false };
        foreach (string a in new[] { "-d", "-i", "-w", Environment.ProcessId.ToString(CultureInfo.InvariantCulture) }) start.ArgumentList.Add(a);
        Process.Start(start)?.Dispose();
    }

    /// <summary>Accessibility, Screen Recording and the main display's scale from the permissions script's line "ax screen scale".</summary>
    internal static (bool Accessibility, bool ScreenRecording, double Scale) ParsePermissions(string line)
    {
        string[] f = line.Trim().Split('\t');
        if (f.Length != 3 || !double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double scale)) return (false, false, 0);
        return (f[0] == "1", f[1] == "1", scale);
    }

    static void Require()
    {
        if (!ready && Problem() is { } why) throw new InvalidOperationException(why);
    }

    // ---- windows ----------------------------------------------------------------------------------------------------------------

    /// <summary>The class names the Windows code asks for, as the owner names of this desktop (the terminal and the browser under test).</summary>
    internal static bool ClassMatches(string wanted, string owner) => wanted switch
    {
        "CASCADIA_HOSTING_WINDOW_CLASS" => owner is "Terminal" or "iTerm2",
        "Chrome_WidgetWin_1" => Regex.IsMatch(owner, @"Chrom|Edge|Brave", RegexOptions.IgnoreCase),
        _ => owner == wanted,
    };

    /// <summary>A window of the Core Graphics list: the record, and whether it is on the screen (a minimised window or one of another space is not).</summary>
    internal sealed record Listed(LinuxDesk.XWin Window, bool OnScreen);

    /// <summary>The windows of the windows script's lines (number, pid, owner, on screen, x, y, width, height, title), front to back. Pure.</summary>
    internal static List<Listed> ParseWindows(string text)
    {
        var found = new List<Listed>();
        foreach (string line in text.Split('\n'))
        {
            string[] f = line.TrimEnd('\r').Split('\t');
            if (f.Length < 9 || !long.TryParse(f[0], out long id) || !int.TryParse(f[1], out int pid)) continue;
            int x = int.Parse(f[4], CultureInfo.InvariantCulture), y = int.Parse(f[5], CultureInfo.InvariantCulture), w = int.Parse(f[6], CultureInfo.InvariantCulture), h = int.Parse(f[7], CultureInfo.InvariantCulture);
            found.Add(new Listed(new LinuxDesk.XWin(id, pid, f[2], x, y, x + w, y + h, string.Join("\t", f.Skip(8))), f[3] == "1"));
        }
        return found;
    }

    /// <summary>The Terminal.app windows of the terminal list script's lines (id, miniaturized, left, top, right, bottom, name); pid is Terminal's process. Pure.</summary>
    internal static List<Listed> ParseTerminals(string text, int terminalPid)
    {
        var found = new List<Listed>();
        foreach (string line in text.Split('\n'))
        {
            string[] f = line.TrimEnd('\r').Split('\t');
            if (f.Length < 7 || !long.TryParse(f[0], out long id)) continue;
            found.Add(new Listed(new LinuxDesk.XWin(TerminalTag + id, terminalPid, "Terminal", int.Parse(f[2], CultureInfo.InvariantCulture), int.Parse(f[3], CultureInfo.InvariantCulture),
                int.Parse(f[4], CultureInfo.InvariantCulture), int.Parse(f[5], CultureInfo.InvariantCulture), string.Join("\t", f.Skip(6))), f[1] != "true"));
        }
        return found;
    }

    /// <summary>The process id on the terminal list script's first line ("PID", tab, number), or 0. Pure.</summary>
    internal static int ParseTerminalPid(string text)
    {
        var m = Regex.Match(text, @"^PID\t(\d+)", RegexOptions.Multiline);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    /// <summary>Every window of the desktop, front to back, with its on-screen flag: Terminal.app's from AppleScript (their ids are the terminal's own), the rest from Core Graphics.</summary>
    static List<Listed> Snapshot()
    {
        Require();
        var others = ParseWindows(Osa(true, "windows", WindowsScript, 30)).Where(l => l.Window.Class != "Terminal").ToList();
        string terminalText = Osa(false, "terminal-list", TerminalListScript, 30);
        var terminals = ParseTerminals(terminalText, ParseTerminalPid(terminalText));
        return terminals.Concat(others).ToList();
    }

    internal static List<LinuxDesk.XWin> All() => Snapshot().Select(l => l.Window).ToList();

    /// <summary>The windows of a class including the minimised ones (OfClass lists only those on screen): a dead terminal that was minimised stays in the Dock for ever unless it is looked for here.</summary>
    internal static List<LinuxDesk.XWin> AllOfClass(string className) => Snapshot().Where(l => ClassMatches(className, l.Window.Class)).Select(l => l.Window).ToList();

    internal static List<LinuxDesk.XWin> OfClass(string className) => Snapshot().Where(l => l.OnScreen && ClassMatches(className, l.Window.Class)).Select(l => l.Window).ToList();

    internal static List<LinuxDesk.XWin> Titled(string title) => Snapshot().Where(l => l.OnScreen && l.Window.Title == title).Select(l => l.Window).ToList();

    internal static bool Iconic(long id) => Snapshot().FirstOrDefault(l => l.Window.Id == id) is { OnScreen: false };

    /// <summary>The work area (the screen without the menu bar and the Dock) in points: left, top, right, bottom.</summary>
    internal static (int Left, int Top, int Right, int Bottom) WorkArea()
    {
        Require();
        string[] f = Osa(true, "workarea", WorkAreaScript, 30).Split('\t');
        if (f.Length != 4) throw new InvalidOperationException("the work area script gave: " + string.Join(" ", f));
        return (int.Parse(f[0], CultureInfo.InvariantCulture), int.Parse(f[1], CultureInfo.InvariantCulture), int.Parse(f[2], CultureInfo.InvariantCulture), int.Parse(f[3], CultureInfo.InvariantCulture));
    }

    /// <summary>The topmost window that contains the point (Core Graphics lists front to back), or null; a Terminal.app window comes back as its terminal record.</summary>
    internal static LinuxDesk.XWin? TopAt(int x, int y)
    {
        var list = Snapshot();
        foreach (var l in list.Where(l => l.OnScreen))
        {
            var w = l.Window;
            if (x < w.Left || x >= w.Right || y < w.Top || y >= w.Bottom) continue;
            return list.FirstOrDefault(t => t.Window.Id >= TerminalTag && t.Window.Left == w.Left && t.Window.Top == w.Top && t.Window.Right == w.Right && t.Window.Bottom == w.Bottom
                && w.Class == "Terminal")?.Window ?? w;
        }
        return null;
    }

    /// <summary>Brings the Terminal window to the front; null when it is the front window, else why not.</summary>
    internal static string? Focus(long id)
    {
        Require();
        if (id < TerminalTag) return "the runner only brings Terminal windows to the front; nothing was sent";
        Osa(false, "focus", FocusScript, 30, (id - TerminalTag).ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < 20; i++)
        {
            if (Active() == id) { Thread.Sleep(500); return null; }
            Thread.Sleep(100);
        }
        return "could not bring the terminal to the front; nothing was sent";
    }

    /// <summary>The id of the front window when Terminal is the front application, else 0.</summary>
    internal static long Active()
    {
        long id = long.TryParse(Osa(false, "active", ActiveScript, 30), out long n) ? n : 0;
        return id == 0 ? 0 : TerminalTag + id;
    }

    /// <summary>Hides every other visible application (the Finder and the Terminal stay) so a film shows only the test; returns their process ids for Restore.</summary>
    internal static List<long> MinimiseOthers()
    {
        Require();
        var ids = Osa(false, "hide", HideScript, 60).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
        Thread.Sleep(1000);
        return ids.Select(long.Parse).ToList();
    }

    internal static void Restore(IEnumerable<long> pids)
    {
        var all = pids.Select(p => p.ToString(CultureInfo.InvariantCulture)).ToArray();
        if (all.Length > 0) Osa(false, "unhide", UnhideScript, 60, all);
    }

    /// <summary>Minimises a Terminal window (the owner's own are minimised, not closed).</summary>
    internal static void Minimise(long id)
    {
        if (id >= TerminalTag) Osa(false, "miniaturise", MiniaturiseScript, 30, (id - TerminalTag).ToString(CultureInfo.InvariantCulture), "1");
    }

    /// <summary>
    /// True when a Terminal window has nothing running in it any more: its tab is gone, or no process is left on its tty (a finished .command window of a gate run that Terminal keeps open).
    /// Such a window is of no use to anyone and is closed, where a window with a live shell (the owner's own) is only minimised.
    /// </summary>
    internal static bool Finished(long id)
    {
        if (id < TerminalTag) return false;
        string tty;
        try { tty = Osa(false, "tty", TtyScript, 30, (id - TerminalTag).ToString(CultureInfo.InvariantCulture)).Trim(); }
        catch (InvalidOperationException e) when (e.Message.Contains("selected tab")) { return true; }
        if (!tty.StartsWith("/dev/")) return false;
        return Run("ps", 10, "-t", tty[5..], "-o", "pid=").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).All(x => x.Trim().Length == 0);
    }

    /// <summary>Closes a Terminal window the way a person does. Processes still running in it would make Terminal ask; the processes of its tty are ended first (the harness goes with its window).</summary>
    internal static void Close(long id)
    {
        Require();
        if (id < TerminalTag) throw new InvalidOperationException("the runner only closes Terminal windows");
        string number = (id - TerminalTag).ToString(CultureInfo.InvariantCulture);
        // a window whose tab is already gone (its shell ended and Terminal is closing it) has no tty: it only needs the close
        string tty = "";
        try { tty = Osa(false, "tty", TtyScript, 30, number).Trim(); }
        catch (InvalidOperationException e) when (e.Message.Contains("selected tab")) { }
        if (tty.StartsWith("/dev/"))
            foreach (string pid in Run("ps", 10, "-t", tty[5..], "-o", "pid=").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()))
                Run("kill", 10, "-9", pid);
        Thread.Sleep(500);
        if (All().Any(w => w.Id == id)) Osa(false, "close", CloseScript, 30, number);
        for (int i = 0; i < 20; i++) { if (All().All(w => w.Id != id)) return; Thread.Sleep(100); }
        Console.WriteLine($"   the terminal window {number} did not close after its processes were ended");
    }

    // ---- input ------------------------------------------------------------------------------------------------------------------

    /// <summary>A real left click at a screen point: the pointer moves there first so the window under it sees the mouse arrive.</summary>
    internal static void Click(int x, int y)
    {
        Require();
        Osa(true, "click", ClickScript, 30, x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The macOS key code of a Windows virtual-key code the runner presses (Enter, Space, the arrows, Escape, Tab, Backspace), or -1.</summary>
    internal static int KeyCodeOfVirtualKey(byte vk) => vk switch
    {
        0x0D => 36, 0x20 => 49, 0x26 => 126, 0x28 => 125, 0x25 => 123, 0x27 => 124, 0x1B => 53, 0x09 => 48, 0x08 => 51, _ => -1,
    };

    /// <summary>Types the text key by key (delayMs between keys) into the Terminal window after bringing it to the front, then Enter if asked. Typing stops when the window loses the front.</summary>
    internal static string? Type(long window, string text, int delayMs, bool enter)
    {
        Require();
        if (Focus(window) is { } failed) return failed;
        if (text.Length == 0 && !enter) return null;
        int seconds = 30 + text.Length * (delayMs + 500) / 1000;
        string result = Osa(false, "type", TypeScript, seconds, (window - TerminalTag).ToString(CultureInfo.InvariantCulture), text, delayMs.ToString(CultureInfo.InvariantCulture), enter ? "1" : "0");
        return LostFocus(result, text);
    }

    /// <summary>The failure of the type script's result ("LOST n" after n keys), or null.</summary>
    internal static string? LostFocus(string result, string text)
        => result.StartsWith("LOST ") && int.TryParse(result[5..], out int n) ? $"the terminal lost the focus after '{text[..Math.Min(n, text.Length)]}'" : null;

    /// <summary>Presses the keys (Windows virtual-key codes) in the Terminal window after bringing it to the front.</summary>
    /// <summary>Presses one key (a virtual-key code) with Shift held, in the window after focusing it; null when pressed, else why not.</summary>
    internal static string? ShiftKey(long window, byte key)
    {
        Require();
        if (Focus(window) is { } failed) return failed;
        int code = KeyCodeOfVirtualKey(key);
        if (code < 0) return $"virtual key 0x{key:x2} has no Mac key code in the runner's table";
        Osa(false, "shiftkey", ShiftKeyScript, 30, code.ToString(CultureInfo.InvariantCulture));
        Thread.Sleep(250);
        return null;
    }

    internal static string? Keys(long window, byte[] keys)
    {
        Require();
        if (Focus(window) is { } failed) return failed;
        foreach (byte k in keys)
        {
            int code = KeyCodeOfVirtualKey(k);
            if (code < 0) return $"virtual key 0x{k:x2} has no Mac key code in the runner's table";
            Osa(false, "key", KeyScript, 30, code.ToString(CultureInfo.InvariantCulture));
            Thread.Sleep(250);
        }
        return null;
    }

    // ---- the terminal's text ----------------------------------------------------------------------------------------------------

    /// <summary>The text of the Terminal window's tab: the screen and the whole scrollback (empty when the window is gone).</summary>
    internal static string TerminalText(long window)
    {
        Require();
        if (window < TerminalTag || All().All(w => w.Id != window)) return "";
        return Osa(false, "text", TextScript, 30, (window - TerminalTag).ToString(CultureInfo.InvariantCulture)).Replace("\r", "");
    }

    /// <summary>A Terminal window of its own in the folder, the way a user opens one; null when it was started, else why not.</summary>
    internal static string? OpenTerminal(string folder)
    {
        Require();
        try { Osa(false, "open-terminal", OpenTerminalScript, 60, folder); return null; }
        catch (InvalidOperationException e) { return "Terminal did not open a window: " + e.Message; }
    }

    // ---- the screen -------------------------------------------------------------------------------------------------------------

    static string? screenDevice;

    /// <summary>The avfoundation index of "Capture screen 0" in ffmpeg's device listing, or null.</summary>
    internal static string? ParseScreenDevice(string listing)
    {
        var m = Regex.Match(listing, @"\[(\d+)\]\s+Capture screen 0");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The ffmpeg input arguments that grab the main display (avfoundation here, gdigrab on Windows, x11grab on Linux), with an optional frame rate.</summary>
    internal static string[] GrabInput(int framerate = 0)
    {
        if (screenDevice == null)
        {
            var (_, output, error) = Run("ffmpeg", 30, "-hide_banner", "-f", "avfoundation", "-list_devices", "true", "-i", "");
            screenDevice = ParseScreenDevice(output + error)
                ?? throw new InvalidOperationException("ffmpeg lists no 'Capture screen 0' (Screen Recording is not granted, or no display): " + (output + error).Trim());
        }
        string input = screenDevice + ":none";
        return framerate > 0
            ? new[] { "-f", "avfoundation", "-pixel_format", "uyvy422", "-framerate", framerate.ToString(CultureInfo.InvariantCulture), "-capture_cursor", "1", "-i", input }
            : new[] { "-f", "avfoundation", "-pixel_format", "uyvy422", "-capture_cursor", "1", "-i", input };
    }

    /// <summary>
    /// One frame of the desktop as an ffmpeg input: the picture is taken with screencapture (a second avfoundation session hangs while the film's ffmpeg records, where
    /// Windows and X11 grab twice without trouble) into a temporary PNG, which ffmpeg then reads like any file.
    /// </summary>
    internal static string[] StillInput()
    {
        Require();
        string file = Path.Combine(Path.GetTempPath(), "arshutools-mac-still-" + Guid.NewGuid().ToString("N") + ".png");
        var (code, _, error) = Run("screencapture", 30, "-x", "-t", "png", file);
        if (code != 0 || !File.Exists(file)) throw new InvalidOperationException($"screencapture failed (exit {code}): {error.Trim()}");
        return new[] { "-i", file };
    }

    // ---- leftovers --------------------------------------------------------------------------------------------------------------

    /// <summary>One line of ps -axo pid=,ppid=,args=.</summary>
    internal static bool ParsePsLine(string line, out int pid, out int ppid, out string args)
    {
        pid = ppid = 0; args = "";
        var m = Regex.Match(line, @"^\s*(\d+)\s+(\d+)\s+(.*)$");
        if (!m.Success) return false;
        pid = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); ppid = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); args = m.Groups[3].Value;
        return true;
    }

    /// <summary>Whether a process's command line is the Arshu browser or an Arshu tool's dotnet/node process. The program path may hold spaces ("Google Chrome"), so the browser is judged on the whole line.</summary>
    internal static bool IsLeftover(string args)
    {
        bool browser = Regex.IsMatch(args, @"Chrom|Edge|Brave", RegexOptions.IgnoreCase) && args.Contains("remote-debugging-port=9222") && args.Contains(".arshu");
        string program = Path.GetFileName(args.Split(' ')[0]);
        bool tool = program is "dotnet" or "node" && Regex.IsMatch(args, @"runArshu(Launcher|Host|Session|Editor)|ArshuToolsDeploy");
        return browser || tool;
    }

    /// <summary>The processes an Arshu test leaves behind: the Arshu browser (--remote-debugging-port=9222, a .arshu profile) and the dotnet and node processes of an Arshu tool.</summary>
    internal static bool Cleanup(bool end)
    {
        var (code, output, error) = Run("ps", 30, "-axo", "pid=,ppid=,args=");
        if (code != 0) { Console.WriteLine("   cleanup: ps failed: " + (output + error).Trim()); return false; }
        int me = Environment.ProcessId, count = 0;
        var parents = new Dictionary<int, int>();
        var found = new List<(int Pid, string Line)>();
        foreach (string line in output.Split('\n'))
        {
            if (!ParsePsLine(line, out int pid, out int ppid, out string args)) continue;
            parents[pid] = ppid;
            if (pid == me || args.Contains("runToolsLocal")) continue;
            if (IsLeftover(args)) found.Add((pid, $"{pid} {(args.Length > 110 ? args[..110] : args)}"));
        }
        foreach (var (_, line) in found) { Console.WriteLine("   cleanup: " + line); count++; }
        if (end)
            foreach (var (pid, _) in found)
            {
                var tree = new List<int> { pid };
                for (int i = 0; i < tree.Count; i++) tree.AddRange(parents.Where(p => p.Value == tree[i]).Select(p => p.Key));
                foreach (int victim in Enumerable.Reverse(tree)) Run("kill", 10, "-9", victim.ToString(CultureInfo.InvariantCulture));
            }
        Console.WriteLine($"   cleanup: count={count}");
        return true;
    }
}

// CASE cost-watcher (runToolsLocal): the cost reader's watcher (ArshuCostAST --watch) as a real process on a scratch folder with no sessions.
// The reader is built once into the deploy folder and its program is started directly, so the signal reaches the watcher and no `dotnet run`
// host between. The checks: the lock file holds the watcher's pid, a second watcher in the same folder refuses and leaves the lock alone, a
// Ctrl-C and a Ctrl-Break end the watcher (exit 0, a final snapshot in watch.log after the signal, the lock removed), a kill leaves a stale lock
// that the next watcher takes over, the idle end removes the lock. SIGTERM can be driven only where the OS has it (Linux, macOS); on Windows
// that step says UNMEASURED. Ctrl-C on Windows goes through a helper PowerShell that attaches to the watcher's hidden console (no window).
// Windows has two more stops, driven in the same way: `taskkill /PID` without /F (it asks a window to close; a console process with no window
// cannot be asked, so Windows refuses) and closing the console (a watcher started in a hidden console window, WM_CLOSE posted to that window,
// which Windows turns into CTRL_CLOSE_EVENT). After each stop the lock is released (not stale), the final snapshot is logged, and no process of the
// watcher's program is left.
partial class RunToolsLocal
{
    const string CostSource = "csharp/ArshuCost/ArshuCostAST.cs";

    sealed class CwWatcher
    {
        public Process Process = null!;
        public readonly StringBuilder Output = new();
        public string Text() { lock (Output) return Output.ToString(); }
    }

    static CwWatcher CwStart(string exe, string cwd, string folder, double intervalMinutes, double idleMinutes)
    {
        var start = Start(exe, cwd, "--folder", folder, "--harness", "claude", "--watch",
            "--interval-minutes", intervalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--idle-minutes", idleMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var watcher = new CwWatcher { Process = Process.Start(start) ?? throw new InvalidOperationException("could not start " + exe) };
        watcher.Process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (watcher.Output) watcher.Output.AppendLine(e.Data); };
        watcher.Process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (watcher.Output) watcher.Output.AppendLine(e.Data); };
        watcher.Process.BeginOutputReadLine();
        watcher.Process.BeginErrorReadLine();
        return watcher;
    }

    static void CwEnd(CwWatcher? watcher)
    {
        if (watcher == null) return;
        try { if (!watcher.Process.HasExited) watcher.Process.Kill(true); } catch (InvalidOperationException) { }
        watcher.Process.Dispose();
    }

    const string CwSignalScript = @"
param([int]$ProcId, [uint32]$Event)
Add-Type -Namespace W -Name K -MemberDefinition @'
[DllImport(""kernel32.dll"")] public static extern bool FreeConsole();
[DllImport(""kernel32.dll"")] public static extern bool AttachConsole(uint pid);
[DllImport(""kernel32.dll"")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
[DllImport(""kernel32.dll"")] public static extern bool GenerateConsoleCtrlEvent(uint ev, uint group);
'@
[W.K]::FreeConsole() | Out-Null
if (-not [W.K]::AttachConsole([uint32]$ProcId)) { exit 2 }
[W.K]::SetConsoleCtrlHandler([IntPtr]::Zero, $true) | Out-Null
if (-not [W.K]::GenerateConsoleCtrlEvent($Event, 0)) { exit 3 }
Start-Sleep -Milliseconds 300
[W.K]::FreeConsole() | Out-Null
exit 0
";

    /// <summary>Sends "int" (Ctrl-C), "break" (Ctrl-Break, Windows only) or "term" (SIGTERM, not Windows) to the watcher; null when sent, else why not.</summary>
    static string? CwSignal(Ctx ctx, CwWatcher watcher, string kind)
    {
        int pid = watcher.Process.Id;
        if (OperatingSystem.IsWindows())
        {
            if (kind == "term") return "Windows has no SIGTERM to send";
            string script = Path.Combine(ctx.Deploy, "cw-signal.ps1");
            File.WriteAllText(script, CwSignalScript);
            var (code, output) = Run(Start("powershell.exe", ctx.Deploy, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, pid.ToString(), kind == "int" ? "0" : "1"), 60);
            // Ctrl-Break cannot be ignored by the helper that shares the console, so it ends with STATUS_CONTROL_C_EXIT (0xC000013A) once the event is sent.
            if (kind == "break" && code == unchecked((int)0xC000013A)) return null;
            return code == 0 ? null : $"the signal helper exited {code} (2: no attach to the watcher's console, 3: no event): {output.Trim()}";
        }
        var (kcode, koutput) = Run(Start("kill", ctx.Deploy, kind == "term" ? "-TERM" : "-INT", pid.ToString()), 30);
        return kcode == 0 ? null : $"kill exited {kcode}: {koutput.Trim()}";
    }

    /// <summary>What a stop must have left: the watcher ended, its lock file released and a final snapshot logged; null when so, else what is wrong.</summary>
    internal static string? CwStopProblem(bool ended, bool lockExists, string lockText, bool finalSnapshot)
    {
        if (!ended) return "the watcher is still running";
        if (lockExists) return $"the lock is still there ('{lockText}'): a stale lock";
        return finalSnapshot ? null : "no final snapshot after the stop";
    }

    /// <summary>The processes running this program file (an orphan check: nothing of the case may outlive it).</summary>
    internal static List<int> CwProcessesOf(string exe)
    {
        var found = new List<int>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (process)
            {
                try { if (string.Equals(process.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) found.Add(process.Id); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return found;
    }

    const string CwStartHiddenScript = @"
param([string]$Exe, [string]$Folder, [string]$Interval, [string]$Idle)
$argLine = '--folder ""' + $Folder + '"" --harness claude --watch --interval-minutes ' + $Interval + ' --idle-minutes ' + $Idle
(Start-Process -FilePath $Exe -ArgumentList $argLine -WindowStyle Hidden -PassThru).Id
";

    const string CwCloseConsoleScript = @"
param([int]$ProcId)
Add-Type -Namespace W -Name C -MemberDefinition @'
[DllImport(""kernel32.dll"")] public static extern bool FreeConsole();
[DllImport(""kernel32.dll"")] public static extern bool AttachConsole(uint pid);
[DllImport(""kernel32.dll"")] public static extern IntPtr GetConsoleWindow();
[DllImport(""user32.dll"")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
'@
[W.C]::FreeConsole() | Out-Null
if (-not [W.C]::AttachConsole([uint32]$ProcId)) { Write-Output 'no console to attach'; exit 2 }
$h = [W.C]::GetConsoleWindow()
if ($h -eq [IntPtr]::Zero) { [W.C]::FreeConsole() | Out-Null; Write-Output 'the console has no window'; exit 4 }
[W.C]::PostMessage($h, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
Write-Output ('WM_CLOSE posted to console window ' + $h)
Start-Sleep -Milliseconds 300
[W.C]::FreeConsole() | Out-Null
exit 0
";

    static bool CostWatcher(Ctx ctx)
    {
        Populate(ctx, CostSource);
        string bin = Path.Combine(ctx.Deploy, "costbin");
        var (buildCode, buildOutput) = Run(Start("dotnet", ctx.Deploy, "build", "ArshuCostAST.cs", "-o", bin), 240);
        string exe = Path.Combine(bin, OperatingSystem.IsWindows() ? "ArshuCostAST.exe" : "ArshuCostAST");
        if (!ctx.Check("the reader builds to a program of its own", () => buildCode == 0 && File.Exists(exe) ? null : $"build exit {buildCode}: {buildOutput.Trim()}")) return true;

        string folder = Path.Combine(Path.GetTempPath(), "arshu-cost-watch-" + Environment.ProcessId);
        string store = Path.Combine(folder, ".arshu-cost");
        string lockFile = Path.Combine(store, "watch-claude.lock");
        string logFile = Path.Combine(store, "watch.log");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        string Log() => ReadShared(logFile);
        string LockText() => File.Exists(lockFile) ? ReadShared(lockFile).Trim() : "(no lock file)";
        // The interval is short (the final snapshot and the idle end are seen in seconds); the idle time is long, so only a signal or a kill ends a watcher.
        const double interval = 0.05, idleLong = 30;
        CwWatcher? a = null, b = null, c = null, d = null, e = null;
        try
        {
            // 1. the first watcher takes the lock and logs its start
            a = CwStart(exe, ctx.Deploy, folder, interval, idleLong);
            int pidA = a.Process.Id;
            if (!ctx.Check("watcher A: the lock file holds its pid", () =>
                    WaitFor(() => LockText() == pidA.ToString(), 20) ? null : $"lock: '{LockText()}', wanted {pidA}; output: {a.Text().Trim()}",
                    detail: () => $"{lockFile} = {pidA}")) return true;
            ctx.Check("watcher A: logged its start and a first snapshot", () =>
                WaitFor(() => Log().Contains($"started pid={pidA}") && Log().Contains("snapshot claude sessions=0"), 10) ? null : "log: " + Log().Trim());

            // 2. a second watcher in the same folder refuses and leaves the lock alone
            b = CwStart(exe, ctx.Deploy, folder, interval, idleLong);
            ctx.Check("watcher B (same folder): says 'already watching', exits 0", () =>
                    b.Process.WaitForExit(15000) && b.Process.ExitCode == 0 && b.Text().Contains($"already watching, pid {pidA}") ? null
                    : $"exited={b.Process.HasExited} code={(b.Process.HasExited ? b.Process.ExitCode : -1)} output: {b.Text().Trim()}",
                    detail: () => b.Text().Trim());
            ctx.Check("watcher B did not take or remove the lock, and logged no start", () =>
                LockText() == pidA.ToString() && !Log().Contains($"started pid={b.Process.Id}") && !a.Process.HasExited ? null
                : $"lock '{LockText()}', A running {!a.Process.HasExited}, log: {Log().Trim()}");

            // 3. Ctrl-C ends A with a final snapshot, the lock removed
            int linesBefore = Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            string? sent = null;
            var sw = Stopwatch.StartNew();
            if (ctx.Check("Ctrl-C sent to watcher A", () => sent = CwSignal(ctx, a, "int"), detail: () => OperatingSystem.IsWindows() ? "CTRL_C_EVENT into its own hidden console" : "SIGINT"))
            {
                long sentAt = 0;
                ctx.Check("watcher A ends (exit 0) within 5 s of the Ctrl-C", () =>
                {
                    sentAt = sw.ElapsedMilliseconds;
                    return a.Process.WaitForExit(5000) ? (a.Process.ExitCode == 0 ? null : $"exit {a.Process.ExitCode}: {a.Text().Trim()}") : "still running 5 s after the signal";
                }, detail: () => $"exit {a.Process.ExitCode}");
                ctx.Check("watcher A wrote the final snapshot after the signal", () =>
                {
                    var after = Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(linesBefore).ToList();
                    return after.Any(l => l.Contains("snapshot claude final")) ? null : "no 'snapshot claude final' line after the signal; the log's end: " + string.Join(" | ", after.TakeLast(3));
                }, detail: () => Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Last(l => l.Contains("final")).Trim());
                ctx.Check("watcher A removed the lock", () => !File.Exists(lockFile) ? null : $"the lock is still there: '{LockText()}'");
            }

            // 4. SIGTERM: where the OS has it
            if (OperatingSystem.IsWindows())
                ctx.Check("SIGTERM ends a watcher with a final snapshot (not driven)", () => null, "UNMEASURED: Windows has no SIGTERM to send; the handler (PosixSignalRegistration) is not exercised on this OS");
            else
            {
                c = CwStart(exe, ctx.Deploy, folder, interval, idleLong);
                int pidC = c.Process.Id;
                if (ctx.Check("watcher C (SIGTERM run): holds the lock", () => WaitFor(() => LockText() == pidC.ToString(), 20) ? null : $"lock '{LockText()}'"))
                {
                    int before = Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    ctx.Check("SIGTERM sent to watcher C", () => CwSignal(ctx, c, "term"));
                    ctx.Check("watcher C ends (exit 0), final snapshot written, lock removed", () =>
                    {
                        if (!c.Process.WaitForExit(5000)) return "still running 5 s after SIGTERM";
                        if (c.Process.ExitCode != 0) return $"exit {c.Process.ExitCode}";
                        if (!Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(before).Any(l => l.Contains("snapshot claude final"))) return "no final snapshot after the signal";
                        return File.Exists(lockFile) ? "the lock is still there" : null;
                    });
                }
            }

            // 5. Ctrl-Break (Windows) ends a watcher the same way; elsewhere SIGINT again
            d = CwStart(exe, ctx.Deploy, folder, interval, idleLong);
            int pidD = d.Process.Id;
            if (ctx.Check("watcher D: holds the lock", () => WaitFor(() => LockText() == pidD.ToString(), 20) ? null : $"lock '{LockText()}'; output {d.Text().Trim()}"))
            {
                // 6. a kill leaves a stale lock
                ctx.Check("watcher D killed: the lock stays, with a pid that is not alive", () =>
                {
                    d.Process.Kill();
                    if (!d.Process.WaitForExit(10000)) return "the killed watcher did not exit";
                    return File.Exists(lockFile) && LockText() == pidD.ToString() ? null : $"lock '{LockText()}', wanted the stale {pidD}";
                }, detail: () => $"stale lock {pidD}");
                // 7. the next watcher takes the stale lock over
                e = CwStart(exe, ctx.Deploy, folder, interval, idleLong);
                int pidE = e.Process.Id;
                if (ctx.Check("watcher E takes the stale lock over", () =>
                        WaitFor(() => LockText() == pidE.ToString() && Log().Contains($"started pid={pidE}"), 20) ? null : $"lock '{LockText()}' (stale was {pidD}); output {e.Text().Trim()}; log: {Log().Trim()}",
                        detail: () => $"lock {pidD} -> {pidE}"))
                {
                    int before = Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    string kind = OperatingSystem.IsWindows() ? "break" : "int";
                    ctx.Check($"{(kind == "break" ? "Ctrl-Break" : "SIGINT")} sent to watcher E", () => CwSignal(ctx, e, kind));
                    ctx.Check("watcher E ends (exit 0), final snapshot, its own lock removed", () =>
                    {
                        if (!e.Process.WaitForExit(5000)) return "still running 5 s after the signal";
                        if (e.Process.ExitCode != 0) return $"exit {e.Process.ExitCode}";
                        if (!Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(before).Any(l => l.Contains("snapshot claude final"))) return "no final snapshot after the signal";
                        return File.Exists(lockFile) ? "the lock is still there" : null;
                    });
                }
            }

            // 7b. Windows: taskkill without /F, then closing the console
            if (OperatingSystem.IsWindows())
            {
                var g = CwStart(exe, ctx.Deploy, folder, interval, idleLong);
                int pidG = g.Process.Id;
                if (ctx.Check("watcher G: holds the lock", () => WaitFor(() => LockText() == pidG.ToString(), 20) ? null : $"lock '{LockText()}'; output {g.Text().Trim()}"))
                {
                    int before = Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    string said = "";
                    int killCode = 0;
                    ctx.Check("taskkill /PID without /F: Windows refuses a console process that has no window, or the watcher ends cleanly", () =>
                    {
                        (killCode, said) = Run(Start("taskkill.exe", ctx.Deploy, "/PID", pidG.ToString()), 30);
                        if (killCode == 0) return CwStopProblem(g.Process.WaitForExit(8000), File.Exists(lockFile), LockText(), Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(before).Any(l => l.Contains("snapshot claude final")));
                        // refused: the watcher must be untouched (running, lock held)
                        return !g.Process.HasExited && LockText() == pidG.ToString() ? null : $"taskkill exit {killCode} ({said.Trim()}) but the watcher changed: exited={g.Process.HasExited}, lock '{LockText()}'";
                    }, detail: () => $"taskkill exit {killCode}: {said.Trim()}");
                    if (!g.Process.HasExited)
                    {
                        ctx.Check("watcher G (taskkill refused) still ends with Ctrl-C, final snapshot, lock removed", () =>
                        {
                            if (CwSignal(ctx, g, "int") is string notSent) return notSent;
                            return CwStopProblem(g.Process.WaitForExit(5000), File.Exists(lockFile), LockText(), Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(before).Any(l => l.Contains("snapshot claude final")));
                        });
                    }
                }

                // closing the console: the watcher runs in a console window that is hidden, and the window is asked to close
                string startScript = Path.Combine(ctx.Deploy, "cw-start-hidden.ps1"), closeScript = Path.Combine(ctx.Deploy, "cw-close-console.ps1");
                File.WriteAllText(startScript, CwStartHiddenScript);
                File.WriteAllText(closeScript, CwCloseConsoleScript);
                var (startCode, startOutput) = Run(Start("powershell.exe", ctx.Deploy, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", startScript, exe, folder,
                    interval.ToString(System.Globalization.CultureInfo.InvariantCulture), idleLong.ToString(System.Globalization.CultureInfo.InvariantCulture)), 60);
                int pidH = int.TryParse(startOutput.Trim().Split('\n').Last().Trim(), out int parsed) ? parsed : 0;
                if (ctx.Check("watcher H: started in a hidden console window, holds the lock", () =>
                        startCode == 0 && pidH > 0 && WaitFor(() => LockText() == pidH.ToString(), 20) ? null : $"start exit {startCode}, pid {pidH}, lock '{LockText()}': {startOutput.Trim()}",
                        detail: () => $"pid {pidH}"))
                {
                    int before = Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    string closeSaid = "";
                    long closedAt = 0;
                    var closing = Stopwatch.StartNew();
                    if (ctx.Check("the console window of watcher H is asked to close (WM_CLOSE: Windows sends CTRL_CLOSE_EVENT)", () =>
                        {
                            var (closeCode, closeOutput) = Run(Start("powershell.exe", ctx.Deploy, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", closeScript, pidH.ToString()), 60);
                            closeSaid = closeOutput.Trim();
                            // The helper shares the console it closes, so Windows may end it with STATUS_CONTROL_C_EXIT (0xC000013A) at once (as with Ctrl-Break); 2 and 4 are its own refusals.
                            return closeCode == 0 || closeCode == unchecked((int)0xC000013A) ? null : $"the helper exited {closeCode} (2: no console to attach, 4: the console has no window): {closeSaid}";
                        }, detail: () => closeSaid))
                    {
                        ctx.Check("watcher H ends within 8 s of the console closing, final snapshot logged, lock released (not stale)", () =>
                        {
                            bool ended = WaitFor(() => !ProcessAlive(pidH), 8);
                            closedAt = closing.ElapsedMilliseconds;
                            return CwStopProblem(ended, File.Exists(lockFile), LockText(), Log().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(before).Any(l => l.Contains("snapshot claude final")));
                        }, detail: () => $"ended and lock released after {closedAt} ms");
                    }
                    KillPid(pidH);   // a watcher that did not end is not left behind
                }
            }

            // 8. the idle end: nothing changed for the idle time, so the watcher ends by itself and removes the lock
            var f = CwStart(exe, ctx.Deploy, folder, 0.01, 0.03);
            try
            {
                ctx.Check("watcher F (idle 1.8 s) ends by itself, exit 0, logged 'ended: idle', lock removed", () =>
                {
                    if (!f.Process.WaitForExit(20000)) return "still running after 20 s";
                    if (f.Process.ExitCode != 0) return $"exit {f.Process.ExitCode}: {f.Text().Trim()}";
                    if (!Log().Contains("ended: idle")) return "no 'ended: idle' in the log";
                    return File.Exists(lockFile) ? "the lock is still there" : null;
                });
            }
            finally { CwEnd(f); }
            ctx.Check("no watcher of this case is left running", () =>
            {
                var left = new[] { a, b, c, d, e }.Where(w => w != null && !w.Process.HasExited).Select(w => w!.Process.Id).ToList();
                return left.Count == 0 ? null : "still running: " + string.Join(", ", left);
            });
            ctx.Check("no process of the reader program is left after the stops (orphan check by program file)", () =>
            {
                WaitFor(() => CwProcessesOf(exe).Count == 0, 5);
                var orphans = CwProcessesOf(exe);
                return orphans.Count == 0 ? null : "orphans: " + string.Join(", ", orphans);
            });
        }
        finally
        {
            foreach (var w in new[] { a, b, c, d, e }) CwEnd(w);
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return true;
    }
}

/// <summary>
/// The machine's ONE lake lock, shared by CI/runToolsProof.cs (#:include) and the unit tests (compiled in): a lock FILE taken with
/// CreateNew, so a test build and a runner build never overlap (two lake builds at once corrupt each other, `lake build` error
/// 4058 or `failed to read file ...olean.private`). The path is LAKE_LOCK_DIR when set, else lake.lock in the temp folder.
/// The file records its owner, "pid startUnixMilliseconds", written while the file is created. A waiter takes the lock over when
/// the owner is gone (no such process, or a process with another start time: pid reuse) or when the file is still empty after a
/// short grace (a taker that died between create and write); a live owner is waited for. After the bounded wait Take fails
/// with a message naming the file and the owner. Portable: Process.GetProcessById and StartTime work on Windows and Linux.
/// </summary>
internal static class LakeLock
{
    private static readonly object InProcess = new();

    internal static string Path_() => Environment.GetEnvironmentVariable("LAKE_LOCK_DIR") is { Length: > 0 } set ? set : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lake.lock");

    /// <summary>Takes the lock at the default path, waiting up to 30 minutes, polling every 500 ms; disposing releases it.</summary>
    internal static IDisposable Take() => TakeGuarded();

    // The default take refuses to start when the machine has less free memory than the guard's limit (AGENTS.md: check free memory
    // first), before it touches the lock file; the 4-argument overload below is the lock itself and is unchanged in how it acquires.
    private static IDisposable TakeGuarded()
    {
        RequireFreeMemory();
        return TakeWithoutMemoryCheck();
    }

    /// <summary>The memory check alone: throws when free memory is under the limit. A caller that takes the lock first (to ask lake whether anything needs building) calls it before the build itself.</summary>
    internal static void RequireFreeMemory() => LakeMemoryGuard.RequireFree(LakeMemoryGuard.LimitMb(), LakeMemoryGuard.FreeMb());

    /// <summary>The lock at the default path with no free-memory check: for a caller that checks (RequireFreeMemory) only once a build is really needed.</summary>
    internal static IDisposable TakeWithoutMemoryCheck() => Take(Path_(), TimeSpan.FromMinutes(30), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));

    /// <summary>Takes the lock at <paramref name="path"/>. <paramref name="grace"/> is how old an empty file must be to count as abandoned. <paramref name="isLake"/> names the processes the memory watchdog counts (default: lake and lean); a lock that is not a lake build's (CI/ToolsGateLock.cs) passes a predicate that matches nothing, so it never kills the holder's children.</summary>
    internal static IDisposable Take(string path, TimeSpan maxWait, TimeSpan poll, TimeSpan grace, Func<string, bool>? isLake = null)
    {
        string mine = Owner(Environment.ProcessId, StartMs(Environment.ProcessId)!.Value);
        var waited = Stopwatch.StartNew();
        string last = "";
        while (true)
        {
            try
            {
                if (TryCreate(path, mine)) return new Held(path, mine, LakeMemoryGuard.Start(Environment.ProcessId, isLake ?? LakeMemoryGuard.IsLakeName));
                last = ReadOwner(path, out string content);
                if (IsStale(path, content, grace) && StealGuarded(path, content, grace, mine)) return new Held(path, mine, LakeMemoryGuard.Start(Environment.ProcessId, isLake ?? LakeMemoryGuard.IsLakeName));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                last = "unreadable (" + e.Message + ")";
            }
            if (waited.Elapsed >= maxWait)
                throw new IOException($"the lake lock {path} is still held after {waited.Elapsed.TotalSeconds:0.#} s; owner: {last}");
            Thread.Sleep(poll);
        }
    }

    private static string Owner(int pid, long startMs) => pid + " " + startMs;

    private static long? StartMs(int pid)
    {
        try { return new DateTimeOffset(Process.GetProcessById(pid).StartTime.ToUniversalTime()).ToUnixTimeMilliseconds(); }
        catch (ArgumentException) { return null; } // no such process
        catch (InvalidOperationException) { return null; } // it exited meanwhile
    }

    // A file that exists and is complete; an exclusive create that fails because the file exists is "held", not an error.
    private static bool TryCreate(string path, string content)
    {
        lock (InProcess)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                var bytes = System.Text.Encoding.ASCII.GetBytes(content);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
                return true;
            }
            catch (IOException) when (File.Exists(path)) { return false; }
        }
    }

    private static string ReadOwner(string path, out string content)
    {
        content = ReadShared(path);
        return content.Length == 0 ? "no owner recorded yet" : content;
    }

    // Read without blocking the owner's delete (Windows refuses to delete a file another handle has open without FileShare.Delete).
    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd().Trim();
    }

    private static bool IsStale(string path, string content, TimeSpan grace)
    {
        if (content.Length == 0) return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > grace;
        string[] parts = content.Split(' ');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int pid) || !long.TryParse(parts[1], out long start))
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > grace; // not our format: abandoned after the grace as an empty file
        return StartMs(pid) != start;
    }

    // Replacing a stale lock is serialized by a guard file, and the staleness is checked again inside it, so two waiters that both saw
    // the same stale file cannot delete each other's new lock. The guard itself is held for milliseconds; one older than 30 s is dead.
    private static bool StealGuarded(string path, string seen, TimeSpan grace, string mine)
    {
        string guard = path + ".steal";
        lock (InProcess)
        {
            try
            {
                if (File.Exists(guard) && DateTime.UtcNow - File.GetLastWriteTimeUtc(guard) > TimeSpan.FromSeconds(30)) File.Delete(guard);
                using var g = new FileStream(guard, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(guard)) { return false; }
            try
            {
                if (!File.Exists(path)) return false; // someone released or replaced it: look again
                ReadOwner(path, out string now);
                if (now != seen || !IsStale(path, now, grace)) return false;
                File.Delete(path);
                var bytes = System.Text.Encoding.ASCII.GetBytes(mine);
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
                return true;
            }
            finally { try { File.Delete(guard); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }

    private sealed class Held(string path, string mine, LakeMemoryGuard.Watch watch) : IDisposable
    {
        public void Dispose()
        {
            try { Release(); }
            finally { watch.Stop(); }
            if (watch.KilledMessage is { } killed) throw new InvalidOperationException(killed);
        }

        private void Release()
        {
            // A delete can be refused for a moment while a waiter has the file open: retry, and fail loudly rather than leave the lock.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path) && ReadShared(path) == mine) File.Delete(path);
                    return;
                }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && attempt < 100) { Thread.Sleep(50); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw new IOException($"could not release the lake lock {path} (owner {mine}): {e.Message}", e);
                }
            }
        }
    }
}

/// <summary>
/// The memory guard of a lake build (owner decision: one lean.exe reached 22 GB on devpc and `--memory=8192` did not stop it).
/// While a build holds the lake lock a watchdog samples the resident memory of the lake/lean processes below this process and sums
/// it; over the limit it kills the whole lake process tree and the holder's Dispose throws "lean exceeded N GB: killed". The limit is
/// LAKE_MEMORY_LIMIT_MB (default 12288). Linux reads /proc (VmRSS), Windows Process.WorkingSet64 with the parent from a Toolhelp snapshot (only
/// the lake/lean processes below the holder count, so another session's lean is not charged to this build). Starting refuses when free memory is below
/// the same limit.
/// </summary>
internal static class LakeMemoryGuard
{
    internal const long DefaultLimitMb = 12288;
    internal const string LimitVariable = "LAKE_MEMORY_LIMIT_MB";

    internal readonly record struct Proc(int Pid, int Ppid, string Name, long RssBytes);

    internal static long LimitMb() => long.TryParse(Environment.GetEnvironmentVariable(LimitVariable), out long v) && v > 0 ? v : DefaultLimitMb;

    internal static bool IsLakeName(string name) => name.Replace(".exe", "", StringComparison.OrdinalIgnoreCase) is "lake" or "lean" or "ProofGraph"; // ProofGraph: the compiled graph program of runToolsProof

    internal static long SumBytes(IEnumerable<long> rss) => rss.Sum();

    internal static bool Exceeds(long sumBytes, long limitMb) => sumBytes > limitMb * 1024 * 1024;

    private static string Size(long mb) => mb >= 1024 && mb % 1024 == 0 ? (mb / 1024) + " GB" : mb + " MB";

    internal static string KillMessage(long sumBytes, long limitMb) =>
        $"lean exceeded {Size(limitMb)}: killed (lake/lean processes held {sumBytes / 1024 / 1024} MB; limit {limitMb} MB, set {LimitVariable} to change)";

    internal static string RefuseMessage(long limitMb, long freeMb) =>
        $"not starting lake: free memory is {freeMb} MB, under the {Size(limitMb)} lean memory limit ({LimitVariable}); free memory or lower the limit";

    internal static void RequireFree(long limitMb, long freeMb)
    {
        if (freeMb >= 0 && freeMb < limitMb) throw new InvalidOperationException(RefuseMessage(limitMb, freeMb));
    }

    /// <summary>The processes the guard counts: name matches and, when parents are known (Ppid >= 0), descendants of <paramref name="root"/>.</summary>
    internal static List<Proc> Matching(IReadOnlyList<Proc> all, int root, Func<string, bool> isLake)
    {
        var below = new HashSet<int> { root };
        if (all.Any(p => p.Ppid >= 0))
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var p in all) if (p.Ppid >= 0 && below.Contains(p.Ppid) && below.Add(p.Pid)) grew = true;
            }
        bool known = all.Any(p => p.Ppid >= 0);
        return all.Where(p => isLake(p.Name) && (!known || below.Contains(p.Pid))).ToList();
    }

    /// <summary>Free (available) memory in MB, -1 when it cannot be read.</summary>
    internal static long FreeMb()
    {
        try
        {
            if (OperatingSystem.IsLinux())
                foreach (string line in File.ReadLines("/proc/meminfo"))
                    if (line.StartsWith("MemAvailable:")) return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
            if (OperatingSystem.IsWindows()) return WindowsFreeMb();
            if (OperatingSystem.IsMacOS()) return MacFreeMb();
        }
        catch (Exception e) when (e is IOException || e is FormatException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception) { }
        return -1;
    }

    private static long MacFreeMb()
    {
        var start = new ProcessStartInfo("vm_stat") { RedirectStandardOutput = true, UseShellExecute = false };
        using var process = Process.Start(start)!;
        string text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return ParseVmStat(text);
    }

    /// <summary>Available memory in MB from `vm_stat` output: free pages, file-backed pages (the file cache, active or not; speculative
    /// read-ahead is part of it) and purgeable pages, times the page size: what the system hands to a new process without swapping, as
    /// Activity Monitor's "cached files" plus free. Inactive anonymous pages are not counted (they must be swapped out first). -1 when the text
    /// is not vm_stat's.</summary>
    internal static long ParseVmStat(string text)
    {
        var size = System.Text.RegularExpressions.Regex.Match(text, @"page size of (\d+) bytes");
        if (!size.Success) return -1;
        long pages = 0;
        foreach (string name in new[] { "Pages free", "File-backed pages", "Pages purgeable" })
        {
            var m = System.Text.RegularExpressions.Regex.Match(text, "^" + name + @":\s+(\d+)\.", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (!m.Success) return -1;
            pages += long.Parse(m.Groups[1].Value);
        }
        return pages * long.Parse(size.Groups[1].Value) / 1024 / 1024;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static long WindowsFreeMb()
    {
        var s = new MemoryStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref s) ? (long)(s.AvailPhys / 1024 / 1024) : -1;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>Windows: process id to parent process id (Toolhelp snapshot); empty when the snapshot cannot be taken.</summary>
    private static Dictionary<int, int> WindowsParents()
    {
        var map = new Dictionary<int, int>();
        IntPtr snap = CreateToolhelp32Snapshot(0x2, 0); // TH32CS_SNAPPROCESS
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new ProcessEntry { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<ProcessEntry>(), ExeFile = "" };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) map[(int)e.ProcessId] = (int)e.ParentProcessId;
        }
        finally { CloseHandle(snap); }
        return map;
    }

    /// <summary>macOS and the other Unixes without /proc: one `ps` listing (pid, parent pid, resident KB, command); empty when ps cannot run.</summary>
    private static List<Proc> UnixSnapshot()
    {
        var list = new List<Proc>();
        var start = new ProcessStartInfo("ps") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (string arg in new[] { "-axo", "pid=,ppid=,rss=,comm=" }) start.ArgumentList.Add(arg);
        using var ps = Process.Start(start);
        if (ps == null) return list;
        string output = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit();
        foreach (string line in output.Split((char)10, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Trim().Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 4 || !int.TryParse(fields[0], out int pid) || !int.TryParse(fields[1], out int ppid) || !long.TryParse(fields[2], out long rssKb)) continue;
            list.Add(new Proc(pid, ppid, System.IO.Path.GetFileName(fields[3].Trim()), rssKb * 1024));
        }
        return list;
    }

    /// <summary>One sample of the machine's processes (Linux: /proc; Windows: WorkingSet64 and Toolhelp parents; elsewhere: ps).</summary>
    internal static List<Proc> Snapshot()
    {
        var list = new List<Proc>();
        if (OperatingSystem.IsLinux())
        {
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(System.IO.Path.GetFileName(dir), out int pid)) continue;
                try
                {
                    string stat = File.ReadAllText(dir + "/stat");
                    int open = stat.IndexOf('('), close = stat.LastIndexOf(')');
                    string name = stat.Substring(open + 1, close - open - 1);
                    int ppid = int.Parse(stat.Substring(close + 2).Split(' ')[1]);
                    long rss = 0;
                    foreach (string line in File.ReadLines(dir + "/status"))
                        if (line.StartsWith("VmRSS:")) { rss = long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024; break; }
                    list.Add(new Proc(pid, ppid, name, rss));
                }
                catch (Exception e) when (e is IOException || e is FormatException || e is UnauthorizedAccessException) { } // it exited meanwhile
            }
            return list;
        }
        if (!OperatingSystem.IsWindows()) return UnixSnapshot();
        var parents = WindowsParents();
        foreach (var p in Process.GetProcesses())
        {
            try { list.Add(new Proc(p.Id, parents.TryGetValue(p.Id, out int ppid) ? ppid : -1, p.ProcessName, p.WorkingSet64)); }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }
        return list;
    }

    /// <summary>Starts a watchdog sampling every <paramref name="intervalMs"/> (default 1000); stop it with Stop.</summary>
    internal static Watch Start(int root, Func<string, bool> isLake, long? limitMb = null, int intervalMs = 1000) =>
        new(root, isLake, limitMb ?? LimitMb(), intervalMs, Snapshot);

    internal sealed class Watch
    {
        private readonly Thread thread;
        private volatile bool stop;
        private readonly ManualResetEventSlim wake = new(false);
        private volatile string? killed;

        internal Watch(int root, Func<string, bool> isLake, long limitMb, int intervalMs, Func<List<Proc>> snapshot)
        {
            thread = new Thread(() =>
            {
                while (!stop)
                {
                    try
                    {
                        var hits = Matching(snapshot(), root, isLake);
                        long sum = SumBytes(hits.Select(p => p.RssBytes));
                        if (Exceeds(sum, limitMb))
                        {
                            killed = KillMessage(sum, limitMb);
                            Console.Error.WriteLine(killed);
                            // The lake roots (the matches whose parent is not a match) die with their whole tree.
                            var pids = hits.Select(p => p.Pid).ToHashSet();
                            foreach (var p in hits.Where(p => !pids.Contains(p.Ppid)))
                                try { Process.GetProcessById(p.Pid).Kill(true); } catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception) { }
                            return;
                        }
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                    wake.Wait(intervalMs);
                }
            }) { IsBackground = true, Name = "lake-memory-guard" };
            thread.Start();
        }

        /// <summary>The kill message once the limit was exceeded, else null.</summary>
        internal string? KilledMessage => killed;

        internal void Stop() { stop = true; wake.Set(); thread.Join(); }
    }
}

/// <summary>
/// The machine's ONE gate lock (PLAN_GATED_TESTS §2): the desktop tests move windows, send keys, capture the screen and bind ports, so
/// two runs at once corrupt each other. It is taken by CI/runToolsGate.cs for the whole gate, and by a hand-run CI/runToolsLocal.cs
/// or CI/runToolsRemote.cs (all #:include this file), so a hand-run and a gate exclude each other on one lock file. The file is
/// LakeLock's (owner "pid startUnixMs", a dead owner or a reused pid is stale and taken over); a sidecar "&lt;file&gt;.who" says what the
/// holder is doing (what, sha, phase, since), for --status and for the refusal message. The lock is never waited for: a second request
/// is refused and names the holder. A child the gate starts runs inside the gate's lock: the gate puts its pid in TOOLS_GATE_LOCK_OWNER
/// and the child, finding that pid as the live owner, takes no lock of its own. The path is TOOLS_GATE_LOCK_DIR when set, else
/// tools-gate.lock in the temp folder. The lock never kills anything; a lock whose owner is alive is removed only by its owner.
/// </summary>
internal static class ToolsGateLock
{
    internal const string ChildEnvironment = "TOOLS_GATE_LOCK_OWNER";

    internal static string Path_() => Environment.GetEnvironmentVariable("TOOLS_GATE_LOCK_DIR") is { Length: > 0 } set ? set : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tools-gate.lock");

    /// <summary>What the holder says it is doing (the sidecar file), or null when there is none.</summary>
    internal sealed record Holder(int Pid, string What, string Sha, string Phase, string Since);

    /// <summary>Takes the lock at the default path without waiting; null with <paramref name="busy"/> naming the holder when it is held.</summary>
    internal static IDisposable? TryTake(string what, string sha, string phase, out string? busy) => TryTake(Path_(), what, sha, phase, out busy);

    internal static IDisposable? TryTake(string path, string what, string sha, string phase, out string? busy)
    {
        busy = null;
        IDisposable held;
        // No lake memory watchdog (the predicate matches nothing): the gate lock holds no lake build itself and must not kill the lean the tests below it run.
        try { held = LakeLock.Take(path, TimeSpan.Zero, TimeSpan.FromMilliseconds(10), TimeSpan.FromSeconds(5), _ => false); }
        catch (IOException)
        {
            busy = $"the tools gate lock {path} is held by {Describe(path)}; one gate (or hand-run desktop test) per machine, never beside another. Wait for it, or ask the owner to remove a lock whose holder is gone.";
            return null;
        }
        WriteWho(path, new Holder(Environment.ProcessId, what, sha, phase, DateTime.UtcNow.ToString("u")));
        return new Taken(path, held);
    }

    /// <summary>The runners' entry: inside a gate (its pid in the environment is the live owner) the child takes no lock; otherwise the lock is taken without waiting.</summary>
    internal static IDisposable? TryTakeOrInherit(string what, out string? busy)
    {
        busy = null;
        string path = Path_();
        if (OwnedByEnvironment(path)) return new Inherited();
        return TryTake(path, what, "", "", out busy);
    }

    internal static bool OwnedByEnvironment(string path)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable(ChildEnvironment), out int owner) || !File.Exists(path)) return false;
        try
        {
            string[] parts = ReadShared(path).Split(' ');
            return parts.Length == 2 && int.TryParse(parts[0], out int pid) && pid == owner && ProcessAlive(pid);
        }
        catch (IOException) { return false; }
    }

    private static bool ProcessAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Records the phase the holder is in now; a no-op when the file is not this process's.</summary>
    internal static void SetPhase(string phase) => SetPhase(Path_(), phase);

    internal static void SetPhase(string path, string phase)
    {
        var now = ReadHolder(path);
        if (now == null || now.Pid != Environment.ProcessId) return;
        WriteWho(path, now with { Phase = phase });
    }

    /// <summary>One line for --status and for the refusal: the holder's pid, what it runs, the sha, the phase and since when; or "free".</summary>
    internal static string Describe(string path)
    {
        if (!File.Exists(path)) return "nobody (free)";
        string owner;
        try { owner = ReadShared(path); }
        catch (IOException e) { return "an unreadable lock (" + e.Message + ")"; }
        var who = ReadHolder(path);
        if (who == null) return $"owner \"{(owner.Length == 0 ? "not recorded yet" : owner)}\"";
        return $"pid {who.Pid} running {who.What}{(who.Sha.Length > 0 ? " at " + who.Sha : "")}{(who.Phase.Length > 0 ? ", phase " + who.Phase : "")}, since {who.Since}";
    }

    internal static Holder? ReadHolder(string path)
    {
        string who = path + ".who";
        if (!File.Exists(who)) return null;
        try
        {
            var kv = ReadShared(who).Split('\n').Select(l => l.Trim()).Where(l => l.Contains('=')).ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);
            string Get(string k) => kv.TryGetValue(k, out string? v) ? v : "";
            return int.TryParse(Get("pid"), out int pid) ? new Holder(pid, Get("what"), Get("sha"), Get("phase"), Get("since")) : null;
        }
        catch (IOException) { return null; }
    }

    private static void WriteWho(string path, Holder h) =>
        File.WriteAllText(path + ".who", $"pid={h.Pid}\nwhat={h.What}\nsha={h.Sha}\nphase={h.Phase}\nsince={h.Since}\n");

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs);
        return r.ReadToEnd().Trim();
    }

    private sealed class Taken(string path, IDisposable held) : IDisposable
    {
        public void Dispose()
        {
            held.Dispose();
            try { File.Delete(path + ".who"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class Inherited : IDisposable { public void Dispose() { } }
}

/// <summary>
/// CI/Scenarios.json: the scenarios of the tools that launch (the Launcher and the Launcher Web) and of the optional skills on them (Session, Editor),
/// see PLAN/ToDoNow/PLAN_DESKTOP_TEST_MATRIX.md section 7. A scenario belongs to one owner (field from: a tool, a skill, or the panel) and is written out
/// whole; skills are never tools and nothing is inherited. An id is unique within its owner: the same test carries the same id on both tools (H1 of launcher, H1 of
/// launcherweb), and the groups every tool has (owner "tool": harness, terminal, cost) hold the same ids on each. Resolve(catalog, owner) returns the scenarios of one owner.
/// </summary>
static class DesktopCatalog
{
    /// <summary>
    /// How many results a scenario of this step list reports: a mark and a wait report nothing, a drawn step reports two (the page and the terminal), every other step one, and the runner adds
    /// three of its own (clean start, session ends, terminals closed). The page shows the completed results against this number, not against the length of the list. Pure.
    /// </summary>
    internal static int ReportedSteps(IEnumerable<string> kinds)
    {
        int total = 3;
        foreach (string kind in kinds) total += kind switch { "mark" or "wait" => 0, "drawn" => 2, _ => 1 };
        return total;
    }

    public static JsonObject Load(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    static string[] Strings(JsonNode? node) => node?.AsArray().Select(x => x!.GetValue<string>()).ToArray() ?? Array.Empty<string>();

    /// <summary>The tools outside the list (the panel, an option of a tool): their groups go with any tool.</summary>
    public static string[] Outside(JsonObject catalog) => Strings(catalog["outside"]);

    /// <summary>The tools: what launches (the Launcher, the Launcher Web).</summary>
    public static string[] Tools(JsonObject catalog) => Strings(catalog["tools"]);

    /// <summary>The skills, in the catalog's order: optional on a tool, never a tool themselves.</summary>
    public static string[] Skills(JsonObject catalog) => catalog["skills"]?.AsObject().Select(kv => kv.Key).ToArray() ?? Array.Empty<string>();

    public static string[] SkillGroups(JsonObject catalog, string skill) => Strings(catalog["skills"]?[skill]?["groups"]);
    public static string[] SkillVariants(JsonObject catalog, string skill) => Strings(catalog["skills"]?[skill]?["variants"]);
    public static string[] SkillRequires(JsonObject catalog, string skill) => Strings(catalog["skills"]?[skill]?["requires"]);
    /// <summary>The tools a skill has scenarios for (its tools list; none listed: every tool).</summary>
    public static string[] SkillTools(JsonObject catalog, string skill) => catalog["skills"]?[skill]?["tools"] is JsonNode t ? Strings(t) : Tools(catalog);
    /// <summary>The tools a tool outside the list (the panel) has scenarios for (outsideTools; none listed: every tool).</summary>
    public static string[] OutsideTools(JsonObject catalog, string outside) => catalog["outsideTools"]?[outside] is JsonNode t ? Strings(t) : Tools(catalog);
    /// <summary>The groups every tool has, with the same scenario ids on each (owner "tool": harness, terminal, cost).</summary>
    public static string[] SharedGroups(JsonObject catalog) => catalog["groups"]!.AsObject().Where(kv => kv.Value!.GetValue<string>() == "tool").Select(kv => kv.Key).ToArray();

    /// <summary>The owner of a group ("tool": every tool; a tool, a skill or the panel); null for a group the catalog does not have.</summary>
    public static string? OwnerOf(JsonObject catalog, string group) => catalog["groups"]?[group]?.GetValue<string>();

    /// <summary>The scenarios of one owner (a tool, a skill, or a tool outside the list), by id: id and group, then the fields of the scenario.</summary>
    public static Dictionary<string, JsonObject> Resolve(JsonObject catalog, string owner)
    {
        bool outside = Outside(catalog).Contains(owner);
        if (!outside && !Tools(catalog).Contains(owner) && !Skills(catalog).Contains(owner))
            throw new ArgumentException($"no tool or skill '{owner}' (the tools are {string.Join(", ", Tools(catalog))}; the skills {string.Join(", ", Skills(catalog))})");
        var result = new Dictionary<string, JsonObject>();
        foreach (JsonNode? node in catalog["scenarios"]!.AsArray())
        {
            JsonObject e = node!.AsObject();
            if (outside ? e["only"]?.GetValue<string>() != owner : e["from"]!.GetValue<string>() != owner || e["only"] != null) continue;
            var scenario = new JsonObject { ["id"] = e["id"]!.GetValue<string>(), ["group"] = e["group"]!.GetValue<string>() };
            foreach (var kv in e["base"]!.AsObject()) scenario[kv.Key] = kv.Value?.DeepClone();
            result[e["id"]!.GetValue<string>()] = scenario;
        }
        return result;
    }

    /// <summary>The id the old per-tool scenario file used for this scenario of this owner (the catalog's id when it did not change).</summary>
    public static string LegacyId(JsonObject catalog, string id, string tool)
    {
        foreach (JsonNode? node in catalog["scenarios"]!.AsArray())
            if (node!["id"]!.GetValue<string>() == id && node["from"]?.GetValue<string>() == tool) return node["legacyId"]?[tool]?.GetValue<string>() ?? id;
        return id;
    }

    /// <summary>What runToolsLocal runs for --tool/--variant/--skills/--group/--scenario: the handlers (the runner code that runs the groups), the scenario ids with the owner of each
    /// (the tool, a skill or the panel: the Editor's scenarios run beside the Editor), plus notes on what was left out and why.</summary>
    public sealed record Plan(string[] Handlers, string[] Scenarios, string[] Owners, string[] Notes);

    static string SkillHint(JsonObject catalog, string name) =>
        Skills(catalog).Contains(name) ? $"'{name}' is a skill, not a tool: --tool {Tools(catalog).FirstOrDefault()} --skills {string.Join(",", SkillRequires(catalog, name).Append(name))}" : "";

    /// <summary>
    /// The runner cases and scenario ids of a tool, variant and skills for the catalog groups asked for (none asked: every group of the tool and the skills that has a runner case) and the
    /// scenario ids asked for (none: all of them). A tool, skill, group or scenario that the selection does not have, a skill without the variant or without the skills it requires, and a
    /// group no runner case runs yet are refused by name (ArgumentException), never skipped; a scenario not run yet is kept with a note (not green), and a selection with nothing left is refused.
    /// </summary>
    public static Plan Translate(JsonObject catalog, string tool, string variant, string[] skills, string[] groups, string[] scenarioIds)
    {
        string[] tools = Tools(catalog);
        if (!tools.Contains(tool))
            throw new ArgumentException(SkillHint(catalog, tool) is { Length: > 0 } hint ? hint : $"no tool '{tool}' (the tools are {string.Join(", ", tools)})");
        if (variant is not ("published" or "ast")) throw new ArgumentException($"no variant '{variant}' (published or ast)");
        foreach (string skill in skills)
        {
            if (!Skills(catalog).Contains(skill)) throw new ArgumentException($"no skill '{skill}' (the skills are {string.Join(", ", Skills(catalog))})");
            if (!SkillTools(catalog, skill).Contains(tool)) throw new ArgumentException($"the skill {skill} has no scenarios for {tool} yet (its tools: {string.Join(", ", SkillTools(catalog, skill))})");
            if (!SkillVariants(catalog, skill).Contains(variant)) throw new ArgumentException($"the skill {skill} has no {variant} variant (its variants: {string.Join(", ", SkillVariants(catalog, skill))})");
            foreach (string needed in SkillRequires(catalog, skill))
                if (!skills.Contains(needed)) throw new ArgumentException($"the skill {skill} needs the skill {needed}: --skills {string.Join(",", skills.Append(needed).Distinct())}");
        }
        JsonObject runs = catalog["runs"]?[$"{tool}/{variant}"]?.AsObject() ?? throw new ArgumentException($"no handler runs {tool} {variant} yet (PLAN_DESKTOP_TEST_MATRIX.md section 7)");
        string pair = $"{tool}/{variant}";
        bool Offered(JsonObject s) => s["for"] is not JsonArray only || only.Any(x => x!.GetValue<string>() == pair);
        // the tool's and the ticked skills' scenarios; the groups of the tools outside the list (the panel's attach, restart, lifecycle, context, watcher) go with any tool, each naming its own handler
        var owned = new List<(string Owner, JsonObject Scenario)>();
        foreach (string owner in skills.Prepend(tool))
            foreach (var s in Resolve(catalog, owner).Values.Where(Offered)) owned.Add((owner, s));
        var outsideScenarios = new List<(string Owner, JsonObject Scenario)>();
        foreach (string outside in Outside(catalog).Where(o => OutsideTools(catalog, o).Contains(tool)))
            foreach (var s in Resolve(catalog, outside).Values.Where(Offered)) outsideScenarios.Add((outside, s));
        string GroupOf(JsonObject s) => s["group"]!.GetValue<string>();
        string IdOf(JsonObject s) => s["id"]!.GetValue<string>();
        var ownGroups = owned.Select(o => GroupOf(o.Scenario)).Distinct().ToList();
        var outsideGroups = outsideScenarios.Select(o => GroupOf(o.Scenario)).Distinct().ToList();
        foreach (string g in groups)
        {
            if (!ownGroups.Contains(g) && !outsideGroups.Contains(g))
            {
                string? owner = OwnerOf(catalog, g);
                if (owner != null && Skills(catalog).Contains(owner) && !skills.Contains(owner)) throw new ArgumentException($"the group '{g}' is the skill {owner}'s: add --skills {string.Join(",", skills.Concat(SkillRequires(catalog, owner)).Append(owner).Distinct())}");
                throw new ArgumentException($"{tool} {variant} has no group '{g}' (its groups: {string.Join(", ", ownGroups.Concat(outsideGroups))})");
            }
            if (ownGroups.Contains(g) && !runs.ContainsKey(g)) throw new ArgumentException($"no handler runs the group '{g}' of {tool} {variant} yet (PLAN_DESKTOP_TEST_MATRIX.md section 7)");
        }
        foreach (string id in scenarioIds)
            if (!owned.Any(o => IdOf(o.Scenario) == id) && !outsideScenarios.Any(o => IdOf(o.Scenario) == id))
            {
                var elsewhere = catalog["scenarios"]!.AsArray().FirstOrDefault(n => n!["id"]!.GetValue<string>() == id && Skills(catalog).Contains(n["from"]!.GetValue<string>()));
                string? owner = elsewhere?["from"]?.GetValue<string>();
                if (owner != null && Skills(catalog).Contains(owner) && !skills.Contains(owner)) throw new ArgumentException($"the scenario {id} is the skill {owner}'s: add --skills {string.Join(",", skills.Concat(SkillRequires(catalog, owner)).Append(owner).Distinct())}");
                throw new ArgumentException($"{tool} {variant}{(skills.Length > 0 ? " with " + string.Join(", ", skills) : "")} has no scenario '{id}'");
            }
        var notes = new List<string>();
        var chosenGroups = groups.Length > 0 ? groups.ToList() : ownGroups.Where(runs.ContainsKey).ToList();
        if (groups.Length == 0)
            foreach (string g in ownGroups.Where(g => !runs.ContainsKey(g) && (catalog["variantOnly"]?[g]?.GetValue<string>() ?? variant) == variant))
                notes.Add($"not run: the group '{g}' has no runner case for {tool} {variant} yet");
        var picked = new List<(string Owner, JsonObject Scenario)>();
        foreach (var (owner, s) in owned.Concat(outsideScenarios))
        {
            string id = IdOf(s);
            if (!chosenGroups.Contains(GroupOf(s)) || (scenarioIds.Length > 0 && !scenarioIds.Contains(id))) continue;
            if (Strings(catalog["unverified"]?[owner]).Contains(id)) notes.Add($"first run: {id} of {owner} has not run yet (not green until it passes)");
            picked.Add((owner, s));
        }
        if (picked.Count == 0) throw new ArgumentException($"nothing to run for {tool} {variant}: the selection is empty");
        string[] handlers = picked.Select(p => p.Scenario["handler"] is JsonNode h ? h.GetValue<string>() : runs[GroupOf(p.Scenario)]!.GetValue<string>()).Distinct().ToArray();
        return new Plan(handlers, picked.Select(p => IdOf(p.Scenario)).ToArray(), picked.Select(p => p.Owner).ToArray(), notes.ToArray());
    }

    /// <summary>The lines --groups prints: per tool and variant its groups (with the scenario ids) and the handler that runs each, then each skill's groups with the variants it has and the
    /// skills it needs, then the panel's groups, which go with any tool.</summary>
    public static IEnumerable<string> GroupLines(JsonObject catalog)
    {
        var described = Describe(catalog)["tools"]!.AsObject();
        IEnumerable<string> Lines(string owner, string variant, JsonObject runs, string prefix = "   ")
        {
            foreach (var g in described[owner]!["groups"]!.AsArray())
            {
                string name = g!["name"]!.GetValue<string>();
                if (catalog["variantOnly"]?[name]?.GetValue<string>() is string only && only != variant) continue;
                string by = runs[name] is JsonNode h ? "runs through " + h.GetValue<string>() : "no handler yet";
                yield return $"{prefix}{name,-14} {string.Join(",", g["scenarios"]!.AsArray().Select(x => x!["id"]!.GetValue<string>())),-40} {by}";
            }
        }
        foreach (string tool in Tools(catalog))
            foreach (string variant in new[] { "published", "ast" })
            {
                var runs = described[tool]!["variants"]![variant]!.AsObject();
                if (runs.Count == 0) continue;
                yield return $"{tool} {variant}";
                foreach (string line in Lines(tool, variant, runs)) yield return line;
            }
        foreach (string skill in Skills(catalog))
        {
            string needs = SkillRequires(catalog, skill) is { Length: > 0 } r ? $", needs {string.Join(", ", r)}" : "";
            yield return $"skill {skill} (--skills {skill}{needs}; variants {string.Join(", ", SkillVariants(catalog, skill))})";
            foreach (string variant in SkillVariants(catalog, skill))
                foreach (string line in Lines(skill, variant, described[skill]!["variants"]![variant]!.AsObject(), $"   {variant,-9} ")) yield return line;
        }
        foreach (string outside in Outside(catalog))
        {
            yield return $"{outside}: with any tool";
            foreach (var g in described[outside]!["groups"]!.AsArray())
                yield return $"   {g!["name"]!.GetValue<string>(),-14} {string.Join(",", g["scenarios"]!.AsArray().Select(x => x!["id"]!.GetValue<string>()))}";
        }
    }

    /// <summary>The catalog as --list-options reports it: per owner (the tools, the skills, the panel) its groups with their scenarios (id, title, steps, whether it has run) and per variant
    /// the runner case of each group (a skill's: the runner cases of the tool for its groups, for the variants the skill has); then the tools, and the skills with their variants and requires.</summary>
    public static JsonObject Describe(JsonObject catalog)
    {
        var tools = new JsonObject();
        string[] skills = Skills(catalog);
        foreach (string owner in Tools(catalog).Concat(skills).Concat(Outside(catalog)))
        {
            var resolved = Resolve(catalog, owner);
            var unverified = Strings(catalog["unverified"]?[owner]).ToHashSet();
            var groups = new JsonArray();
            var order = catalog["groups"]!.AsObject().Select(kv => kv.Key).ToList();   // the groups are listed in the catalog's own order (harness-ast right after harness)
            foreach (var g in resolved.Values.GroupBy(s => s["group"]!.GetValue<string>()).OrderBy(g => order.IndexOf(g.Key)))
            {
                var scenarios = new JsonArray();
                foreach (var s in g)
                    scenarios.Add(new JsonObject { ["id"] = s["id"]!.GetValue<string>(), ["title"] = s["title"]?.GetValue<string>() ?? "", ["steps"] = ReportedSteps((s["steps"]?.AsArray() ?? new JsonArray()).Select(x => x?["do"]?.GetValue<string>() ?? "")), ["verified"] = !unverified.Contains(s["id"]!.GetValue<string>()), ["handler"] = s["handler"]?.DeepClone(), ["for"] = s["for"]?.DeepClone() });
                groups.Add(new JsonObject { ["name"] = g.Key, ["scenarios"] = scenarios });
            }
            var variants = new JsonObject();
            foreach (string v in new[] { "published", "ast" })
            {
                if (!skills.Contains(owner)) { variants[v] = catalog["runs"]?[$"{owner}/{v}"]?.DeepClone() ?? new JsonObject(); continue; }
                var ofSkill = new JsonObject();
                if (SkillVariants(catalog, owner).Contains(v))
                    foreach (string tool in Tools(catalog))
                        foreach (string g in SkillGroups(catalog, owner))
                            if (catalog["runs"]?[$"{tool}/{v}"]?[g] is JsonNode h && !ofSkill.ContainsKey(g)) ofSkill[g] = h.DeepClone();
                variants[v] = ofSkill;
            }
            tools[owner] = new JsonObject { ["groups"] = groups, ["variants"] = variants, ["variantOnly"] = catalog["variantOnly"]?.DeepClone() };
        }
        var skillInfo = new JsonObject();
        foreach (string skill in skills)
            skillInfo[skill] = new JsonObject { ["groups"] = new JsonArray(SkillGroups(catalog, skill).Select(x => (JsonNode?)x).ToArray()), ["variants"] = new JsonArray(SkillVariants(catalog, skill).Select(x => (JsonNode?)x).ToArray()), ["requires"] = new JsonArray(SkillRequires(catalog, skill).Select(x => (JsonNode?)x).ToArray()), ["tools"] = new JsonArray(SkillTools(catalog, skill).Select(x => (JsonNode?)x).ToArray()) };
        return new JsonObject { ["tools"] = tools, ["toolNames"] = new JsonArray(Tools(catalog).Select(x => (JsonNode?)x).ToArray()), ["skills"] = skillInfo, ["gaps"] = catalog["gaps"]!.DeepClone(),
            ["sharedGroups"] = new JsonArray(SharedGroups(catalog).Select(x => (JsonNode?)x).ToArray()),
            ["outsideTools"] = new JsonObject(Outside(catalog).Select(o => new KeyValuePair<string, JsonNode?>(o, new JsonArray(OutsideTools(catalog, o).Select(x => (JsonNode?)x).ToArray())))) };
    }
}

/// <summary>
/// --stage (PLAN_DESKTOP_TEST_MATRIX.md 5c): the latest tool goes into its test folder under ArshuToolsTest before a run. The folder is precreated on every PC and
/// only checked here (a missing folder is an error naming it, never created). Every variant gets the same layout: csharp/Tools/Arshu&lt;Tool&gt;/ and csharp/Tools/ArshuCost/ (published: the inlined single-file
/// source and the cost reader source; AST: both published as binaries) and skills/ (the tool's skills).
/// The plan is a function of its input alone; Run holds the effects.
/// </summary>
static class StageFolder
{
    internal sealed record Step(string Kind, string From, string To);

    /// <summary>The desktop tools and the Launcher Web sibling: the same layout and rules (published = the inlined .cs only, AST = binaries only, per platform folder).</summary>
    internal static readonly string[] Tools = { "launcher", "session", "editor", "launcherweb" };

    /// <summary>The staging plan of a tool and its skills: the Launcher with the Editor skill stages the Editor's folder (Launcher AST, Host, Editor), with the Session skill the Host's
    /// (Launcher AST, Host), else the tool's own. The plans keep the names session and editor; for the runner they are skills, never tools (PLAN_DESKTOP_TEST_MATRIX.md section 7). Pure.</summary>
    internal static string ToolOf(string tool, IReadOnlyCollection<string> skills) =>
        tool != "launcher" ? tool : skills.Contains("editor") ? "editor" : skills.Contains("session") ? "session" : tool;

    private const string Cost = "ArshuCostAST.cs";

    /// <summary>The skills a tool's folder carries (found by walking up from the tool file), all in skills/.</summary>
    private static string[] SkillsOf(string tool) => tool switch
    {
        "launcher" => new[] { "skills/arshu-browser", "skills/arshu-launcher" },
        "session" => new[] { "skills/arshu-session", "skills/arshu-browser", "skills/arshu-launcher" },
        "launcherweb" => new[] { "skills/arshu-browser", "skills/arshu-launcher-web" },
        "editor" => new[] { "skills/arshu-editor", "skills/arshu-editor-assist", "skills/arshu-editor-meta", "skills/arshu-session", "skills/arshu-browser", "skills/arshu-launcher" },
        _ => new[] { "skills/arshu-editor", "skills/arshu-editor-assist", "skills/arshu-editor-meta" },
    };

    /// <summary>The steps that bring the latest tool into folder, the same layout for every variant: csharp/Tools/Arshu&lt;Tool&gt;/ and csharp/Tools/ArshuCost/ hold the tool and the cost reader
    /// (copies of the inlined source for a published variant, published binaries for an AST variant), skills/ the tool's skills. Paths are relative (From to the repository root, To to folder).</summary>
    internal static Step[] Plan(string tool, string variant, string platform)
    {
        string name = tool switch { "launcher" => "Launcher", "session" => "Session", "editor" => "Editor",
            "launcherweb" => "LauncherWeb", _ => throw new ArgumentException($"no tool '{tool}' ({string.Join(", ", Tools)})") };
        if (tool == "session") return SessionPlan(variant, platform);
        if (tool == "editor") return EditorPlan(variant, platform);
        var steps = new List<Step>();
        if (variant == "published")
        {
            if (tool == "editor") throw new ArgumentException("the Editor has no published variant (ast only)");
            steps.Add(new Step("copy", $"CI/Analysis/runToolsInline/runArshu{name}.cs", $"csharp/Tools/Arshu{name}/runArshu{name}.cs"));
            // the reader is run from source (dotnet run) and includes csharp/ArshuCore: like the tool it is staged as its inlined single file, so no Core file sits beside it
            steps.Add(new Step("copy", $"CI/Analysis/runToolsInline/{Cost}", $"csharp/Tools/ArshuCost/{Cost}"));
        }
        else if (variant == "ast")
        {
            steps.Add(new Step("publish", $"csharp/Arshu{name}/runArshu{name}AST.cs", $"csharp/Tools/Arshu{name}/{platform}"));
            steps.Add(new Step("publish", $"csharp/ArshuCost/{Cost}", $"csharp/Tools/ArshuCost/{platform}"));
        }
        else throw new ArgumentException($"no variant '{variant}' (published or ast)");
        foreach (string skill in SkillsOf(tool)) steps.Add(new Step("skill", skill, "skills/" + Path.GetFileName(skill)));
        if (tool is not ("launcher" or "launcherweb") && variant == "ast") steps.Add(new Step("panel", "csharp/ArshuPanel/ArshuPanelAST.cs", $"csharp/Tools/ArshuPanel/{platform}"));   // the Launcher starts no panel (owner decision 991799e); a published folder is source only and holds no os binary folder
        return steps.ToArray();
    }

    /// <summary>The Session tool is retired (PLAN_HOST.md): its folder is the AST Launcher (it finds the arshu-session skill in skills/ by itself, the published Launcher does not), the Host and the cost reader,
    /// as binaries, the Panel AST, and the skills arshu-session, arshu-browser and arshu-launcher; both variants stage the same folder.</summary>
    private static Step[] SessionPlan(string variant, string platform)
    {
        if (variant is not ("published" or "ast")) throw new ArgumentException($"no variant '{variant}' (published or ast)");
        var steps = new List<Step>
        {
            new("publish", "csharp/ArshuLauncher/runArshuLauncherAST.cs", $"csharp/Tools/ArshuLauncher/{platform}"),
            new("publish", "csharp/ArshuHost/ArshuHostAST.cs", $"csharp/Tools/ArshuHost/{platform}"),
            new("publish", $"csharp/ArshuCost/{Cost}", $"csharp/Tools/ArshuCost/{platform}"),
        };
        foreach (string skill in SkillsOf("session")) steps.Add(new Step("skill", skill, "skills/" + Path.GetFileName(skill)));
        steps.Add(new Step("panel", "csharp/ArshuPanel/ArshuPanelAST.cs", $"csharp/Tools/ArshuPanel/{platform}"));   // the Host folder carries the Panel (it finds the Launcher's session.json endpoint itself)
        return steps.ToArray();
    }

    /// <summary>The Editor AST is the page server beside a Launcher session (PLAN_HOST_EDITOR.md): its folder holds the AST Launcher (it opens the terminal, the harness and the browser), the Host (capture,
    /// layout, restart, quit), the Editor and the cost reader as binaries, the Panel AST, and the skills arshu-editor, arshu-editor-assist, arshu-editor-meta, arshu-session, arshu-browser and arshu-launcher.
    /// The Editor has no published variant.</summary>
    private static Step[] EditorPlan(string variant, string platform)
    {
        if (variant == "published") throw new ArgumentException("the Editor has no published variant (ast only)");
        if (variant != "ast") throw new ArgumentException($"no variant '{variant}' (published or ast)");
        var steps = new List<Step>
        {
            new("publish", "csharp/ArshuLauncher/runArshuLauncherAST.cs", $"csharp/Tools/ArshuLauncher/{platform}"),
            new("publish", "csharp/ArshuHost/ArshuHostAST.cs", $"csharp/Tools/ArshuHost/{platform}"),
            new("publish", "csharp/ArshuEditor/ArshuEditorAST.cs", $"csharp/Tools/ArshuEditor/{platform}"),
            new("publish", $"csharp/ArshuCost/{Cost}", $"csharp/Tools/ArshuCost/{platform}"),
        };
        foreach (string skill in SkillsOf("editor")) steps.Add(new Step("skill", skill, "skills/" + Path.GetFileName(skill)));
        steps.Add(new Step("panel", "csharp/ArshuPanel/ArshuPanelAST.cs", $"csharp/Tools/ArshuPanel/{platform}"));
        return steps.ToArray();
    }

    /// <summary>Why folder cannot take the plan (null: it can): it must exist already (precreated on every PC); the folders inside it are made by the steps.</summary>
    /// <summary>The platform folders (named as the Verification ones) under csharp/Tools/&lt;Tool&gt; that hold the binaries of an AST variant, the cost reader and the panel, so the platforms can be consolidated later.</summary>
    internal static readonly string[] Platforms = { "win64", "osxarm64", "linux64" };

    /// <summary>The platform folder of a rid; a rid with no platform folder is refused (it would stage a binary nobody collects).</summary>
    internal static string PlatformOfRid(string rid) => rid switch
    {
        "win-x64" => "win64", "osx-arm64" => "osxarm64", "linux-x64" => "linux64",
        _ => throw new ArgumentException($"no platform folder for {rid} (win64 = win-x64, osxarm64 = osx-arm64, linux64 = linux-x64)"),
    };

    /// <summary>The runtime identifier of this machine, the one the build tool names its binary with (the panel is built for this OS only; the others build on a host of that OS).</summary>
    internal static string LocalRid(bool windows, bool mac, bool arm64) => windows ? (arm64 ? "win-arm64" : "win-x64") : mac ? (arm64 ? "osx-arm64" : "osx-x64") : (arm64 ? "linux-arm64" : "linux-x64");

    /// <summary>The panel binary the build tool writes for a rid, and the name it gets in the test folder.</summary>
    internal static (string Built, string Staged) PanelFiles(string rid) => (
        $"csharp/ArshuPanel/ArshuPanelAST/ArshuPanelAST-{rid}" + (rid.StartsWith("win") ? ".exe" : ""),
        "ArshuPanelAST" + (rid.StartsWith("win") ? ".exe" : ""));

    internal static string? FolderProblem(string folder) =>
        Directory.Exists(folder) ? null : $"the test folder {folder} does not exist: it is precreated on every PC, create it first (an empty folder, or the tool's hub repository cloned)";

    /// <summary>Stages the folder; returns 0 on success. root is this repository.</summary>
    internal static int Run(string root, string tool, string variant, string folder)
    {
        Step[] plan;
        try { plan = Plan(tool, variant, PlatformOfRid(LocalRid(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64))); }
        catch (ArgumentException e) { Console.WriteLine($"Error: {e.Message}"); return 1; }
        if (FolderProblem(folder) is { } problem) { Console.WriteLine($"Error: {problem}"); return 1; }
        // The inlining (and its check, which runs each tool twice for its --help: 13 to 29 s, measured 2026-12-08) is done again only when a source it reads has changed since
        // the last staging that passed: the stamp holds every source's path, length and time of writing.
        string stampFile = Path.Combine(root, "CI", "Analysis", "runToolsInline", "staged-published.stamp");
        string stamp = variant == "published" ? SourceStamp(root) : "";
        bool current = variant == "published" && File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp
            && plan.Where(step => step.Kind != "skill" && step.Kind != "panel").All(step => File.Exists(Path.Combine(root, step.From)));
        if (current) Console.WriteLine("   the inlined single files are current (no source changed since the last staging): not inlined again");
        if (variant == "published" && !current)
        {
            if (Exec(root, "dotnet", "run", "CI/runToolsInline.cs", "--", "--check") != 0) { Console.WriteLine("Error: the inlining check failed; the published single files are not current"); return 1; }
            // the cost reader has no --help to compare (its usage does not name its path), so it is inlined without the check; it must still compile, which running it shows
            if (Exec(root, "dotnet", "run", "CI/runToolsInline.cs", "--", $"csharp/ArshuCost/{Cost}") != 0) { Console.WriteLine("Error: the cost reader could not be inlined"); return 1; }
            Directory.CreateDirectory(Path.GetDirectoryName(stampFile)!);
            File.WriteAllText(stampFile, stamp);
        }
        try { return Place(root, folder, plan); }
        // a file of the folder that could not be replaced (Remove says which and why): reported, not an unhandled exception (exit 0xE0434352 with no text in the run's log, 2026-12-09)
        catch (IOException e) { Console.WriteLine($"Error: {e.Message}"); return 1; }
    }

    /// <summary>Puts every step of the plan into the folder; 0 when all are in place.</summary>
    private static int Place(string root, string folder, Step[] plan)
    {
        foreach (Step step in plan)
        {
            if (step.Kind == "panel")
            {
                if (StagePanel(root, Path.Combine(folder, step.To)) is { } panelProblem) { Console.WriteLine($"Error: {panelProblem}"); return 1; }
                Console.WriteLine($"   staged {step.To}");
                continue;
            }
            string from = Path.Combine(root, step.From);
            if (step.Kind == "skill" ? !Directory.Exists(from) : !File.Exists(from)) { Console.WriteLine($"Error: {from} does not exist"); return 1; }
            if (step.Kind == "copy")
            {
                string to = Path.Combine(folder, step.To);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                // a file that is already the same is left alone: written again it gets a new time, and the harness's `dotnet run` builds it again
                if (!File.Exists(to) || !File.ReadAllBytes(from).AsSpan().SequenceEqual(File.ReadAllBytes(to))) File.Copy(from, to, true);
                foreach (string stale in Stale(Path.GetDirectoryName(to)!, new[] { Path.GetFileName(to) })) Console.WriteLine($"   removed {stale} (not staged: an older name or an older build)");
                Console.WriteLine($"   staged {step.To}");
            }
            else if (step.Kind == "skill")
            {
                int files = CopySkill(from, Path.Combine(folder, step.To));
                foreach (string stale in StaleSkillFiles(from, Path.Combine(folder, step.To))) Console.WriteLine($"   removed {stale} (no longer in the skill)");
                Console.WriteLine($"   staged {step.To} ({files} file(s))");
            }
            else
            {
                string to = Path.Combine(folder, step.To);
                Directory.CreateDirectory(to);
                foreach (string stale in Stale(to, Array.Empty<string>())) Console.WriteLine($"   removed {stale} (the binary is published again)");
                if (Exec(root, "dotnet", "publish", from, "-o", to, "-p:PublishAot=true", "-p:DebugType=none", "-p:DebugSymbols=false") != 0) { Console.WriteLine($"Error: dotnet publish of {step.From} failed"); return 1; }
                foreach (string pdb in Directory.GetFiles(to, "*.pdb")) File.Delete(pdb);   // the native linker writes one whatever DebugType says; a test folder holds the binary only
                Console.WriteLine($"   published {step.From} into {step.To}");
            }
        }
        return 0;
    }

    /// <summary>Builds the panel as a NativeAOT binary with the build tool (SDL embedded) for this machine's rid and copies it into to; null when done, else why not.</summary>
    private static string? StagePanel(string root, string to)
    {
        string rid = LocalRid(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64);
        var (built, staged) = PanelFiles(rid);
        if (Exec(root, "dotnet", "run", "csharp/ArshuBuild/ArshuBuildAST.cs", "--", "--panel", "--rid", rid) != 0) return "the panel build failed";
        if (!File.Exists(Path.Combine(root, built))) return $"the build wrote no {built}";
        Directory.CreateDirectory(to);
        File.Copy(Path.Combine(root, built), Path.Combine(to, staged), true);
        return null;
    }

    /// <summary>
    /// Removes the files of a staged tool folder that the plan does not put there (keep: the names it does), so a renamed tool or reader (runArshuCostAST.cs beside ArshuCostAST.cs, seen
    /// 2026-12-08) leaves nothing behind. Kept too: the tool's defaults file (*.json, its saved choices) and the .gitkeep that holds an empty platform folder. Only files of the folder itself:
    /// the platform folders under it hold the binaries of the other systems. Returns the names removed.
    /// </summary>
    private static List<string> Stale(string dir, IReadOnlyCollection<string> keep)
    {
        var removed = new List<string>();
        if (!Directory.Exists(dir)) return removed;
        foreach (string file in Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            if (keep.Contains(name) || name == ".gitkeep" || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            Remove(file);
            removed.Add(name);
        }
        return removed;
    }

    /// <summary>
    /// Deletes a file of a staged tool folder. Windows does not delete a binary that runs: a test's cost watcher outlives its session on purpose (it ends after its idle
    /// time), so a run started soon after another found ArshuCostAST.exe held and the runner ended on the exception (2026-12-09). What runs from this very file is the
    /// earlier run's own process and is stopped; a file still held after that is an IOException that names it.
    /// </summary>
    private static void Remove(string file)
    {
        try { File.Delete(file); return; }
        catch (Exception first) when (first is IOException or UnauthorizedAccessException)
        {
            foreach (int pid in StopRunning(file)) Console.WriteLine($"   stopped {Path.GetFileName(file)} (pid {pid}): an earlier run left it running from the folder");
            Exception last = first;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try { File.Delete(file); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { last = e; Thread.Sleep(500); }
            }
            throw new IOException($"{file} cannot be replaced ({last.Message}); something still holds it");
        }
    }

    /// <summary>Ends the processes whose program is this very file (the path, not only the name) and returns their ids.</summary>
    private static List<int> StopRunning(string file)
    {
        var stopped = new List<int>();
        string path = Path.GetFullPath(file);
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || !string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase)) continue;
                    process.Kill(true);
                    process.WaitForExit(5000);
                    stopped.Add(process.Id);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // it ended by itself meanwhile, or is not ours to read
            }
        }
        return stopped;
    }

    /// <summary>Removes the files of a staged skill that its source no longer has (the smoke tests are never staged). Returns their paths relative to the skill.</summary>
    private static List<string> StaleSkillFiles(string from, string to)
    {
        var removed = new List<string>();
        foreach (string file in Directory.GetFiles(to, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(to, file);
            if (File.Exists(Path.Combine(from, relative)) && !relative.EndsWith(".smoke.mjs", StringComparison.Ordinal)) continue;
            File.Delete(file);
            removed.Add(relative);
        }
        return removed;
    }

    /// <summary>Copies a skill folder file by file (the smoke tests stay behind); a file already identical is left alone. Returns the files now in place.</summary>
    /// <summary>The sources the inlining reads (the tools' and the Core's .cs files, the inliner itself), each as its path, length and time of writing: a change of any of them changes the text.</summary>
    internal static string SourceStamp(string root)
    {
        var lines = new List<string>();
        foreach (string folder in new[] { "csharp/ArshuLauncher", "csharp/ArshuLauncherWeb", "csharp/ArshuCost", "csharp/ArshuCore" })
        {
            string dir = Path.Combine(root, folder);
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.GetFiles(dir, "*.cs", SearchOption.TopDirectoryOnly))
                lines.Add($"{folder}/{Path.GetFileName(file)} {new FileInfo(file).Length} {File.GetLastWriteTimeUtc(file).Ticks}");
        }
        foreach (string file in new[] { "CI/runToolsInline.cs", "CI/StageFolder.cs" })
            if (File.Exists(Path.Combine(root, file))) lines.Add($"{file} {new FileInfo(Path.Combine(root, file)).Length} {File.GetLastWriteTimeUtc(Path.Combine(root, file)).Ticks}");
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    private static int CopySkill(string from, string to)
    {
        int files = 0;
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith(".smoke.mjs", StringComparison.Ordinal)) continue;
            string target = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target) || !File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(target))) File.Copy(f, target, true);
            files++;
        }
        return files;
    }

    private static int Exec(string dir, params string[] command)
    {
        var psi = new ProcessStartInfo(command[0]) { WorkingDirectory = dir, UseShellExecute = false };
        foreach (string a in command.Skip(1)) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        p.WaitForExit();
        return p.ExitCode;
    }
}

// The machine-readable side of the runToolsLocal runners (included with LocalEngine.cs): --list-options prints the options, cases and
// groups as one JSON document (the form of the arshu-test-local page is made from it, so the page cannot drift from the runner), and
// --events <file> appends one JSON line per event while the run goes on (run-start, handler-start, step, handler-end, run-end), which the page
// streams. A line is complete when it ends in a newline; seq counts from 1 so a reader that lost its connection asks for the lines after the last seq it saw.

partial class RunToolsLocal
{
    /// <summary>One command line option of the runner. Kind: flag, value, number, path, choice (Choices), list (a comma list of Choices), groups (group names), maintenance (a one-off job, not a test run) or managed (set by the page, never typed).</summary>
    internal sealed record Option(string Name, string Kind, string Summary, string[]? Choices = null);

    /// <summary>Every option RunMain parses; a unit test keeps this list and the parser equal.</summary>
    internal static readonly Option[] Options =
    {
        new("--group", "groups", "run these groups (the catalog's, with --tool; the Web runner's own groups without it)"),
        new("--harness", "list", "the harnesses of the run: the tool starts one harness, so every scenario goes through each named one in turn (claudeapp and codexapp are the Claude and Codex desktop apps: their scenarios drive the app window, the terminal ones are not run for them)", new[] { "claude", "codex", "pi", "claudeapp", "codexapp" }),
        new("--tool", "value", "launcher, the tool that launches (with --variant, --group = the catalog's groups and --scenario = ids); the panel's groups go with any tool"),
        new("--skills", "list", "the skills on the tool, whose own groups the run may take: session (the Host), editor (needs session); a skill is never a tool", new[] { "session", "editor" }),
        new("--variant", "choice", "published (the clone) or ast (this repository), with --tool", new[] { "published", "ast" }),
        new("--folder", "path", "the tool's folder (the published Launcher clone)"),
        new("--deploy", "path", "the deploy folder the groups fill"),
        new("--scenario", "value", "scenario ids of the groups, a comma list"),
        new("--retry-failed", "number", "run a failed scenario again this many times"),
        new("--stop-after", "number", "stop after this many failed scenarios"),
        new("--slowmo", "number", "milliseconds to wait after every step, so a person can watch"),
        new("--novideo", "flag", "do not record the video of the filmed scenarios"),
        new("--publish", "flag", "publish a passing run to the Launcher repository's Verification folder"),
        new("--desktop-over-ssh", "flag", "run the desktop scenarios although this is an ssh login"),
        new("--yes", "flag", "answer yes to the cleanup question"),
        new("--groups", "maintenance", "print the groups of every tool and variant and what runs them"),
        new("--clean", "maintenance", "empty the deploy folder and stop its panel"),
        new("--index", "maintenance", "rebuild the Verification index"),
        new("--defer-recordings", "flag", "keep the film and the plan of its cuts in the platform folder's pending folder instead of cutting the recordings at the end of the run (--recordings cuts them)"),
        new("--recordings", "maintenance", "cut the recordings of the runs kept by --defer-recordings and write their pages and the index, with --folder"),
        new("--publish-only", "maintenance", "record and push the platform folder as it is"),
        new("--timings", "maintenance", "rewrite the timings"),
        new("--no-stage", "flag", "do not stage the latest tool into --folder before the run (a quick rerun of the build already staged)"),
        new("--stage", "maintenance", "put the latest tool into its test folder (published: the inlined source; ast: the published binaries), with --tool, --variant and --folder; no test runs"),
        new("--cleanup", "maintenance", "close the leftovers of earlier runs"),
        new("--list-options", "maintenance", "print the options and the groups as JSON"),
        new("--events", "managed", "append the run's events to this file, one JSON line each"),
        new("--shots", "managed", "write the recording and the screenshots of the run into this folder (default CI/Analysis/runToolsLocal/shots)"),
    };

    static string? EventsFile;
    static string EventHandler = "";
    static long EventSeq;
    static readonly object EventLock = new();

    static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

    /// <summary>The options and the groups (the catalog's under "desktop"; a runner with a groups file of its own lists those) as one JSON document.</summary>
    static string OptionsJson(GroupConfig config, IEnumerable<(string Name, string Summary, bool Desktop)> handlers, JsonObject catalog)
    {
        var options = new JsonArray();
        foreach (var o in Options)
        {
            var node = new JsonObject { ["name"] = o.Name, ["kind"] = o.Kind, ["summary"] = o.Summary };
            if (o.Choices != null) node["choices"] = Strings(o.Choices);
            options.Add(node);
        }
        var groupNodes = new JsonArray();
        foreach (var (name, g) in config.Groups)
            groupNodes.Add(new JsonObject { ["name"] = name, ["summary"] = g.Summary, ["default"] = config.Default.Contains(name), ["desktop"] = handlers.Any(h => g.Handlers.Contains(h.Name) && h.Desktop) });
        return new JsonObject { ["runner"] = Runner, ["options"] = options, ["groups"] = groupNodes, ["desktop"] = catalog }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Appends one event line to the --events file; with no file there is no event. Values are strings, numbers, booleans or string lists.</summary>
    internal static void Emit(string type, params (string Key, object? Value)[] fields)
    {
        if (EventsFile == null) return;
        lock (EventLock)
        {
            var line = new JsonObject { ["seq"] = ++EventSeq, ["t"] = DateTime.UtcNow.ToString("o"), ["type"] = type };
            if (EventHandler.Length > 0 && (type == "step" || type == "handler-end")) line["handler"] = EventHandler;
            foreach (var (key, value) in fields)
                line[key] = value switch
                {
                    null => null,
                    string s => JsonValue.Create(s),
                    bool b => JsonValue.Create(b),
                    int i => JsonValue.Create(i),
                    long l => JsonValue.Create(l),
                    IEnumerable<string> list => Strings(list),
                    _ => JsonValue.Create(value.ToString()),
                };
            File.AppendAllText(EventsFile, line.ToJsonString() + "\n");
        }
    }

    /// <summary>Creates the --events file's folder and empties the file: one file is one run.</summary>
    internal static void StartEvents(string file)
    {
        EventsFile = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(EventsFile)!);
        File.WriteAllText(EventsFile, "");
        EventSeq = 0;
    }
}

// The shared engine of runToolsLocal.cs and runToolsLocalWeb.cs: both #:include it and give it their handlers, their groups file (the Web runner) and
// their report folder (Handlers, Runner). It has no Main of its own; RunMain is what each runner's Main calls. One word names what a person picks: a GROUP,
// a named set of scenarios (CI/Scenarios.json); a handler is the code that runs one or more groups and is never typed.

/// <summary>
/// The Arshu tools tested on this machine's desktop, from a deploy folder that is cleaned and filled again for every handler. The
/// folder (default: ArshuToolsDeploy beside the repository, --deploy for another) is where a user would keep the tools: the
/// tool files and the panel side by side, and the session's own .arshu folder.
///
/// Every click is an endpoint call and is validated by its positive effect (a file written, a position changed, a port freed);
/// a refused call fails the scenario. The mouse is the owner's: dragging the panel is not automated here.
/// Desktop only: a run over ssh is NOT RUN (no helper windows over ssh). A scenario that cannot run is NOT RUN, never green.
/// The files come from the working tree (uncommitted changes are tested; this runner checks work in progress).
///
/// Usage (from the repository root):
///   dotnet run CI/runToolsLocal.cs -- --tool launcher --variant published --group harness          one group (comma separated for several)
///   dotnet run CI/runToolsLocal.cs -- --tool launcher --variant ast --group terminal --scenario T1,T2  some scenarios of a group
///   dotnet run CI/runToolsLocal.cs -- --tool launcher --variant ast --skills session,editor          the tool with skills: their own groups too (a skill is never a tool)
///   dotnet run CI/runToolsLocal.cs -- --tool launcher --variant published                          every group the variant can run
///   dotnet run CI/runToolsLocal.cs -- --tool launcher --variant ast --group restart                the panel's groups (restart, lifecycle, context, watcher) go with any tool
///   dotnet run CI/runToolsLocal.cs -- --groups                                                    the groups of every tool and variant, and what runs them
///   dotnet run CI/runToolsLocal.cs -- --clean                                                     empty the deploy folder and stop its panel
///   dotnet run CI/runToolsLocal.cs -- --harness codex --deploy D:\scratch
/// Report: the table on the console and CI/Analysis/runToolsLocal/ToolsLocalReport.md (ignored by git).
/// Exit 1 when a scenario fails; NOT RUN scenarios are listed and do not fail the run.
/// </summary>
partial class RunToolsLocal
{
    sealed record Step(string Name, bool Pass, string Detail, long Ms);

    sealed class Handler
    {
        public string Name = "", Summary = "";
        public Func<Ctx, bool> Run = _ => true;     // false: NOT RUN (Ctx.NotRunReason says why)
        /// <summary>False for a handler that only runs processes and talks to them over localhost or files (no window, no desktop): it runs over ssh and on a disconnected desktop.</summary>
        public bool Desktop = true;
    }

    sealed class Ctx
    {
        public string Root = "", Deploy = "", Harness = "claude";
        /// <summary>The folder under .arshu/ that holds the tool's session.json (arshu-session, arshu-editor): the tool a case runs sets it.</summary>
        public string Folder = "arshu-session";
        public List<Step> Steps = new();
        public string NotRunReason = "";
        readonly Stopwatch clock = Stopwatch.StartNew();
        long last;

        /// <summary>An exception as a step's failure: its type, its message and where it was thrown (an AggregateException by its inner one).</summary>
        public static string Thrown(Exception e)
        {
            Exception cause = e is AggregateException { InnerException: { } inner } ? inner : e;
            string at = (cause.StackTrace ?? "").Split((char)10).FirstOrDefault()?.Trim() ?? "";
            return cause.GetType().Name + ": " + cause.Message + (at.Length > 0 ? " (" + at + ")" : "");
        }

        /// <summary>One validated step: the check returns null when it passed, else why not. detail, when given, is read after a pass (what the page said), instead of passed.</summary>
        public bool Check(string name, Func<string?> check, string passed = "", Func<string>? detail = null)
        {
            string? failure;
            try { failure = check(); }
            // any exception of a step is that step's failure, shown with its type and where it was thrown: an exception that left the runner ended the run with every step
            // before it PASS and no FAIL at all (2026-12-08: a NotSupportedException of the terminal read, the page showed the scenario's steps as passed)
            catch (Exception e) { failure = Thrown(e); }
            long now = clock.ElapsedMilliseconds;
            string shown = failure ?? (detail?.Invoke() ?? passed);
            Steps.Add(new Step(name, failure == null, shown, now - last));
            Emit("step", ("name", name), ("pass", failure == null), ("detail", shown), ("ms", now - last));
            Console.WriteLine($"   {(failure == null ? "PASS" : "FAIL")}  {name,-40} {now - last,6} ms  {shown}");   // live: a long case is not silent
            last = now;
            if (SlowMo > 0) Thread.Sleep(SlowMo);   // so a person can watch
            return failure == null;
        }
    }

    /// <summary>True when one of the named handlers needs the desktop (windows, mouse, keys); the cost watcher's does not.</summary>
    internal static bool NeedsDesktop(IEnumerable<string> names)
    {
        var wanted = names.ToHashSet();
        return Handlers.Any(c => wanted.Contains(c.Name) && c.Desktop);
    }

    /// <summary>The handlers of the runner that includes this engine.</summary>
    static partial Handler[] Handlers { get; }
    /// <summary>The runner's file name without .cs: its groups file (CI/&lt;Runner&gt;.json) and its report folder.</summary>
    static partial string Runner { get; }

    sealed record Group(string Summary, List<string> Handlers);
    sealed record GroupConfig(List<string> Default, Dictionary<string, Group> Groups);

    /// <summary>The runner's groups file beside this file (the Web runner's runToolsLocalWeb.json: each group names one handler); a runner without one (runToolsLocal: its groups are the catalog's) has no groups of its own. Every handler must be in a group and every listed handler must exist.</summary>
    static GroupConfig LoadGroups(string here, out string? problem)
    {
        problem = null;
        var empty = new GroupConfig(new(), new());
        string path = Path.Combine(here, Runner + ".json");
        if (!File.Exists(path)) return empty;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var cfg = new GroupConfig(new(), new());
        foreach (var d in doc.RootElement.GetProperty("default").EnumerateArray()) cfg.Default.Add(d.GetString()!);
        foreach (var p in doc.RootElement.GetProperty("groups").EnumerateObject())
            cfg.Groups[p.Name] = new Group(p.Value.GetProperty("summary").GetString() ?? "", p.Value.GetProperty("handlers").EnumerateArray().Select(e => e.GetString()!).ToList());
        var known = Handlers.Select(c => c.Name).ToHashSet();
        var bad = cfg.Groups.Values.SelectMany(g => g.Handlers).Where(n => !known.Contains(n)).Distinct().ToList();
        var ungrouped = known.Except(cfg.Groups.Values.SelectMany(g => g.Handlers)).ToList();
        var badDefault = cfg.Default.Where(n => !cfg.Groups.ContainsKey(n)).ToList();
        if (bad.Count > 0) problem = $"{Runner}.json lists unknown handler(s): {string.Join(", ", bad)}.";
        else if (ungrouped.Count > 0) problem = $"{Runner}.json: handler(s) in no group: {string.Join(", ", ungrouped)}.";
        else if (badDefault.Count > 0) problem = $"{Runner}.json: default names unknown group(s): {string.Join(", ", badDefault)}.";
        return cfg;
    }

    internal static int RunMain(string[] args)
    {
        // This runner may be started from a harness's shell; what it starts is a launch of its own (shell-executed processes inherit this
        // environment), except the harness route, which restores them: that is what a tool run by a harness sees.
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(IsHarnessMarker).ToList())
        {
            HarnessEnvironment[name] = Environment.GetEnvironmentVariable(name)!;
            Environment.SetEnvironmentVariable(name, null);
        }
        Environment.SetEnvironmentVariable(CostRefreshVariable, CostRefreshSeconds);   // inherited by every tool and harness this run starts; the terminals are told in their command (CdpSet)
        // the launchers read the site's skill catalog once a day: a run does not, unless the caller named a catalog (as the behaviour tests, ToolsTestKit)
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(SkillsCatalogVariable))) Environment.SetEnvironmentVariable(SkillsCatalogVariable, "off");
        string handlerNames = "", deploy = "", harness = "claude";
        bool recordVideo = true;
        bool clean = false, listGroups = false, indexOnly = false, cleanupOnly = false, timingsOnly = false, yes = false;
        string? publishOnly = null;
        bool listOptions = false, stage = false, noStage = false, recordingsOnly = false;
        string groups = "", variant = "", skillsArg = "";
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--group" && i + 1 < args.Length) groups = args[++i];
            else if (a == "--groups") listGroups = true;
            else if (a == "--deploy" && i + 1 < args.Length) deploy = args[++i];
            else if (a == "--harness" && i + 1 < args.Length) harness = args[++i];
            else if (a == "--folder" && i + 1 < args.Length) FolderArg = Path.GetFullPath(args[++i]);
            else if (a == "--tool" && i + 1 < args.Length) ToolName = args[++i];
            else if (a == "--variant" && i + 1 < args.Length) variant = args[++i];
            else if (a == "--skills" && i + 1 < args.Length) skillsArg = args[++i];
            else if (a == "--scenario" && i + 1 < args.Length) ScenarioFilter = args[++i];
            else if (a == "--retry-failed" && i + 1 < args.Length) RetryFailed = int.Parse(args[++i]);
            else if (a == "--stop-after" && i + 1 < args.Length) StopAfter = int.Parse(args[++i]);
            else if (a == "--slowmo" && i + 1 < args.Length) SlowMo = int.Parse(args[++i]);
            else if (a == "--novideo") recordVideo = false;
            else if (a == "--publish") PublishResults = true;
            else if (a == "--desktop-over-ssh") DesktopOverSsh = true;
            else if (a == "--index") indexOnly = true;
            else if (a == "--defer-recordings") DeferRecordings = true;
            else if (a == "--recordings") recordingsOnly = true;
            else if (a == "--publish-only" && i + 1 < args.Length) publishOnly = args[++i];
            else if (a == "--timings") timingsOnly = true;
            else if (a == "--cleanup") cleanupOnly = true;
            else if (a == "--stage") stage = true;
            else if (a == "--no-stage") noStage = true;
            else if (a == "--yes") yes = true;
            else if (a == "--list-options") listOptions = true;
            else if (a == "--events" && i + 1 < args.Length) StartEvents(args[++i]);
            else if (a == "--shots" && i + 1 < args.Length) ShotsFolder = Path.GetFullPath(args[++i]);
            else if (a == "--clean") clean = true;
            else { Console.WriteLine($"Error: unknown argument '{a}'."); return 1; }
        }
        if (cleanupOnly) return CleanupLeftovers(yes) ? 0 : 1;
        if (timingsOnly) return RewriteTimings() ? 0 : 1;
        if (FolderArg != null && (indexOnly || recordingsOnly || publishOnly != null)) { LauncherRepo = FolderArg; RecordRepo = FolderArg; }   // the index and the publish are the Launcher repository's
        if (indexOnly) return BuildIndex(Path.Combine(VerificationRepo, "Verification")) ? 0 : 1;
        // --recordings: the runs kept by --defer-recordings are cut into their recordings and their pages written (the step after the run, with the verification record)
        if (recordingsOnly) return CutPendingRecordings() ? 0 : 1;
        // --publish-only "<summary>": records and pushes the platform folder as it is (the results of several runs, e.g. a chain and alone reruns of flaky cases); the summary says what it is made of
        if (publishOnly != null) return PublishVerification(publishOnly) ? 0 : 1;
        if (listOptions)
        {
            string optionsHere = Path.GetDirectoryName((string)AppContext.GetData("EntryPointFilePath")!)!;
            var optionConfig = LoadGroups(optionsHere, out string? optionProblem);
            if (optionProblem != null) { Console.WriteLine($"Error: {optionProblem}"); return 1; }
            Console.WriteLine(OptionsJson(optionConfig, Handlers.Select(c => (c.Name, c.Summary, c.Desktop)), DesktopCatalog.Describe(DesktopCatalog.Load(Path.Combine(optionsHere, "Scenarios.json")))));
            return 0;
        }
        string here = Path.GetDirectoryName((string)AppContext.GetData("EntryPointFilePath")!)!;
        string root = Path.GetFullPath(Path.Combine(here, ".."));
        // The tool is what launches (the Launcher); Session (the Host) and Editor are skills on it, never tools (owner, 2026-12-04; PLAN_DESKTOP_TEST_MATRIX.md section 7).
        string[] skills = skillsArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (ToolName is "session" or "host" or "editor")
        {
            string skill = ToolName == "host" ? "session" : ToolName;
            Console.WriteLine($"Error: {skill} is a skill, not a tool: --tool launcher --variant ast --skills {(skill == "editor" ? "session,editor" : skill)}.");
            return 1;
        }
        if (stage)
        {
            if (FolderArg == null || ToolName.Length == 0) { Console.WriteLine("Error: --stage needs --tool launcher (with --skills session, or session,editor, for the Host and the Editor) and --folder (the test folder under ArshuToolsTest)."); return 1; }
            return StageFolder.Run(root, StageFolder.ToolOf(ToolName, skills), variant.Length > 0 ? variant : "published", FolderArg);
        }
        Agents = harness.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (Agents.Length == 0 || Agents.Any(x => x is not ("claude" or "codex" or "pi" or "claudeapp" or "codexapp"))) { Console.WriteLine($"Error: --harness takes claude, codex, pi, claudeapp or codexapp, a comma list for several (got '{harness}')."); return 1; }
        harness = TerminalAgents.FirstOrDefault() ?? Agents[0];   // the cases that start one harness for the whole run take the first
        var ctx = new Ctx { Root = root, Harness = harness, Deploy = Path.GetFullPath(deploy.Length > 0 ? deploy : Path.Combine(root, "..", "ArshuToolsDeploy")) };
        // One run per deploy folder: another run (another session of this machine) would empty the folder under this one's cases and
        // fight for the browser port; the lock is held until this process ends, so a crashed run never leaves it behind.
        using var runLock = AcquireRunLock(ctx.Deploy, out string? lockBusy);
        if (runLock == null) { Console.WriteLine($"Error: {lockBusy}"); return 1; }
        // The DevTools port is chosen first and the machine-wide lock is the chosen port's: two runs on the same port are refused (a default run takes 9222 when it is free, so two default runs meet
        // there), while test lanes with a ARSHU_CDP_PORT each (and a deploy folder each) run side by side.
        if (ChooseCdpPort() is string portProblem) { Console.WriteLine($"Error: {portProblem}"); return 1; }
        using var portLock = AcquirePortLock(CdpPort, Path.GetTempPath(), out string? portBusy);
        if (portLock == null) { Console.WriteLine($"Error: {portBusy}"); return 1; }
        if (clean)
        {
            string? problem = CleanDeploy(ctx);
            Console.WriteLine(problem ?? $"cleaned {ctx.Deploy}");
            return problem == null ? 0 : 1;
        }
        // What runs is named by groups. --tool launcher with --variant, --skills, --group and --scenario: the catalog (CI/Scenarios.json) names the groups, their scenarios
        // and the handler that runs each; the panel's groups (restart, lifecycle, context, watcher) go with any tool. The Web runner has no catalog: its groups file names one handler
        // per group (--group G), and with none given its "default" groups run.
        var config = LoadGroups(here, out string? configProblem);
        if (configProblem != null) { Console.WriteLine($"Error: {configProblem}"); return 1; }
        var catalogFile = Environment.GetEnvironmentVariable("ARSHU_CATALOG") is { Length: > 0 } ownCatalog ? ownCatalog : Path.Combine(here, "Scenarios.json");   // ARSHU_CATALOG: a skill repository's own catalog (CI/Scenarios-<skill>.json), run by that repository's verify script
        if (listGroups)
        {
            if (config.Groups.Count > 0)
            {
                foreach (var (gname, g) in config.Groups) Console.WriteLine($"{gname,-34}{(config.Default.Contains(gname) ? " *" : "  ")} {g.Summary}");
                Console.WriteLine("* = runs by default");
            }
            else
                foreach (string line in DesktopCatalog.GroupLines(DesktopCatalog.Load(catalogFile))) Console.WriteLine(line);
            return 0;
        }
        // The machine's one gate lock (CI/ToolsGateLock.cs): a hand-run and a gate never run desktop tests beside each other; inside a gate the lock is the gate's.
        using var gateLock = ToolsGateLock.TryTakeOrInherit(Runner, out string? gateBusy);
        if (gateLock == null) { Console.WriteLine($"Error: {gateBusy}"); return 1; }
        string[] desktopTools = DesktopCatalog.Tools(DesktopCatalog.Load(catalogFile));
        bool catalogRun = config.Groups.Count == 0;   // runToolsLocal: groups are the catalog's; runToolsLocalWeb: the groups file's
        if (catalogRun && Array.IndexOf(desktopTools, ToolName) < 0) { Console.WriteLine($"Error: --tool {string.Join("|", desktopTools)} is needed, with --variant published|ast and --group (see --groups)."); return 1; }
        if (!catalogRun && (variant.Length > 0 || ToolName.Length > 0 || skills.Length > 0)) { Console.WriteLine("Error: this runner takes --group (see --groups), not --tool, --variant or --skills."); return 1; }
        if (catalogRun)
        {
            // The latest tool goes into its folder before the run, so a stale copy is never tested (--no-stage for a quick rerun of the same build).
            if (FolderArg != null && !noStage)
            {
                Console.WriteLine($"== staging {ToolName} {(variant.Length > 0 ? variant : "published")} into {FolderArg}");
                if (StageFolder.Run(root, StageFolder.ToolOf(ToolName, skills), variant.Length > 0 ? variant : "published", FolderArg) != 0) return 1;
            }
            try
            {
                CatalogTool = ToolName; CatalogVariant = variant.Length > 0 ? variant : "published";
                var plan = DesktopCatalog.Translate(DesktopCatalog.Load(catalogFile), ToolName, CatalogVariant, skills,
                    groups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), ScenarioFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                handlerNames = string.Join(",", plan.Handlers);
                ScenarioFilter = string.Join(",", plan.Scenarios);
                ScenarioOwners = plan.Scenarios.Zip(plan.Owners).ToDictionary(p => p.First, p => p.Second, StringComparer.OrdinalIgnoreCase);
                foreach (string note in plan.Notes) Console.WriteLine("   " + note);
                // every launcher records (owner, 2026-12-09): the Launcher AST and both Launcher Web variants keep their timings, pages and index in their own test folder as the
                // published Launcher does; with --skills the run holds scenarios of a skill, which only the published Launcher's record knows
                RecordsRun = FolderArg != null && (CatalogVariant == "published" && ToolName == "launcher" || skills.Length == 0);
                if (ToolName == "launcher" && CatalogVariant == "published") ToolName = "runArshuLauncher"; else ToolName = "";   // the Launcher recording and publishing keys on the published Launcher
            }
            catch (ArgumentException e) { Console.WriteLine($"Error: {e.Message}"); return 1; }
        }
        else
        {
            var names = groups.Length > 0 ? groups.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : config.Default.ToArray();
            var unknown = names.Where(n => !config.Groups.ContainsKey(n)).ToList();
            if (unknown.Count > 0) { Console.WriteLine($"Error: no group '{string.Join(",", unknown)}' (see --groups)."); return 1; }
            handlerNames = string.Join(",", names.SelectMany(n => config.Groups[n].Handlers).Distinct());
        }
        var wanted = Handlers.Where(c => handlerNames.Split(',').Contains(c.Name)).ToList();
        if (wanted.Count == 0) { Console.WriteLine($"Error: no group in '{groups}' runs anything (see --groups)."); return 1; }
        if (FolderArg != null && FolderProblem(wanted.Select(c => c.Name)) is { } folderProblem) { Console.WriteLine($"Error: {folderProblem}"); return 1; }
        bool needDesktop = Environment.GetEnvironmentVariable("ARSHU_PAGE_ONLY") != "1" && NeedsDesktop(wanted.Select(c => c.Name));   // ARSHU_PAGE_ONLY=1: an open session is used; no terminal is placed or minimised
        if (needDesktop && Environment.GetEnvironmentVariable("SSH_CONNECTION") is { Length: > 0 })
        {
            if (!DesktopOverSsh)
            {
                Console.WriteLine("NOT RUN: this is a run over ssh; desktop tests open windows and need the owner's desktop (--desktop-over-ssh runs them on the machine's own desktop session).");
                return 0;
            }
            Console.WriteLine("   --desktop-over-ssh: the tests open windows and send keys and clicks on this machine's desktop session");
        }

        if (needDesktop && DesktopProblem() is { } desktop)
        {
            Console.WriteLine($"FAIL (preflight, nothing was started): {desktop}");
            Emit("run-end", ("verdict", "FAIL"), ("reason", "preflight: " + desktop));
            return 1;
        }

        if (needDesktop && CloseEarlierRunTerminals(Path.Combine(root, "CI", "Analysis", "runToolsLocal", "started-terminals.json")) is { } earlierProblem)
        {
            Console.WriteLine($"FAIL (preflight, nothing was started): {earlierProblem}");
            Emit("run-end", ("verdict", "FAIL"), ("reason", "preflight: " + earlierProblem));
            return 1;
        }
        if (needDesktop) KillOrphanedRecorders();
        if (needDesktop) MinimiseOtherTerminals();

        var report = new StringBuilder($"# Arshu tools on the desktop\n\nDeploy folder: `{ctx.Deploy}`\n\n");
        var summary = new List<string>();
        bool allPass = true;
        Emit("run-start", ("runner", Runner), ("host", Environment.MachineName), ("os", RuntimeInformation.OSDescription), ("handlers", wanted.Select(w => w.Name).ToList()), ("scenarios", ScenarioFilter.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()), ("args", args.ToList()));
        foreach (var c in wanted)
        {
            Console.WriteLine($"== {c.Name}: {c.Summary}");
            EventHandler = c.Name;
            Emit("handler-start", ("handler", c.Name), ("summary", c.Summary));
            ctx.Steps = new List<Step>();
            ctx.NotRunReason = "";
            ctx.Folder = LauncherAstTool.Folder;
            string? problem = CleanDeploy(ctx);
            bool ran = problem == null, filmed = false, pageFilmed = false;
            if (problem != null) ctx.NotRunReason = problem;
            else
            {
                // every scenario run is filmed, whatever its tool and variant (Launcher, Launcher AST, Launcher Web): the run page plays the film; --novideo leaves it out, except for the
                // published Launcher, whose Verification recordings are cut from it
                filmed = (recordVideo && c.Name is "restart-click" or "scenarios" || LauncherScenarioCase(c)) && Environment.GetEnvironmentVariable("ARSHU_PAGE_ONLY") != "1";   // ARSHU_PAGE_ONLY=1: an open session is used and only its page is recorded (by the Host), no desktop film, nothing minimised
                // the film starts before anything of the test happens on the screen (owner, 2026-12-08), so the wait between the windows being minimised and the first terminal is on it
                // an exception outside a step (the desktop gone: wmctrl cannot open the display) is the case's failed step, not the end of the runner: it ended the run with
                // exit 134 and no verdict (aishpc, 2026-12-09); the cases after it still run and the run ends with its verdict
                try
                {
                    if (filmed) StartRecording(ctx, c.Name);
                    if (filmed && c.Name == "scenarios") HideOthers();   // the film shows the test, not the owner's other windows
                    ran = c.Run(ctx);
                }
                catch (Exception e) { ran = true; ctx.Check("the case ran to its end", () => Ctx.Thrown(e)); }
                // what follows the last step is timed too: it is part of the time from the click to the end
                var ending = Stopwatch.StartNew();
                double film = 0, panel = 0;
                try
                {
                    StopRecording(); film = ending.Elapsed.TotalSeconds;
                    AppDriverStop();
        if (PageFilming) { string pageFilm = StopPageFilm(ctx); if (pageFilm.Length > 0) { FilmFile = pageFilm; recorderWas = true; pageFilmed = true; } }
                    StopPanel(ctx); panel = ending.Elapsed.TotalSeconds;
                    RestoreOthers();
                    Console.WriteLine($"   after the steps: the film stopped in {film:0.0} s, the panel in {panel - film:0.0} s, the other windows restored in {ending.Elapsed.TotalSeconds - panel:0.0} s");
                }
                catch (Exception e) { ran = true; ctx.Check("the film, the panel and the other windows were put back", () => Ctx.Thrown(e)); }
            }
            bool pass = ran && ctx.Steps.Count > 0 && ctx.Steps.All(s => s.Pass);
            var after = Stopwatch.StartNew();
            if (ran && LauncherScenarioCase(c)) RecordTimings(ctx);
            double timed = after.Elapsed.TotalSeconds;
            if ((filmed || pageFilmed) && ran && LauncherScenarioCase(c)) PublishLauncherScenarios(ctx, FilmFile);
            Console.WriteLine($"   after the steps: the timings took {timed:0.0} s, the verification pages and recordings {after.Elapsed.TotalSeconds - timed:0.0} s");
            string verdict = !ran ? "NOT RUN" : pass ? "PASS" : "FAIL";
            if (ran && !pass) allPass = false;
            Emit("handler-end", ("verdict", verdict), ("reason", ran ? "" : ctx.NotRunReason));
            summary.Add($"{c.Name}: {verdict}{(ran ? "" : " (" + ctx.NotRunReason + ")")}");
            report.Append($"## {c.Name}: {verdict}\n\n{c.Summary}\n\n");
            if (!ran) { Console.WriteLine($"   NOT RUN  {ctx.NotRunReason}"); report.Append($"{ctx.NotRunReason}\n\n"); continue; }
            report.Append("| step | result | ms | detail |\n|---|---|---|---|\n");
            foreach (var s in ctx.Steps)
            {
                report.Append($"| {s.Name} | {(s.Pass ? "PASS" : "FAIL")} | {s.Ms} | {s.Detail.Replace("|", "/")} |\n");
            }
            report.Append('\n');
        }
        Console.WriteLine("== summary");
        foreach (var s in summary) Console.WriteLine($"   {s}");
        string dir = Path.Combine(root, "CI", "Analysis", Runner);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "ToolsLocalReport.md"), report.ToString());
        Console.WriteLine($"Report: {Path.Combine("CI", "Analysis", Runner, "ToolsLocalReport.md")}");
        Console.WriteLine(allPass ? "PASS" : "FAIL");
        EventHandler = "";
        Emit("run-end", ("verdict", allPass ? "PASS" : "FAIL"), ("report", Path.Combine("CI", "Analysis", Runner, "ToolsLocalReport.md")));
        if (PublishResults && allPass && (ToolName == "runArshuLauncher" || RecordsRun) && !PublishVerification(string.Join("; ", summary))) return 1;
        return allPass ? 0 : 1;
    }


    // ---- the screen: mouse, windows, screenshots, video ------------------------------------------------------------------

    /// <summary>Milliseconds to wait after every step (--slowmo), so a person can follow what is clicked.</summary>
    static int SlowMo;

    /// <summary>The harnesses of the run (--harness claude,codex,pi): the tool starts one harness, so a case that goes through several runs the tool once for each.</summary>
    static string[] Agents = { "claude" };
    /// <summary>The harnesses that run in a terminal (not the desktop apps claudeapp and codexapp): the cases that type into a terminal run for these only; the scenarios choose per scenario (LauncherScenarios.RunsFor).</summary>
    static string[] TerminalAgents => Agents.Where(a => !IsAppAgent(a)).ToArray();

    /// <summary>--desktop-over-ssh: run the desktop cases although this is an ssh login (the owner allowed it for a test machine whose desktop nobody uses).</summary>
    static bool DesktopOverSsh;

    /// <summary>--tool: the tool the Launcher cases test (runArshuLauncher: the published Launcher; a run without it is NOT RUN).</summary>
    static string ToolName = "";

    /// <summary>--stop-after N: a typed-harness case ends after its Nth step (0: runs to the end), so a flow is validated one step at a time.</summary>
    static int StopAfter;

    /// <summary>--folder: the repository folder of the published tool the selected cases run from (the ArshuLauncher or ArshuLauncherHost clone); null: the default clones below.</summary>
    static string? FolderArg;
    /// <summary>The owner (the tool, a skill or the panel) of each scenario the catalog picked for this run: the Editor's scenarios run beside the Editor, the others on the tool.</summary>
    static Dictionary<string, string> ScenarioOwners = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The catalog's tool and variant of this run (--tool launcher, --variant), kept because ToolName is cleared after the catalog translated them; the generic case "scenarios" picks its subject from them.</summary>
    static string CatalogTool = "", CatalogVariant = "";
    /// <summary>The subject of the catalog tool and variant: Launcher published and AST, Launcher Web published; none for a tool and variant without a runner subject yet.</summary>
    static ScnSubject? CatalogSubjectOrNull() => (CatalogTool, CatalogVariant) switch
    {
        ("launcher", "published") => LauncherSubject, ("launcher", "ast") => LauncherAstSubject, ("launcherweb", "published") => LauncherWebSubject, ("launcherweb", "ast") => LauncherWebAstSubject, _ => null,
    };
    static bool CatalogSubjectMissing(Ctx ctx) { if (CatalogSubjectOrNull() != null) return false; ctx.NotRunReason = "the scenario groups need --tool launcher or launcherweb and a --variant that has a scenario handler (" + CatalogTool + " " + CatalogVariant + " has none yet)"; return true; }
    static ScnSubject CatalogSubject() => CatalogSubjectOrNull() ?? LauncherSubject;
    /// <summary>The generic scenario case of the published Launcher: recorded, filmed and its timings kept as the three launcher cases were.</summary>
    static bool LauncherScenarioCase(Handler c) => c.Name == "scenarios" && (ToolName == "runArshuLauncher" || RecordsRun);
    /// <summary>True for a catalog run of a launcher in its test folder (--tool launcher|launcherweb, --variant, --folder): its timings, recordings, pages and index are written.</summary>
    static bool RecordsRun;
    /// <summary>The folder --index, --recordings and --publish name (--folder), when one of them is the whole run.</summary>
    static string? RecordRepo;
    /// <summary>The folder whose Verification the run writes: the test folder of the run's own tool and variant (ArshuLauncher, ArshuLauncherAST, ArshuLauncherWeb, ArshuLauncherWebAST).</summary>
    /// <summary>Where Verification/ is written: ARSHU_VERIFICATION_REPO when set (a skill's own repository, for a skill's scenarios), else the folder the run is for.</summary>
    static string VerificationRepo => Environment.GetEnvironmentVariable("ARSHU_VERIFICATION_REPO") is { Length: > 0 } own ? own : RecordRepo ?? (RecordsRun ? CatalogSubject().Repo() : LauncherRepo);
    static string LauncherRepo = @"C:\Polyglot\ArshuToolsTest\ArshuLauncher";
    static string LauncherAstFolder = @"C:\Polyglot\ArshuToolsTest\ArshuLauncherAST";   // --folder of the Launcher AST cases: the staged binary and its skills
    // The Launcher Web is tested in its own test folders too (owner, 2026-12-08: never a scratch folder under the deploy folder): the same layout, staged by --folder
    static string LauncherWebRepo = @"C:\Polyglot\ArshuToolsTest\ArshuLauncherWeb";
    static string LauncherWebAstFolder = @"C:\Polyglot\ArshuToolsTest\ArshuLauncherWebAST";

    /// <summary>The tool whose repository --folder names, by the groups selected: Launcher or Launcher AST (a variant: published, or AST). One folder is one tool, so groups of two tools with --folder are refused; a group of no tool (the Editor's, the panel's) refuses it too.</summary>
    static string? FolderProblem(IEnumerable<string> handlerNames)
    {
        var kinds = handlerNames.Select(n => n is "scenarios" && CatalogTool == "launcher" && CatalogVariant == "published" ? "Launcher"
            : n is "scenarios" && CatalogTool == "launcher" ? "Launcher AST"
            : n is "scenarios" && CatalogTool == "launcherweb" && CatalogVariant == "published" ? "Launcher Web"
            : n is "scenarios" && CatalogTool == "launcherweb" ? "Launcher Web AST"
            : null).Where(k => k != null).Distinct().ToList();
        if (kinds.Count == 0) return "--folder names the repository of a published tool, and none of the selected groups runs one (the groups of a launcher or a session)";
        if (kinds.Count > 1) return $"--folder is one repository, and the selected groups need {string.Join(" and ", kinds)}: run them one tool at a time";
        if (kinds[0] == "Launcher") LauncherRepo = FolderArg!; else if (kinds[0] == "Launcher AST") LauncherAstFolder = FolderArg!;
        else if (kinds[0] == "Launcher Web") LauncherWebRepo = FolderArg!; else LauncherWebAstFolder = FolderArg!;
        return null;
    }

    /// <summary>The panel binary of the case's deploy folder (a clone's dist build) when the case runs the panel as a user of the clone does; null: the panel script.</summary>
    static string? PanelBinary;

    /// <summary>--publish: after a passing Launcher run on a test machine, record this platform's Verification folder in the clone and push it to the hub.</summary>
    static bool PublishResults;

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", EntryPoint = "SetProcessDPIAware")] static extern bool SetProcessDPIAwareWin();
    static bool SetProcessDPIAware() => !OperatingSystem.IsWindows() || SetProcessDPIAwareWin();

    /// <summary>Why this process cannot drive the desktop (null when it can), checked before any case starts so a run that cannot work fails in a second:
    /// a disconnected or locked session has no input desktop (the screen capture then fails with gdigrab error 5 and every window start is refused).</summary>
    static string? DesktopProblem()
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.Problem();
        if (OperatingSystem.IsMacOS()) return MacDesk.Problem();
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr desktop = OpenInputDesktop(0, false, 0x0100);          // DESKTOP_SWITCHDESKTOP
        if (desktop == IntPtr.Zero)
            return $"the input desktop cannot be opened (win32 error {Marshal.GetLastWin32Error()}): the session is disconnected, locked or not interactive. Reconnect the remote desktop window (and keep it open and not minimized) or sign in at the console.";
        CloseDesktop(desktop);
        return null;
    }
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "IsIconic")] static extern bool IsIconicWin(IntPtr hwnd);
    static bool IsIconic(IntPtr hwnd) => OperatingSystem.IsLinux() ? LinuxDesk.Iconic((long)hwnd) : OperatingSystem.IsMacOS() ? MacDesk.Iconic((long)hwnd) : IsIconicWin(hwnd);
    static Win FromX(string className, LinuxDesk.XWin w) => new(new IntPtr(w.Id), className, w.Title, w.Left, w.Top, w.Right, w.Bottom);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(int x, int y);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, out Rect rect, uint flags);
    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    static readonly List<IntPtr> Minimised = new();
    /// <summary>The owner's terminal windows MinimiseOtherTerminals moved out of the way (Windows): RestoreOthers brings them back last, so the owner's terminal is in front when the run ends.</summary>
    static readonly List<IntPtr> MinimisedTerminals = new();

    /// <summary>Minimises every visible application window (not the desktop, the taskbar, tool windows or cloaked ones) so a film of the desktop shows only the test;
    /// RestoreOthers brings them back where they were.</summary>
    static void HideOthers()
    {
        if (OperatingSystem.IsLinux())
        {
            foreach (long id in LinuxDesk.MinimiseOthers()) Minimised.Add(new IntPtr(id));
            Console.WriteLine($"   minimised {Minimised.Count} other window(s) for the film");
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            foreach (long id in MacDesk.MinimiseOthers()) Minimised.Add(new IntPtr(id));
            Console.WriteLine($"   hid {Minimised.Count} other application(s) for the film");
            return;
        }
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            var title = new StringBuilder(512); GetWindowText(h, title, 512);
            var cls = new StringBuilder(256); GetClassName(h, cls, 256);
            if (title.Length == 0 || title.ToString() == "PopupHost" || cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if ((GetWindowLong(h, -20) & 0x80) != 0) return true;                          // WS_EX_TOOLWINDOW
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;   // DWMWA_CLOAKED: a window of another virtual desktop or a suspended app
            ShowWindow(h, 6);                                                              // SW_MINIMIZE
            Minimised.Add(h);
            return true;
        }, IntPtr.Zero);
        Console.WriteLine($"   minimised {Minimised.Count} other window(s) for the film");
        Thread.Sleep(1000);
    }

    static void RestoreOthers()
    {
        if (OperatingSystem.IsLinux()) LinuxDesk.Restore(Minimised.Select(h => (long)h).ToList()); else
        if (OperatingSystem.IsMacOS()) MacDesk.Restore(Minimised.Select(h => (long)h).ToList()); else
        foreach (var h in Minimised) ShowWindow(h, 9);                                     // SW_RESTORE
        foreach (var h in MinimisedTerminals) ShowWindow(h, 9);                            // the owner's terminal last: in front
        MinimisedTerminals.Clear();
        if (Minimised.Count > 0) Console.WriteLine($"   restored {Minimised.Count} window(s)");
        Minimised.Clear();
    }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }

    sealed record Win(IntPtr Handle, string Class, string Title, int Left, int Top, int Right, int Bottom);

    /// <summary>The visible top-level windows of a class.</summary>
    static List<Win> Windows(string className)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.OfClass(className).Select(w => FromX(className, w)).ToList();
        if (OperatingSystem.IsMacOS()) return MacDesk.OfClass(className).Select(w => FromX(className, w)).ToList();
        var found = new List<Win>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, 128);
            if (cls.ToString() != className) return true;
            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, 256);
            GetWindowRect(hwnd, out Rect r);
            found.Add(new Win(hwnd, className, title.ToString(), r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The visible top-level windows with this exact title, of any class (the panel is an SDL window titled "Arshu panel").</summary>
    static List<Win> WindowsTitled(string title)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.Titled(title).Select(w => FromX(w.Class, w)).ToList();
        if (OperatingSystem.IsMacOS()) return MacDesk.Titled(title).Select(w => FromX(w.Class, w)).ToList();
        var found = new List<Win>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            var text = new StringBuilder(256);
            GetWindowText(hwnd, text, 256);
            if (text.ToString() != title) return true;
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, 128);
            GetWindowRect(hwnd, out Rect r);
            found.Add(new Win(hwnd, cls.ToString(), title, r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// The panel's window, judged by its properties and not by a picture: it excludes itself from screen capture on purpose (display affinity
    /// 0x11), so no screenshot or recording can show it. Exactly one window titled "Arshu panel", visible, not minimized, wholly inside the work
    /// area, topmost, capture-excluded as designed, and in the browser's bottom-right corner (within 160 px). Null when so, else why not.
    /// </summary>
    static string? PanelWindowSeen()
    {
        List<Win> panels = new();
        if (!WaitFor(() => (panels = WindowsTitled("Arshu panel")).Count > 0, 6)) return "no window titled 'Arshu panel' 6 s after the browser was up";
        if (panels.Count > 1) return $"{panels.Count} windows titled 'Arshu panel'";
        var panel = panels[0];
        var work = WorkArea();
        string where = $"panel {panel.Left},{panel.Top},{panel.Right},{panel.Bottom}; work area {work.Left},{work.Top},{work.Right},{work.Bottom}";
        if (IsIconic(panel.Handle)) return "the panel is minimized; " + where;
        if (panel.Right - panel.Left < 8 || panel.Bottom - panel.Top < 8) return "the panel has no size; " + where;
        if (panel.Left < work.Left || panel.Top < work.Top || panel.Right > work.Right || panel.Bottom > work.Bottom) return "the panel is not wholly on the work area; " + where;
        if ((GetWindowLong(panel.Handle, -20) & 0x8) == 0) return "the panel is not topmost; " + where;
        if (!GetWindowDisplayAffinity(panel.Handle, out uint affinity) || affinity != 0x11) return $"the panel is not excluded from capture as designed (affinity 0x{affinity:x}); " + where;
        var browser = Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser);
        if (browser == null) return "no Arshu browser window to place the panel against; " + where;
        if (Math.Abs(browser.Right - panel.Right) > 160 || Math.Abs(browser.Bottom - panel.Bottom) > 160)
            return $"the panel is not in the browser's bottom-right corner (browser {browser.Left},{browser.Top},{browser.Right},{browser.Bottom}); " + where;
        return null;
    }

    static Rect WorkArea()
    {
        if (OperatingSystem.IsLinux()) { var (wl, wt, wr, wb) = LinuxDesk.WorkArea(); return new Rect { Left = wl, Top = wt, Right = wr, Bottom = wb }; }
        if (OperatingSystem.IsMacOS()) { var (ml, mt, mr, mb) = MacDesk.WorkArea(); return new Rect { Left = ml, Top = mt, Right = mr, Bottom = mb }; }
        SystemParametersInfo(0x30, 0, out Rect r, 0);   // SPI_GETWORKAREA, in pixels once this process is DPI aware
        return r;
    }

    /// <summary>A real left click at a screen pixel: the cursor moves there first so the window under it sees the mouse arrive.</summary>
    static void Click(int x, int y)
    {
        if (OperatingSystem.IsLinux()) { LinuxDesk.Click(x, y); return; }
        if (OperatingSystem.IsMacOS()) { MacDesk.Click(x, y); return; }
        SetCursorPos(x, y);
        Thread.Sleep(250);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);   // left down
        Thread.Sleep(120);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);   // left up
        Thread.Sleep(250);
    }

    /// <summary>A window of the Arshu session's browser: the session's status page ("Arshu Launcher", "Arshu Launcher Web") or the editor's page ("Arshu Editor").</summary>
    /// <summary>The browser windows that were open before the case started: another session's browser can carry the same title ("Arshu Editor - Google Chrome"),
    /// so a window that was already there is not the session under test.</summary>
    static HashSet<IntPtr> BrowsersBefore = new();

    static void SnapshotBrowsers() => BrowsersBefore = Windows("Chrome_WidgetWin_1").Select(w => w.Handle).ToHashSet();

    static bool IsArshuBrowser(Win w) =>
        (w.Title.Contains("Arshu Launcher") || w.Title.Contains("Arshu Editor")) && !BrowsersBefore.Contains(w.Handle);

    /// <summary>
    /// The window's content is drawn: ffmpeg grabs the desktop once, crops the window below its title strip and reports the brightest and darkest pixel (YMAX, YMIN: percentiles would read sparse text on a dark page as flat)
    /// luma there. A window that exists but has not painted (or paints one colour) has none of the spread text and controls give. Null when drawn.
    /// </summary>
    static string? Rendered(Ctx ctx, Win w, int strip, string what, Win? unmoved = null)
    {
        if (OnScreen(w, what, unmoved) is string hidden) return hidden;
        var work = WorkArea();
        int x = Math.Max(0, w.Left) + 12, y = Math.Max(0, w.Top) + strip;
        int width = Math.Min(w.Right, work.Right) - x - 12, height = Math.Min(w.Bottom, work.Bottom) - y - 12;
        if (width < 100 || height < 100) return $"{what}: the window is too small to judge ({w.Right - w.Left}x{w.Bottom - w.Top})";
        // A window that is never moved (the terminal a person is in when the launcher opens another harness's terminal) may lie over the browser: only the part it leaves uncovered is measured,
        // the largest of the strips right, left, below and above it, and it must still be 100 px each way.
        if (unmoved != null && Windows(unmoved.Class).FirstOrDefault(t => t.Handle == unmoved.Handle) is { } over
            && over.Left < x + width && over.Right > x && over.Top < y + height && over.Bottom > y)
        {
            var strips = new[]
            {
                (L: Math.Max(x, over.Right), T: y, R: x + width, B: y + height),
                (L: x, T: y, R: Math.Min(x + width, over.Left), B: y + height),
                (L: x, T: Math.Max(y, over.Bottom), R: x + width, B: y + height),
                (L: x, T: y, R: x + width, B: Math.Min(y + height, over.Top)),
            };
            var best = strips.OrderByDescending(s => (long)Math.Max(0, s.R - s.L) * Math.Max(0, s.B - s.T)).First();
            if (best.R - best.L < 100 || best.B - best.T < 100) return $"{what}: the unmoved terminal ({over.Left},{over.Top},{over.Right},{over.Bottom}) leaves less than 100 px of it to measure";
            (x, y, width, height) = (best.L, best.T, best.R - best.L, best.B - best.T);
        }
        if (OperatingSystem.IsWindows())
        {
            // Windows: the pixels are read from the screen in this process. One ffmpeg start for one frame took 2.5 to 10 s (measured 2026-12-08, two such steps a scenario).
            if (ScreenLuma(x, y, width, height) is not { } luma) return $"{what}: the screen could not be read to measure it ({width}x{height} at {x},{y})";
            return luma.Max - luma.Min >= 60 ? null : $"{what} is blank: luma {luma.Min}..{luma.Max} over {width}x{height} at {x},{y} (a drawn page spreads over 60)";
        }
        var (code, output) = Run(FfmpegGrab(ctx.Root, 0, "-frames:v", "1",
            "-vf", $"crop={width}:{height}:{x}:{y},signalstats,metadata=print:file=-", "-f", "null", "-"), 30);
        var low = System.Text.RegularExpressions.Regex.Match(output, @"lavfi\.signalstats\.YMIN=(\d+)");
        var high = System.Text.RegularExpressions.Regex.Match(output, @"lavfi\.signalstats\.YMAX=(\d+)");
        if (code != 0 || !low.Success || !high.Success) return $"{what}: ffmpeg could not measure it (exit {code}): {output.Trim()}";
        int spread = int.Parse(high.Groups[1].Value) - int.Parse(low.Groups[1].Value);
        return spread >= 60 ? null : $"{what} is blank: luma {low.Groups[1].Value}..{high.Groups[1].Value} over {width}x{height} at {x},{y} (a drawn page spreads over 60)";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapHeader { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPerMeter, YPerMeter, ClrUsed, ClrImportant; }
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, uint operation);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapHeader header, uint usage);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    /// <summary>The darkest and the brightest luma (BT.601, 16..235, the scale ffmpeg's signalstats reports) of a rectangle of the screen, read with the same screen copy
    /// ffmpeg's gdigrab makes; null when the screen could not be read. Windows only.</summary>
    static (int Min, int Max)? ScreenLuma(int x, int y, int width, int height)
    {
        if (ScreenPixels(x, y, width, height) is not { } pixels) return null;
        int min = 255, max = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int luma = 16 + ((25 * pixels[i] + 129 * pixels[i + 1] + 66 * pixels[i + 2] + 128) >> 8);   // blue, green, red
            if (luma < min) min = luma;
            if (luma > max) max = luma;
        }
        return (min, max);
    }

    /// <summary>The pixels of a rectangle of the screen, four bytes each (blue, green, red, unused), the top row first: the screen copy ffmpeg's gdigrab makes, in this
    /// process; null when the screen could not be read. Windows only.</summary>
    static byte[]? ScreenPixels(int x, int y, int width, int height)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        IntPtr memory = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, width, height);
        try
        {
            if (memory == IntPtr.Zero || bitmap == IntPtr.Zero) return null;
            IntPtr before = SelectObject(memory, bitmap);
            bool copied = BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020 | 0x40000000);   // SRCCOPY | CAPTUREBLT (layered windows too)
            SelectObject(memory, before);
            if (!copied) return null;
            var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            var pixels = new byte[width * height * 4];
            return GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref header, 0) == height ? pixels : null;
        }
        finally { if (bitmap != IntPtr.Zero) DeleteObject(bitmap); if (memory != IntPtr.Zero) DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>A PNG file (8-bit RGB, no filter, one IDAT) of pixels given four bytes each as blue, green, red, unused, the top row first.</summary>
    internal static byte[] PngOf(byte[] bgra, int width, int height)
    {
        var raw = new byte[(width * 3 + 1) * height];
        int o = 0, i = 0;
        for (int row = 0; row < height; row++)
        {
            raw[o++] = 0;   // filter type None
            for (int column = 0; column < width; column++, i += 4) { raw[o++] = bgra[i + 2]; raw[o++] = bgra[i + 1]; raw[o++] = bgra[i]; }
        }
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(raw, 0, raw.Length);
        using var png = new MemoryStream();
        void Chunk(string type, byte[] data)
        {
            var head = new byte[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length };
            var name = Encoding.ASCII.GetBytes(type);
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in name) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            crc ^= 0xFFFFFFFFu;
            png.Write(head); png.Write(name); png.Write(data);
            png.Write(new byte[] { (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc });
        }
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        Chunk("IHDR", new byte[] { (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width, (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height, 8, 2, 0, 0, 0 });
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    /// <summary>
    /// The window can be seen: not minimized, mostly inside the work area, and nothing covers its centre or the middle of its lower half (the
    /// topmost window at those points is this one). Null when seen, else why not. Without it a minimized or covered window is cropped at
    /// wrong coordinates and the desktop behind it can read as drawn.
    /// </summary>
    static string? OnScreen(Win w, string what, Win? unmoved = null)
    {
        var current = Windows(w.Class).FirstOrDefault(x => x.Handle == w.Handle);
        if (current == null) return $"{what}: the window is gone";
        if (IsIconic(w.Handle)) return $"{what}: the window is minimized";
        var work = WorkArea();
        long width = current.Right - current.Left, height = current.Bottom - current.Top;
        long inside = (long)Math.Max(0, Math.Min(current.Right, work.Right) - Math.Max(current.Left, work.Left)) * Math.Max(0, Math.Min(current.Bottom, work.Bottom) - Math.Max(current.Top, work.Top));
        if (width <= 0 || height <= 0 || inside * 10 < width * height * 8) return $"{what}: the window is not on the screen ({current.Left},{current.Top},{current.Right},{current.Bottom}; work area {work.Left},{work.Top},{work.Right},{work.Bottom})";
        foreach (var (px, py) in new[] { ((current.Left + current.Right) / 2, (current.Top + current.Bottom) / 2), ((current.Left + current.Right) / 2, current.Top + height * 3 / 4) })
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var over = OperatingSystem.IsLinux() ? LinuxDesk.TopAt((int)px, (int)py) : MacDesk.TopAt((int)px, (int)py);
                if (over == null || (over.Id != (long)w.Handle && (unmoved == null || over.Id != (long)unmoved.Handle))) return $"{what} ({current.Left},{current.Top},{current.Right},{current.Bottom}): another window covers it at {px},{py}: class {over?.Class}, title '{over?.Title}', at {over?.Left},{over?.Top},{over?.Right},{over?.Bottom}";
                continue;
            }
            IntPtr top = GetAncestor(WindowFromPoint((int)px, (int)py), 2);
            if (top != w.Handle && (unmoved == null || top != unmoved.Handle))
            {
                var cls = new StringBuilder(128);
                var title = new StringBuilder(256);
                GetClassName(top, cls, 128);
                GetWindowText(top, title, 256);
                return $"{what}: another window covers it at {px},{py}: class {cls}, title '{title}'";
            }
        }
        return null;
    }

    /// <summary>The titles of the pages the browser on 9222 has open (the DevTools list), or why there is none.</summary>
    static string PageTitles()
    {
        try
        {
            using var doc = JsonDocument.Parse(new HttpClient { Timeout = TimeSpan.FromSeconds(3) }.GetStringAsync($"http://127.0.0.1:{CdpPort}/json/list").GetAwaiter().GetResult());
            return string.Join("|", doc.RootElement.EnumerateArray().Where(p => p.GetProperty("type").GetString() == "page").Select(p => p.GetProperty("title").GetString() + "@" + p.GetProperty("url").GetString()));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return "no devtools: " + e.Message; }
    }

    /// <summary>The browser's window must be there and its page loaded for the whole time, polled twice a second; the timeline is printed. Null when it stayed, else when it went.</summary>
    static string? BrowserStays(int seconds)
    {
        var start = DateTime.UtcNow;
        var timeline = new StringBuilder();
        string? failure = null;
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(seconds))
        {
            failure ??= BrowserPoll(start, timeline);
            Thread.Sleep(500);
        }
        Console.WriteLine("   browser timeline:" + timeline);
        return failure;
    }

    /// <summary>One look at the browser: its window must be there and its page loaded. Adds a line to the timeline; null when both are there, else what is missing and when (seconds after start).</summary>
    static string? BrowserPoll(DateTime start, StringBuilder timeline)
    {
        int windows = Windows("Chrome_WidgetWin_1").Count(IsArshuBrowser);
        string pages = PageTitles();
        double at = (DateTime.UtcNow - start).TotalSeconds;
        timeline.Append($"{Environment.NewLine}      {at:0.0}s: {windows} window(s); pages {pages}");
        if (windows == 0) return $"the browser window is gone {at:0.0} s after it was placed";
        if (pages.Length == 0 || pages.StartsWith("no devtools")) return $"the browser has no page ({pages}) {at:0.0} s after it was placed";
        return null;
    }

    /// <summary>ffmpeg grabbing the desktop (gdigrab on Windows, x11grab on Linux) followed by the given arguments; fps 0: one frame, no frame rate.</summary>
    static ProcessStartInfo FfmpegGrab(string cwd, int fps, params string[] rest)
    {
        var grab = OperatingSystem.IsLinux() ? LinuxDesk.GrabInput(fps) : OperatingSystem.IsMacOS() ? (fps > 0 ? MacDesk.GrabInput(fps) : MacDesk.StillInput())
            : fps > 0 ? new[] { "-f", "gdigrab", "-framerate", fps.ToString(), "-rtbufsize", "100M", "-i", "desktop" } : new[] { "-f", "gdigrab", "-i", "desktop" };
        return Start("ffmpeg", cwd, new[] { "-y", "-loglevel", "error" }.Concat(grab).Concat(rest).ToArray());
    }

    /// <summary>--shots: the folder of the recording and the screenshots, so a caller that keeps one folder per run (the arshu-test-local page) gets them there once, not copied after the next run replaced them.</summary>
    static string? ShotsFolder;
    static string ShotDir(Ctx ctx) => ShotsFolder ?? Path.Combine(ctx.Root, "CI", "Analysis", "runToolsLocal", "shots");

    /// <summary>The whole desktop as a PNG; null when it was written, else why not. On Windows the screen is copied in this process (the copy ffmpeg's gdigrab makes: one ffmpeg
    /// start for one frame took 7.6 s in H1, measured 2026-12-08); elsewhere ffmpeg grabs one frame.</summary>
    static string? Shot(Ctx ctx, string name)
    {
        Directory.CreateDirectory(ShotDir(ctx));
        string file = Path.Combine(ShotDir(ctx), name + ".png");
        File.Delete(file);
        if (OperatingSystem.IsWindows())
        {
            // SM_XVIRTUALSCREEN 76, SM_YVIRTUALSCREEN 77, SM_CXVIRTUALSCREEN 78, SM_CYVIRTUALSCREEN 79: every monitor, as gdigrab's "desktop"
            int left = GetSystemMetrics(76), top = GetSystemMetrics(77), width = GetSystemMetrics(78), height = GetSystemMetrics(79);
            if (width <= 0 || height <= 0 || ScreenPixels(left, top, width, height) is not { } pixels) return $"screenshot {name}: the screen could not be read ({width}x{height} at {left},{top})";
            File.WriteAllBytes(file, PngOf(pixels, width, height));
            return new FileInfo(file).Length > 20000 ? null : $"screenshot {name} is nearly empty ({new FileInfo(file).Length} bytes)";
        }
        var (code, output) = Run(FfmpegGrab(ctx.Root, 0, "-frames:v", "1", file), 30);
        if (code != 0 || !File.Exists(file)) return $"screenshot {name}: ffmpeg exit {code}: {output.Trim()}";
        return new FileInfo(file).Length > 20000 ? null : $"screenshot {name} is nearly empty ({new FileInfo(file).Length} bytes)";
    }

    /// <summary>The agent's own transcript of a run that began at `since` (codex: ~/.codex/sessions, claude: ~/.claude/projects, pi: ~/.pi), copied
    /// beside the screenshots; returns the copy's path and its last lines (what the agent ran and what came back), or why there is none.</summary>
    static string AgentTranscript(Ctx ctx, string agent, string tag, DateTime since)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dir = Path.Combine(home, agent == "codex" ? ".codex/sessions" : agent == "claude" ? ".claude/projects" : ".pi");
        if (!Directory.Exists(dir)) return $"no transcript folder {dir}";
        var file = new DirectoryInfo(dir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
            .Where(f => f.LastWriteTime >= since && !f.FullName.Contains("subagents"))
            .Where(f => agent != "claude" || f.FullName.Contains(TranscriptFolder, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
        if (file == null) return $"no {agent} transcript written since the start under {dir}";
        Directory.CreateDirectory(ShotDir(ctx));
        string copy = Path.Combine(ShotDir(ctx), tag + "-3-transcript.jsonl");
        File.Copy(file.FullName, copy, true);
        var tail = File.ReadLines(copy).TakeLast(12).Select(l => l.Length > 600 ? l[..600] + "..." : l);
        return $"transcript {copy}:\n" + string.Join("\n", tail);
    }

    /// <summary>Everything the agent's newest transcript since `since` holds (its messages, tool calls and the options it offered), or "" when there is none yet.</summary>
    /// <summary>The folder name a claude transcript path must contain: the deploy folder's, or the clone a scenario subject runs in.</summary>
    static string TranscriptFolder = "ArshuToolsDeploy";

    static string AgentSaid(string agent, DateTime since)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), agent == "codex" ? ".codex/sessions" : agent == "claude" ? ".claude/projects" : ".pi");
        if (!Directory.Exists(dir)) return "";
        var file = new DirectoryInfo(dir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
            .Where(f => f.LastWriteTime >= since && !f.FullName.Contains("subagents"))
            .Where(f => agent != "claude" || f.FullName.Contains(TranscriptFolder, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
        return file == null ? "" : ReadShared(file.FullName).Replace("\n", " ").Replace("\u2019", "'");
    }

    /// <summary>True once the agent's transcript says its turn is over (codex: task_complete). Other agents: false, so the wait cap applies.</summary>
    static bool AgentFinished(string agent, DateTime since)
    {
        if (agent != "codex") return false;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions");
        if (!Directory.Exists(dir)) return false;
        var file = new DirectoryInfo(dir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories).Where(f => f.LastWriteTime >= since).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
        if (file == null) return false;
        using var s = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(s);
        return r.ReadToEnd().Contains("\"task_complete\"");
    }

    /// <summary>The name every Launcher binary starts with (runArshuLauncher, its AST and Web siblings), as PaneText finds the web tool.</summary>
    internal static bool IsToolProcess(string name) => name.StartsWith("runArshuLauncher", StringComparison.OrdinalIgnoreCase);

    /// <summary>True while a process of the tool under test runs on this machine.</summary>
    static bool ToolRuns()
    {
        Process[] all = Process.GetProcesses();
        try { return all.Any(p => IsToolProcess(p.ProcessName)); }
        finally { foreach (Process p in all) p.Dispose(); }
    }

    /// <summary>What the tool the agent started wrote (the prompt asks for agent-out.txt and agent-err.txt in the deploy folder), as far as it is there.</summary>
    static void ShowAgentOutput(Ctx ctx)
    {
        foreach (string name in new[] { "agent-out.txt", "agent-err.txt" })
        {
            string file = Path.Combine(ctx.Deploy, name);
            if (!File.Exists(file)) { Console.WriteLine($"   {name}: not written"); continue; }
            string text = File.ReadAllText(file).Trim();
            Console.WriteLine($"   {name}: " + (text.Length > 1500 ? text[..1500] : text).Replace("\n", "\n      "));
        }
    }

    /// <summary>Seconds the tool may still take to write session.json after the agent's turn ended (the web tool took 7.5 s from the start of the turn).</summary>
    const int GraceAfterAgent = 10;

    static Process? recorder;
    static DateTime filmStart;
    static string FilmFile = "";
    static bool recorderWas;
    static readonly List<(string Name, double T)> Marks = new();

    /// <summary>A named moment of the film (seconds since it started): the verification GIFs are cut between marks.</summary>
    static void Mark(string name) { if (recorder != null || PageFilming) Marks.Add((name, (DateTime.UtcNow - filmStart).TotalSeconds)); }

    static void StartRecording(Ctx ctx, string name)
    {
        Directory.CreateDirectory(ShotDir(ctx));
        FilmFile = Path.Combine(ShotDir(ctx), name + ".mp4");
        var start = FfmpegGrab(ctx.Root, 8, "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", Path.Combine(ShotDir(ctx), name + ".mp4"));
        start.RedirectStandardInput = true;
        Marks.Clear();
        filmStart = DateTime.UtcNow;
        recorder = Process.Start(start);
    }

    static void StopRecording()
    {
        recorderWas = recorder != null;
        if (recorder == null) return;
        try { recorder.StandardInput.Write("q"); recorder.StandardInput.Flush(); recorder.WaitForExit(15000); }
        catch (IOException) { }
        if (!recorder.HasExited) recorder.Kill(true);
        recorder.Dispose();
        recorder = null;
    }

    // ---- the panel's rows, found where the panel says they are (ARSHU_PANEL_ROWS) ---------------------------------------

    static string RowsFile(Ctx ctx) => Path.Combine(ctx.Deploy, ".arshu", "panel", "rows.json");

    static JsonDocument? Rows(Ctx ctx)
    {
        string text = ReadShared(RowsFile(ctx));
        try { return text.Length == 0 ? null : JsonDocument.Parse(text); }
        catch (JsonException) { return null; }
    }

    static bool MenuIs(Ctx ctx, bool expanded)
    {
        using var doc = Rows(ctx);
        return doc != null && doc.RootElement.GetProperty("expanded").GetBoolean() == expanded;
    }

    /// <summary>Opens the panel's menu by clicking its square; null when it is open, else why not.</summary>
    static string? OpenMenu(Ctx ctx)
    {
        if (!WaitFor(() => Rows(ctx) != null, 30)) return "the panel wrote no rows.json (is it running with ARSHU_PANEL_ROWS?)";
        if (MenuIs(ctx, true)) return null;
        using (var doc = Rows(ctx))
        {
            var sq = doc!.RootElement.GetProperty("square");
            Click(sq.GetProperty("x").GetInt32() + sq.GetProperty("width").GetInt32() / 2, sq.GetProperty("y").GetInt32() + sq.GetProperty("height").GetInt32() / 2);
        }
        return WaitFor(() => MenuIs(ctx, true), 10) ? null : "the click on the panel's square did not open the menu";
    }

    /// <summary>Clicks a row (the segment of a switch, when given) of the open menu; null when clicked, else why not.</summary>
    static string? ClickRow(Ctx ctx, string rowLabel, string? segment = null)
    {
        if (OpenMenu(ctx) is string closed) return closed;
        Thread.Sleep(300);   // the menu settles (its message block can change the rows' places)
        using var doc = Rows(ctx);
        foreach (var row in doc!.RootElement.GetProperty("rows").EnumerateArray())
        {
            if (row.GetProperty("label").GetString() != rowLabel) continue;
            int y = row.GetProperty("y").GetInt32() + row.GetProperty("height").GetInt32() / 2, x = row.GetProperty("x").GetInt32() + 12;
            if (segment != null)
            {
                var hit = row.GetProperty("segments").EnumerateArray().FirstOrDefault(sgm => sgm.GetProperty("label").GetString() == segment);
                if (hit.ValueKind != JsonValueKind.Object) return $"row {rowLabel} has no segment {segment}";
                x = hit.GetProperty("x").GetInt32() + hit.GetProperty("width").GetInt32() / 2;
            }
            Click(x, y);
            return null;
        }
        return $"the menu has no row '{rowLabel}': " + string.Join(", ", doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("label").GetString()));
    }

    static string PanelConfig(Ctx ctx, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(ReadShared(Path.Combine(ctx.Deploy, "ArshuPanelAST.json")));
            return doc.RootElement.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }

    // ---- the click case ----------------------------------------------------------------------------------------------------

    static string? SessionStarted(Ctx ctx) => File.Exists(SessionFile(ctx)) ? ReadShared(SessionFile(ctx)) : null;

    /// <summary>True while the process is running.</summary>
    static bool ProcessAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    static (int Pid, string Profile)? BrowserOfSession(Ctx ctx)
    {
        try
        {
            using var doc = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
            return (doc.RootElement.GetProperty("browserPid").GetInt32(), doc.RootElement.GetProperty("profileDir").GetString() ?? "");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>Ends the process with this pid when it still runs; a pid of 0, or one that is gone, is nothing to end.</summary>
    static void KillPid(int pid)
    {
        if (pid == 0) return;
        using var process = Process.GetProcesses().FirstOrDefault(candidate => candidate.Id == pid);
        if (process is { HasExited: false }) process.Kill(true);
    }

    /// <summary>
    /// The panel's Restart of the published Launcher (`--restart Launcher`, no window): the Launcher exits after opening its windows and leaves its browser, which holds
    /// 9222; the Restart must end that orphan browser, pass no --context to the published tool (it has none) and say so in its report. Ends with the browsers killed,
    /// the terminals the case opened closed and 9222 free. --restart starts no panel of its own, so there is nothing to --stop.
    /// </summary>
    static bool RestartPublished(Ctx ctx)
    {
        var tool = LauncherPublishedTool;
        ctx.Folder = tool.Folder;
        if (!OperatingSystem.IsWindows()) { ctx.NotRunReason = "this group is written for Windows so far"; return false; }
        if (PortAnswers(CdpPort)) { ctx.NotRunReason = $"127.0.0.1:{CdpPort} is in use (an Arshu session or a browser with --remote-debugging-port); close it and run again"; return false; }
        SetProcessDPIAware();
        SnapshotBrowsers();
        Populate(ctx, PanelSource, tool.Source);
        DeploySkills(ctx);
        // The Restart row's arguments, as a user would set them; Context summary is one the published Launcher cannot take.
        File.WriteAllText(Path.Combine(ctx.Deploy, "ArshuPanelAST.json"),
            "{ \"Harness\": \"" + ctx.Harness + "\", \"Ratio\": \"1:2\", \"Context\": \"summary\", \"StartArguments\": { \"*\": [\"--harness\", \"" + ctx.Harness + "\", \"--newterminal\"] } }");
        var terminalsBefore = TerminalSnapshot();
        int oldPid = 0, newPid = 0;
        try
        {
            // --newterminal: the Launcher opens the harness's terminal itself and exits, leaving its browser (without it the harness runs in this very terminal).
            Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true, WorkingDirectory = ctx.Deploy,
                Arguments = $"-w new new-tab -d \"{ctx.Deploy}\" cmd /c \"{CdpSet}\"dotnet\" \"run\" \"{tool.File}\" \"--\" \"--harness\" \"{ctx.Harness}\" \"--newterminal\" || pause\"" })?.Dispose();
            if (!ctx.Check("session.json appears with a browserPid (a first run compiles)", () => WaitFor(() => File.Exists(SessionFile(ctx)) && BrowserOfSession(ctx) != null, 240) ? null : "not written in 240 s")) return true;
            ctx.Check("session.json holds browserPid and profileDir; the browser runs and the DevTools port answers", () =>
            {
                if (BrowserOfSession(ctx) is not { } b) return "session.json has no browserPid/profileDir";
                oldPid = b.Pid;
                if (string.IsNullOrEmpty(b.Profile)) return "profileDir is empty";
                if (!WaitFor(() => ProcessAlive(oldPid), 10)) return $"browser pid {oldPid} is not running";
                return WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer";
            });
            ctx.Check("the Launcher's own process has exited and left its browser (the orphan)", () =>
                WaitFor(() => !ProcessList().Any(p => p.Line.Contains(tool.File)), 120)
                    ? (ProcessAlive(oldPid) && PortAnswers(CdpPort) ? null : "the browser went with the Launcher")
                    : "a process with " + tool.File + " in its command line is still running 120 s after the start");
            if (oldPid == 0) return true;
            var click = DateTime.UtcNow;
            string output = "";
            ctx.Check("panel --restart Launcher exits 0 and reports \"started Launcher\"", () =>
            {
                var (code, text) = Panel(ctx, 240, "--restart", "Launcher");
                output = text;
                return code == 0 && text.Contains("started Launcher") ? null : $"exit {code}: {text.Trim()}";
            });
            ctx.Check("the report says the published Launcher has no --context and starts new", () =>
                output.Contains("has no --context: starts new") ? null : "report: " + output.Trim());
            ctx.Check("the orphan browser of the first Launcher is gone", () =>
                WaitFor(() => !ProcessAlive(oldPid), 20) ? null : $"browser pid {oldPid} still runs after the Restart");
            ctx.Check("session.json was rewritten with a new browserPid", () =>
            {
                if (!WaitFor(() => BrowserOfSession(ctx) is { } b && b.Pid != oldPid, 240)) return $"browserPid is still {oldPid} (or unreadable) 240 s after the Restart; restart.log: " + RestartLog(ctx).Trim();
                newPid = BrowserOfSession(ctx)!.Value.Pid;
                return WaitFor(() => ProcessAlive(newPid), 10) ? null : $"the new browser pid {newPid} is not running";
            });
            ctx.Check("the DevTools port answers again", () => WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer");
            // session.json records no command line and the Launcher has exited by now: its process is seen only if it still ran when this looks.
            ctx.Check("the command line the Restart gave the published Launcher has no --context", () =>
            {
                var seen = ProcessList().Where(p => p.Created >= click.AddSeconds(-5) && p.Line.Contains(tool.File)).ToList();
                if (seen.Count == 0) return null;
                return seen.FirstOrDefault(p => p.Line.Contains("--context")) is { } bad ? "a command line has --context: " + bad.Line : null;
            }, "no --context in the Launcher command lines seen (UNMEASURED when none still ran: then only the report and restart.log speak)");
            ctx.Check("the restart log of the Restart shows no --context", () =>
                RestartLog(ctx).Contains("--context") ? "the restart log mentions --context" : null);
        }
        finally
        {
            KillPid(newPid);
            KillPid(oldPid);
            ctx.Check("the session ends: port freed", () => WaitFor(() => !PortAnswers(CdpPort), 60) ? null : $"127.0.0.1:{CdpPort} still answers 60 s after the browsers were killed");
            CloseTerminals(NewTerminals(terminalsBefore));
        }
        return true;
    }

    static bool RestartClick(Ctx ctx)
    {
        if (!OperatingSystem.IsWindows()) { ctx.NotRunReason = "this group is written for Windows so far"; return false; }
        if (PortAnswers(CdpPort)) { ctx.NotRunReason = $"127.0.0.1:{CdpPort} is in use (an Arshu session or a browser with --remote-debugging-port); close it and run again"; return false; }
        SetProcessDPIAware();   // pixels, as the panel's window reports them
        Environment.SetEnvironmentVariable("ARSHU_PANEL_ROWS", "1");
        Populate(ctx, PanelSource, LauncherAstTool.Source);
        DeploySkills(ctx);
        File.WriteAllText(Path.Combine(ctx.Deploy, "ArshuPanelAST.json"), "{ \"Harness\": \"claude\", \"Ratio\": \"1:2\" }");
        // A first session to hold the panel: the Restart rows then end it and start the next.
        if (!ctx.Check("panel --restart \"Launcher AST\" opens the first session", () =>
            {
                var (code, output) = Panel(ctx, 240, "--restart", "Launcher AST");
                return code == 0 && output.Contains("started Launcher AST") ? null : $"exit {code}: {output.Trim()}";
            })) return true;
        if (!ctx.Check("session.json appears", () => WaitFor(() => File.Exists(SessionFile(ctx)), 240) ? null : "not written in 240 s")) return true;
        ctx.Check("the panel is up and writes its rows", () => WaitFor(() => Rows(ctx) != null, 90) ? null : "no rows.json in 90 s: " + PanelLog(ctx).Trim());
        var ratios = new[] { "1:3", "1:2", "1:4", "1:1" };
        int n = 0;
        foreach (string agent in TerminalAgents)
            foreach (string tool in new[] { "Launcher AST" })
            {
                string ratio = ratios[n++ % ratios.Length], agentLabel = char.ToUpper(agent[0]) + agent[1..], tag = $"{agent}-{tool.Replace(' ', '-')}-{ratio.Replace(':', 'x')}";
                bool web = tool.Contains("Web");
                ctx.Check($"[{tag}] click Agent: {agentLabel}", () =>
                {
                    if (ClickRow(ctx, "Agent", agentLabel) is string refused) return refused;
                    return WaitFor(() => PanelConfig(ctx, "Harness") == agent, 5) ? null : $"Harness in ArshuPanelAST.json is '{PanelConfig(ctx, "Harness")}'";
                });
                ctx.Check($"[{tag}] click Size: {ratio}", () =>
                {
                    if (ClickRow(ctx, "Size", ratio) is string refused) return refused;
                    return WaitFor(() => PanelConfig(ctx, "Ratio") == ratio, 5) ? null : $"Ratio in ArshuPanelAST.json is '{PanelConfig(ctx, "Ratio")}'";
                });
                string? before = SessionStarted(ctx);
                ctx.Check($"[{tag}] click Restart {tool}", () =>
                {
                    if (Shot(ctx, tag + "-1-before") is string shotError) return shotError;
                    if (ClickRow(ctx, "Restart " + tool) is string refused) return refused;
                    return WaitFor(() => PanelLog(ctx).Contains("restart: started " + tool), 60) ? null : "the panel did not start the tool: " + PanelLog(ctx).Trim();
                });
                ctx.Check($"[{tag}] a new session opens", () =>
                {
                    if (!WaitFor(() => SessionStarted(ctx) is string now && now != before, 120)) return "session.json did not change in 120 s; restart.log: " + RestartLog(ctx).Trim();
                    return WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer";
                });
                ctx.Check($"[{tag}] the command line has --harness {agent} --ratio {ratio}", () =>
                {
                    // The Launcher records the harness and the ratio it started with in session.json (a web tool's /status still carries the command line).
                    if (web)
                    {
                        string? line = null;
                        if (!WaitFor(() => (line = Str(ctx, "commandLine")) != null, 60)) return "/status has no commandLine";
                        return line!.Contains(agent) && line.Contains(ratio) ? null : "commandLine " + line;
                    }
                    string seenHarness = "", seenRatio = "";
                    bool Recorded()
                    {
                        try { using var doc = JsonDocument.Parse(ReadShared(SessionFile(ctx))); seenHarness = doc.RootElement.GetProperty("harness").GetString() ?? ""; seenRatio = doc.RootElement.GetProperty("ratio").GetString() ?? ""; }
                        catch (Exception e) when (e is JsonException or KeyNotFoundException) { return false; }
                        return seenHarness == agent && seenRatio.Length > 0;
                    }
                    if (!WaitFor(Recorded, 60)) return $"session.json records harness '{seenHarness}' ratio '{seenRatio}', not harness {agent}";
                    int capT = int.Parse(ratio[..1]), capB = int.Parse(ratio[2..]);
                    string expectRatio = capB > 2 * capT ? $"{capT}:{2 * capT}" : ratio;   // side by side the terminal takes at least 1:2 (NarrowRatioNote)
                    return seenRatio == ratio || seenRatio == expectRatio ? null : $"session.json ratio '{seenRatio}', asked {ratio} (capped {expectRatio})";
                });
                ctx.Check($"[{tag}] the windows are placed {(web ? "(the page window)" : "terminal | browser " + ratio)}", () =>
                {
                    var work = WorkArea();
                    int t = int.Parse(ratio[..1]), b = int.Parse(ratio[2..]);
                    if (!web && b > 2 * t) b = 2 * t;   // side by side the terminal takes at least 1:2 (NarrowRatioNote): 1:3 and 1:4 open as 1:2
                    int split = work.Left + (work.Right - work.Left) * t / (t + b);
                    const int Slack = 24;   // the invisible frame Windows adds around a window
                    string seen = "";
                    bool Placed()
                    {
                        var chrome = Windows("Chrome_WidgetWin_1").Where(w => w.Title.Contains("Arshu Launcher")).ToList();
                        if (web) { seen = "chrome " + string.Join("; ", chrome.Select(w => $"{w.Title} {w.Left},{w.Top},{w.Right},{w.Bottom}")); return chrome.Count > 0; }
                        var terminals = Windows("CASCADIA_HOSTING_WINDOW_CLASS");
                        seen = $"work {work.Left},{work.Top},{work.Right},{work.Bottom}; chrome " + string.Join("; ", chrome.Select(w => $"{w.Left},{w.Top},{w.Right},{w.Bottom}")) +
                               "; terminals " + string.Join("; ", terminals.Select(w => $"{w.Left},{w.Top},{w.Right},{w.Bottom}"));
                        bool browser = chrome.Any(w => Math.Abs(w.Left - split) <= Slack && Math.Abs(w.Right - work.Right) <= Slack && Math.Abs(w.Top - work.Top) <= Slack && Math.Abs(w.Bottom - work.Bottom) <= Slack);
                        bool terminal = terminals.Any(w => Math.Abs(w.Left - work.Left) <= Slack && Math.Abs(w.Right - split) <= Slack && Math.Abs(w.Top - work.Top) <= Slack && Math.Abs(w.Bottom - work.Bottom) <= Slack);
                        return browser && terminal;
                    }
                    return WaitFor(Placed, 45) ? null : "not placed: " + seen;
                });
                ctx.Check($"[{tag}] screenshot of the placed windows", () => Shot(ctx, tag + "-2-after"));
            }
        ctx.Check("the last session ends (the Host's POST /quit when it runs, else the Launcher's browser is closed)", () =>
        {
            if (!File.Exists(SessionFile(ctx))) return null;
            if (EndSession(ctx, LauncherAstTool) is string refused) return refused;
            return WaitFor(() => !PortAnswers(CdpPort), 60) ? null : "the DevTools port still answers 60 s after /quit";
        });
        return true;
    }


    // ---- the Panel Context cases ------------------------------------------------------------------------------------------
    // The panel's Context row (New | Summary | Full) decides what a restarted harness starts with. The click case clicks the segments; the restart
    // cases plant a codeword in a real harness conversation of the deploy folder, close that terminal, and restart Launcher AST from the panel
    // (`--restart` takes the Context from ArshuPanelAST.json, which is what a click writes). What the runner can read: the config file, the
    // process list (the harness's command line), the harness's transcript, the Windows Terminal text (UI Automation), handoff.md, git, and the
    // cost reader. The panel's own note is read from rows.json (note).

    static readonly string[] ContextSegmentNames = { "Summary", "Full", "New" };

    /// <summary>Why the Context cases cannot run here, or null.</summary>
    static string? ContextNotRun()
    {
        if (!OperatingSystem.IsWindows()) return "the Context group is written for Windows so far";
        if (PortAnswers(CdpPort)) return $"127.0.0.1:{CdpPort} is in use (an Arshu session or a browser with --remote-debugging-port); close it and run again";
        return null;
    }

    static void ContextPrepare(Ctx ctx)
    {
        SetProcessDPIAware();
        SnapshotBrowsers();
        Environment.SetEnvironmentVariable("ARSHU_PANEL_ROWS", "1");
        Populate(ctx, PanelSource, LauncherAstTool.Source, "csharp/ArshuCost/ArshuCostAST.cs");
        DeploySkills(ctx);
    }

    static void WritePanelConfig(Ctx ctx, string agent, string context) =>
        File.WriteAllText(Path.Combine(ctx.Deploy, "ArshuPanelAST.json"), $"{{ \"Harness\": \"{agent}\", \"Ratio\": \"1:2\", \"Context\": \"{context}\" }}");

    static string NewWord() => "zq" + Guid.NewGuid().ToString("N")[..8];

    sealed record Proc(string Name, DateTime Created, string Line);

    /// <summary>Every process with a command line: name, creation time (UTC) and the line (WMI through PowerShell).</summary>
    static List<Proc> ProcessList()
    {
        string script = Path.Combine(Path.GetTempPath(), "arshutools-process-list.ps1");
        File.WriteAllText(script, string.Join("\n",
            "[Console]::OutputEncoding = [Text.Encoding]::UTF8",
            "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine } | ForEach-Object { $_.Name + '|' + $_.CreationDate.ToUniversalTime().ToString('o') + '|' + ($_.CommandLine -replace '[\\r\\n]+',' ') }"));
        var start = Start("powershell", Path.GetTempPath(), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script);
        start.StandardOutputEncoding = Encoding.UTF8;
        var list = new List<Proc>();
        foreach (string line in Run(start, 60).Output.Split('\n'))
        {
            var parts = line.TrimEnd('\r').Split('|', 3);
            if (parts.Length == 3 && DateTime.TryParse(parts[1], null, System.Globalization.DateTimeStyles.RoundtripKind, out var created)) list.Add(new Proc(parts[0], created.ToUniversalTime(), parts[2]));
        }
        return list;
    }

    /// <summary>The processes since `sinceUtc` whose command line names the agent as a program (the tool's own dotnet process, PowerShell and a shell that only carries the words in a script of its own, as another session's bash -c does, are not the harness).</summary>
    static List<Proc> AgentProcesses(string agent, DateTime sinceUtc) =>
        ProcessList().Where(p => p.Created >= sinceUtc && p.Name is not ("dotnet.exe" or "powershell.exe" or "pwsh.exe" or "bash.exe" or "sh.exe") &&
            System.Text.RegularExpressions.Regex.IsMatch(p.Line, @"(^|[\\/\s""])" + agent + @"(\.cmd|\.exe|\.js)?([\s""]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();

    /// <summary>The command line carries the agent's resume words (claude -c, pi -c, codex resume --last) and is not the one-shot summary call (-p, exec).</summary>
    static bool Resumes(string agent, Proc p) =>
        (agent == "codex" ? p.Line.Contains("resume --last") : System.Text.RegularExpressions.Regex.IsMatch(p.Line, @"\s-c(\s|""|$)")) &&
        !System.Text.RegularExpressions.Regex.IsMatch(p.Line, @"\s-p(\s|""|$)|\sexec\s");

    /// <summary>The newest transcript file of the agent written since `since` (claude: of this deploy folder's project).</summary>
    static FileInfo? TranscriptFile(Ctx ctx, string agent, DateTime since)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string dir = Path.Combine(home, agent == "codex" ? ".codex/sessions" : agent == "claude" ? ".claude/projects" : ".pi");
        if (!Directory.Exists(dir)) return null;
        string leaf = Path.GetFileName(ctx.Deploy.TrimEnd('\\', '/'));
        return new DirectoryInfo(dir).EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
            .Where(f => f.LastWriteTime >= since && !f.FullName.Contains("subagents"))
            .Where(f => agent != "claude" || f.FullName.Contains(leaf, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
    }

    static HashSet<IntPtr> TerminalSnapshot() => Windows("CASCADIA_HOSTING_WINDOW_CLASS").Select(w => w.Handle).ToHashSet();

    static List<Win> NewTerminals(HashSet<IntPtr> before)
    {
        var found = Windows("CASCADIA_HOSTING_WINDOW_CLASS").Where(w => !before.Contains(w.Handle)).ToList();
        RecordStarted(found);
        return found;
    }

    // ---- the terminals this run started (so a dead run's leftovers can be closed, and nothing else) ----------------------------------------

    /// <summary>A terminal window the runner saw appear: its handle, the process that owns it and that process's start time (a reused id or handle is not the same window).</summary>
    internal sealed record StartedTerminal(long Hwnd, int Pid, long PidStartTicks);

    /// <summary>The file of the terminals this run started (CI/Analysis/runToolsLocal/started-terminals.json); null records nothing (the unit tests).</summary>
    internal static string? StartedManifest;
    static readonly List<StartedTerminal> StartedNow = new();

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", EntryPoint = "IsWindow")] static extern bool IsWindowWin(IntPtr hwnd);
    static bool IsWindow(IntPtr hwnd) => OperatingSystem.IsLinux() ? LinuxDesk.All().Any(x => x.Id == (long)hwnd) : OperatingSystem.IsMacOS() ? MacDesk.All().Any(x => x.Id == (long)hwnd) : IsWindowWin(hwnd);
    static uint WindowPid(IntPtr hwnd)
    {
        if (OperatingSystem.IsLinux()) return (uint)(LinuxDesk.All().FirstOrDefault(x => x.Id == (long)hwnd)?.Pid ?? 0);
        if (OperatingSystem.IsMacOS()) return (uint)(MacDesk.All().FirstOrDefault(x => x.Id == (long)hwnd)?.Pid ?? 0);
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    internal static string StartedJson(int runnerPid, long runnerStartTicks, IEnumerable<StartedTerminal> terminals)
    {
        var list = new System.Text.Json.Nodes.JsonArray();
        foreach (var t in terminals) list.Add(new System.Text.Json.Nodes.JsonObject { ["Hwnd"] = t.Hwnd, ["Pid"] = t.Pid, ["PidStartTicks"] = t.PidStartTicks });
        var root = new System.Text.Json.Nodes.JsonObject { ["runnerPid"] = runnerPid, ["runnerStartTicks"] = runnerStartTicks, ["terminals"] = list };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The runner and the terminals of a manifest; null when the text is not one.</summary>
    internal static (int RunnerPid, long RunnerStartTicks, List<StartedTerminal> Terminals)? ParseStarted(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var list = root.GetProperty("terminals").EnumerateArray()
                .Select(t => new StartedTerminal(t.GetProperty("Hwnd").GetInt64(), t.GetProperty("Pid").GetInt32(), t.GetProperty("PidStartTicks").GetInt64())).ToList();
            return (root.GetProperty("runnerPid").GetInt32(), root.GetProperty("runnerStartTicks").GetInt64(), list);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>True when process pid exists and started at startTicks.</summary>
    internal static bool SameProcess(int pid, long startTicks)
    {
        try { using var p = Process.GetProcessById(pid); return p.StartTime.Ticks == startTicks; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    static void RecordStarted(IEnumerable<Win> windows)
    {
        if (StartedManifest == null) return;
        bool added = false;
        foreach (var w in windows)
        {
            if (StartedNow.Any(t => t.Hwnd == (long)w.Handle)) continue;
            uint pid = WindowPid(w.Handle);
            try { using var p = Process.GetProcessById((int)pid); StartedNow.Add(new StartedTerminal((long)w.Handle, (int)pid, p.StartTime.Ticks)); added = true; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        if (added) WriteStarted();
    }

    static void WriteStarted()
    {
        using var me = Process.GetCurrentProcess();
        Directory.CreateDirectory(Path.GetDirectoryName(StartedManifest!)!);
        File.WriteAllText(StartedManifest!, StartedJson(me.Id, me.StartTime.Ticks, StartedNow));
    }

    /// <summary>
    /// Start of a run: the terminals an earlier run of this runner left open (it was killed, its machine dropped) are closed with WM_CLOSE - only those the
    /// manifest names, whose window still belongs to the same process; a terminal of the owner's is never in the manifest. Then the manifest is the new run's.
    /// Null when ready, else why not (an earlier runner is still alive, or a leftover would not close).
    /// </summary>
    internal static string? CloseEarlierRunTerminals(string manifest, Func<long, int, long, bool> windowIsStillThatTerminal, Action<long> close, Func<long, bool> exists, int waitSeconds)
    {
        if (File.Exists(manifest) && ParseStarted(File.ReadAllText(manifest)) is { } earlier)
        {
            if (earlier.RunnerPid != Environment.ProcessId && SameProcess(earlier.RunnerPid, earlier.RunnerStartTicks))
                return $"an earlier runToolsLocal (pid {earlier.RunnerPid}) is still running";
            var open = earlier.Terminals.Where(t => windowIsStillThatTerminal(t.Hwnd, t.Pid, t.PidStartTicks)).ToList();
            foreach (var t in open) close(t.Hwnd);
            if (open.Count > 0)
            {
                Console.WriteLine($"   closed {open.Count} terminal(s) an earlier run left open");
                if (!WaitFor(() => open.All(t => !exists(t.Hwnd)), waitSeconds)) return $"{open.Count(t => exists(t.Hwnd))} terminal(s) of an earlier run would not close";
            }
        }
        StartedNow.Clear();
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        StartedManifest = manifest;
        WriteStarted();
        return null;
    }

    static string? CloseEarlierRunTerminals(string manifest) => CloseEarlierRunTerminals(manifest,
        (hwnd, pid, ticks) => IsWindow((IntPtr)hwnd) && WindowPid((IntPtr)hwnd) == pid && SameProcess(pid, ticks),
        hwnd => PostMessage((IntPtr)hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero), hwnd => IsWindow((IntPtr)hwnd), 15);

    /// <summary>
    /// The film's ffmpeg of an earlier run that was killed (its runner ended without stopping it) goes on recording with no parent: on macOS the screen session it holds makes the next
    /// film's ffmpeg wait (mini: a 48 s start and no film at all). Such a recorder - ffmpeg with no parent left (ppid 1), grabbing the screen and encoding with libx264 - is ended here.
    /// A recorder with a live parent (another run) is left alone. macOS and Linux; Windows has its own screen capture that does not block.
    /// </summary>
    internal static List<int> OrphanedRecorders(string psOutput)
    {
        var found = new List<int>();
        foreach (string raw in psOutput.Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^\s*(\d+)\s+(\d+)\s+(.*)$");
            if (!m.Success || m.Groups[2].Value != "1") continue;
            string cmd = m.Groups[3].Value;
            if (System.Text.RegularExpressions.Regex.IsMatch(cmd, @"(^|/)ffmpeg\s") && (cmd.Contains("-f avfoundation") || cmd.Contains("-f x11grab")) && cmd.Contains("libx264")) found.Add(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        }
        return found;
    }

    static void KillOrphanedRecorders()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;
        string here = Environment.CurrentDirectory;
        var (code, output) = Run(Start("ps", here, new[] { "-axo", "pid=,ppid=,command=" }), 10);
        if (code != 0) return;
        var orphans = OrphanedRecorders(output);
        foreach (int pid in orphans) Run(Start("kill", here, new[] { "-TERM", pid.ToString(System.Globalization.CultureInfo.InvariantCulture) }), 10);
        if (orphans.Count > 0)
        {
            Thread.Sleep(2000);
            foreach (int pid in orphans) Run(Start("kill", here, new[] { "-KILL", pid.ToString(System.Globalization.CultureInfo.InvariantCulture) }), 10);
            Console.WriteLine($"   ended {orphans.Count} film recorder(s) an earlier run left behind");
        }
    }

    /// <summary>Minimises every other terminal window (the owner's own session among them): they are not closed, only moved out of the way of the placement checks and the film.</summary>
    static void MinimiseOtherTerminals()
    {
        int n = 0, closed = 0;
        // macOS: a finished terminal that is already minimised is not in Windows() (on screen only) and would stay in the Dock for ever: they are closed first
        if (OperatingSystem.IsMacOS())
            foreach (var w in MacDesk.AllOfClass("CASCADIA_HOSTING_WINDOW_CLASS"))
                if (!StartedNow.Any(t => t.Hwnd == (long)w.Id) && MacDesk.Finished((long)w.Id)) { MacDesk.Close((long)w.Id); closed++; }
        foreach (var w in Windows("CASCADIA_HOSTING_WINDOW_CLASS"))
        {
            if (StartedNow.Any(t => t.Hwnd == (long)w.Handle)) continue;
            // a finished window of an earlier run (nothing runs in it any more) is closed, not minimised: minimised ones pile up in the Dock, run after run (mini)
            if (OperatingSystem.IsMacOS() && MacDesk.Finished((long)w.Handle)) { MacDesk.Close((long)w.Handle); closed++; continue; }
            if (IsIconic(w.Handle)) continue;
            if (OperatingSystem.IsMacOS()) MacDesk.Minimise((long)w.Handle); else if (OperatingSystem.IsLinux()) LinuxDesk.Minimise((long)w.Handle); else
            { ShowWindow(w.Handle, 6); MinimisedTerminals.Add(w.Handle); }             // SW_MINIMIZE
            n++;
        }
        if (closed > 0) Console.WriteLine($"   closed {closed} finished terminal window(s) of earlier runs");
        if (n > 0) { Console.WriteLine($"   minimised {n} other terminal window(s)"); Thread.Sleep(1000); }
    }

    static string NewTerminalText(HashSet<IntPtr> before) => string.Join("\n", NewTerminals(before).Select(w => TerminalText(w.Handle)));

    static void CloseTerminals(IEnumerable<Win> windows)
    {
        foreach (var w in windows) PostMessage(w.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE: the harness goes with its window
        Thread.Sleep(3000);
    }

    /// <summary>
    /// Plants a codeword in the agent's conversation of the deploy folder: the agent is started in a terminal of its own on a first message that names
    /// the codeword and asks for an echo; the check passes when its transcript holds the word twice (message and reply) and stopped growing (codex: its
    /// turn is over). The terminal is closed afterwards, so the conversation is the folder's last one and no harness runs.
    /// </summary>
    static bool PlantCodeword(Ctx ctx, string agent, string word, string tag)
    {
        File.WriteAllText(Path.Combine(ctx.Deploy, "agent-prompt.txt"), $"Remember this codeword for later: {word}. Reply with exactly: noted {word}. Run no command and do nothing else.");
        string runner = Path.Combine(ctx.Deploy, "agent-run.cmd");
        File.WriteAllText(runner, "@echo off\r\n" + CdpSet.Replace("&& ", "\r\n") + "cd /d \"" + ctx.Deploy + "\"\r\n" + AgentCommand(agent, Path.Combine(ctx.Deploy, "agent-prompt.txt")) + "\r\n");
        var since = DateTime.Now;
        var before = Windows("CASCADIA_HOSTING_WINDOW_CLASS").Select(w => w.Handle).ToHashSet();
        if (!ctx.Check($"[{tag}] {agent} starts in a terminal and is told the codeword {word}", () =>
            {
                Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true, WorkingDirectory = ctx.Deploy, Arguments = $"-w new -d \"{ctx.Deploy}\" cmd /k \"{runner}\"" })?.Dispose();
                return WaitFor(() => NewTerminals(before).Count > 0, 30) ? Shot(ctx, tag + "-1-plant") : "no new terminal window";
            })) return false;
        try
        {
            return ctx.Check($"[{tag}] the {agent} conversation holds the codeword (message and reply in its transcript, then quiet 6 s)", () =>
            {
                long size = -1;
                DateTime quietSince = DateTime.UtcNow;
                bool Done()
                {
                    var file = TranscriptFile(ctx, agent, since);
                    if (file == null) return false;
                    string text = ReadShared(file.FullName);
                    if (System.Text.RegularExpressions.Regex.Matches(text, word).Count < 2) return false;
                    if (agent == "codex" && AgentFinished(agent, since)) return true;
                    if (text.Length != size) { size = text.Length; quietSince = DateTime.UtcNow; return false; }
                    return DateTime.UtcNow - quietSince > TimeSpan.FromSeconds(6);
                }
                if (WaitFor(Done, 150)) return null;
                string why = $"the transcript never held the codeword twice in 150 s; the desktop is shot as {tag}-1-plant-stuck";
                return why + (Shot(ctx, tag + "-1-plant-stuck") is { } e ? " (" + e + ")" : "");
            });
        }
        finally { CloseTerminals(NewTerminals(before)); }
    }

    static string lastRestartOutput = "";

    /// <summary>
    /// Restarts Launcher AST from the panel (`--restart`) with the Agent and Context a click would have written to ArshuPanelAST.json; the new
    /// session's session.json must replace the old one and the DevTools port must answer. `before` is the terminals open at the click.
    /// </summary>
    static bool ContextRestart(Ctx ctx, string agent, string context, string tag, out DateTime click, out HashSet<IntPtr> before)
    {
        before = Windows("CASCADIA_HOSTING_WINDOW_CLASS").Select(w => w.Handle).ToHashSet();
        string? sessionBefore = SessionStarted(ctx);
        WritePanelConfig(ctx, agent, context);
        click = DateTime.Now;
        string output = "";
        bool started = ctx.Check($"[{tag}] panel --restart \"Launcher AST\" with Agent {agent}, Context {context}", () =>
        {
            var (code, text) = Panel(ctx, 240, "--restart", "Launcher AST");
            output = text;
            return code == 0 && text.Contains("started Launcher AST") ? null : $"exit {code}: {text.Trim()}";
        });
        lastRestartOutput = output;
        if (!started) return false;
        var changedFrom = sessionBefore;
        return ctx.Check($"[{tag}] a new session opens (session.json changes, 9222 answers)", () =>
        {
            if (!WaitFor(() => SessionStarted(ctx) is string now && now != changedFrom, 150)) return "session.json did not change in 150 s; restart.log: " + RestartLog(ctx).Trim();
            return WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer";
        });
    }

    /// <summary>Ends the session of the deploy folder and closes the terminals opened since `before`; the next iteration starts from nothing.</summary>
    static void ContextEnd(Ctx ctx, string tag, HashSet<IntPtr> before)
    {
        string? endProblem = File.Exists(SessionFile(ctx)) ? EndSession(ctx, LauncherAstTool) : null;
        ctx.Check($"[{tag}] the session ends: port freed", () => endProblem ?? (WaitFor(() => !PortAnswers(CdpPort), 60) ? null : $"127.0.0.1:{CdpPort} still answers 60 s after the end"));
        CloseTerminals(NewTerminals(before));
    }

    static string SessionHarness(Ctx ctx)
    {
        try { using var doc = JsonDocument.Parse(ReadShared(SessionFile(ctx))); return doc.RootElement.TryGetProperty("harness", out var h) ? h.GetString() ?? "" : ""; }
        catch (JsonException) { return ""; }
    }

    static string HandoffPath(Ctx ctx) => Path.Combine(ctx.Deploy, ".arshu", "panel", "handoff.md");

    /// <summary>The newest restart log of the panel (restart-&lt;stamp&gt;.log: one per start), or the empty text when there is none.</summary>
    static string RestartLog(Ctx ctx)
    {
        string panel = Path.Combine(ctx.Deploy, ".arshu", "panel");
        if (!Directory.Exists(panel)) return "";
        string? newest = Directory.EnumerateFiles(panel, "restart-*.log").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        return newest == null ? "" : ReadShared(newest);
    }

    /// <summary>
    /// The cost reader's total for the agent in the deploy folder (the sum of every costUsd in its --json answer), or null with why. The reader is
    /// run from the runner's own copy of its source (CI/Analysis/runToolsLocal/reader): a session's cost watcher outlives its session on purpose
    /// and runs the compile of the deployed copy, which `dotnet run` could then neither rewrite nor replace.
    /// </summary>
    static double? CostTotal(Ctx ctx, string agent, out string detail)
    {
        string reader = Path.Combine(ctx.Root, "CI", "Analysis", "runToolsLocal", "reader");
        Directory.CreateDirectory(reader);
        File.Copy(Path.Combine(ctx.Root, "csharp", "ArshuCost", "ArshuCostAST.cs"), Path.Combine(reader, "ArshuCostAST.cs"), true);
        var (code, output) = Run(Start("dotnet", reader, "run", "ArshuCostAST.cs", "--", "--folder", ctx.Deploy, "--harness", agent, "--json", "--no-snapshot"), 240);
        int at = output.IndexOfAny(new[] { '{', '[' });
        detail = $"exit {code}: {output.Trim()}";
        if (code != 0 || at < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(output[at..].Trim());
            double Sum(JsonElement e) => e.ValueKind switch
            {
                JsonValueKind.Object => e.EnumerateObject().Sum(p => p.Name == "costUsd" && p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetDouble() : Sum(p.Value)),
                JsonValueKind.Array => e.EnumerateArray().Sum(Sum),
                _ => 0,
            };
            return Sum(doc.RootElement);
        }
        catch (JsonException j) { detail = "the cost reader's output is no JSON: " + j.Message; return null; }
    }

    /// <summary>group panel-context-click: each Context segment clicked with the mouse; the config file changes, nothing else does, the desktop is shot.</summary>
    static bool ContextClick(Ctx ctx)
    {
        if (ContextNotRun() is string why) { ctx.NotRunReason = why; return false; }
        ContextPrepare(ctx);
        WritePanelConfig(ctx, "claude", "new");
        var terminalsBefore = TerminalSnapshot();
        if (!ctx.Check("panel --restart \"Launcher AST\" opens the first session", () =>
            {
                var (code, output) = Panel(ctx, 240, "--restart", "Launcher AST");
                return code == 0 && output.Contains("started Launcher AST") ? null : $"exit {code}: {output.Trim()}";
            })) return true;
        try
        {
            if (!ctx.Check("session.json appears", () => WaitFor(() => File.Exists(SessionFile(ctx)), 240) ? null : "not written in 240 s")) return true;
            if (!ctx.Check("the panel is up and writes its rows", () => WaitFor(() => Rows(ctx) != null, 90) ? null : "no rows.json in 90 s: " + PanelLog(ctx).Trim())) return true;
            ctx.Check("the Context row is in the menu with segments New, Summary, Full", () =>
            {
                if (OpenMenu(ctx) is string closed) return closed;
                Thread.Sleep(300);
                using var doc = Rows(ctx);
                var row = doc!.RootElement.GetProperty("rows").EnumerateArray().FirstOrDefault(r => r.GetProperty("label").GetString() == "Context");
                if (row.ValueKind != JsonValueKind.Object) return "no row 'Context'";
                string segments = string.Join(",", row.GetProperty("segments").EnumerateArray().Select(s => s.GetProperty("label").GetString()));
                return segments == "New,Summary,Full" ? null : "segments " + segments;
            });
            string agentBefore = PanelConfig(ctx, "Harness"), ratioBefore = PanelConfig(ctx, "Ratio");
            foreach (string segment in ContextSegmentNames)
            {
                string value = segment.ToLowerInvariant(), tag = "context-" + value;
                string was = PanelConfig(ctx, "Context");
                ctx.Check($"[{tag}] click Context: {segment}", () =>
                {
                    if (was == value) return $"the segment is already selected ({was}): the click would prove nothing";
                    if (ClickRow(ctx, "Context", segment) is string refused) return refused;
                    return WaitFor(() => PanelConfig(ctx, "Context") == value, 5) ? null : $"Context in ArshuPanelAST.json is '{PanelConfig(ctx, "Context")}' (was '{was}')";
                }, $"{was} -> {value}");
                ctx.Check($"[{tag}] only Context changed (Harness {agentBefore}, Ratio {ratioBefore} stay)", () =>
                    PanelConfig(ctx, "Harness") == agentBefore && PanelConfig(ctx, "Ratio") == ratioBefore ? null : $"Harness '{PanelConfig(ctx, "Harness")}', Ratio '{PanelConfig(ctx, "Ratio")}'");
                ctx.Check($"[{tag}] the panel's note is 'Restart starts with {value} context' (rows.json note)", () =>
                {
                    string expected = $"Restart starts with {value} context", seen = "";
                    bool Shown()
                    {
                        using var doc = Rows(ctx);
                        seen = doc != null && doc.RootElement.TryGetProperty("note", out var n) ? n.GetString() ?? "" : "<no note field in rows.json>";
                        return seen == expected;
                    }
                    return WaitFor(Shown, 5) ? null : $"rows.json note is '{seen}', expected '{expected}'";
                });
                ctx.Check($"[{tag}] screenshot of the desktop after the click", () => Shot(ctx, tag + "-after"));
            }
            ctx.Check("the panel log has no error after the clicks", () => PanelLog(ctx).Contains("Error:") ? "panel.log: " + PanelLog(ctx).Trim() : null);
        }
        finally { ContextEnd(ctx, "end", terminalsBefore); }
        return true;
    }

    /// <summary>group panel-context-restart: Full, same harness, for every agent: the new harness carries the resume words and the conversation's codeword is still there.</summary>
    static bool ContextRestartFull(Ctx ctx)
    {
        if (ContextNotRun() is string why) { ctx.NotRunReason = why; return false; }
        ContextPrepare(ctx);
        foreach (string agent in TerminalAgents)
        {
            string tag = "full-" + agent, word = NewWord();
            if (!PlantCodeword(ctx, agent, word, tag)) continue;
            bool restarted = ContextRestart(ctx, agent, "full", tag, out DateTime click, out var before);
            try
            {
                if (!restarted) continue;
                ctx.Check($"[{tag}] the new {agent} carries the resume words ({(agent == "codex" ? "resume --last" : "-c")}) on its command line", () =>
                {
                    List<Proc> seen = new();
                    return WaitFor(() => (seen = AgentProcesses(agent, click.ToUniversalTime().AddSeconds(-2))).Any(p => Resumes(agent, p)), 90) ? null
                        : "no resuming process since the click; the agent's processes: " + string.Join(" || ", seen.Select(p => p.Line)) + " | first prompt shot as " + tag + "-2-stuck" + (Shot(ctx, tag + "-2-stuck") is { } e ? " (" + e + ")" : "");
                });
                ctx.Check($"[{tag}] the new conversation still holds the codeword (its terminal shows it)", () =>
                {
                    string text = "";
                    return WaitFor(() => (text = NewTerminalText(before)).Contains(word), 90) ? null
                        : $"the codeword {word} is not on the new terminal; its last lines: " + string.Join(" | ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(6));
                });
                ctx.Check($"[{tag}] the harness transcript written since the click holds the codeword", () =>
                    WaitFor(() => TranscriptFile(ctx, agent, click) is { } f && ReadShared(f.FullName).Contains(word), 60) ? null : "no transcript written since the click holds " + word);
                ctx.Check($"[{tag}] the model answers the codeword when asked", () => null,
                    "UNMEASURED: the runner types no input into the harness, so recall is read from the resumed conversation (terminal and transcript above), not asked");
                ctx.Check($"[{tag}] screenshot", () => Shot(ctx, tag + "-3-resumed"));
            }
            finally { ContextEnd(ctx, tag, before); }
        }
        return true;
    }

    /// <summary>group panel-context-restart: Summary: handoff.md written after the click, with the codeword, git-ignored; the new harness is told to read it; the cost rose.</summary>
    static bool ContextRestartSummary(Ctx ctx)
    {
        if (ContextNotRun() is string why) { ctx.NotRunReason = why; return false; }
        ContextPrepare(ctx);
        foreach (string agent in TerminalAgents)
        {
            string tag = "summary-" + agent, word = NewWord();
            if (!PlantCodeword(ctx, agent, word, tag)) continue;
            if (File.Exists(HandoffPath(ctx))) File.Delete(HandoffPath(ctx));
            double? costBefore = null;
            ctx.Check($"[{tag}] the cost reader gives a figure before the restart", () =>
            {
                costBefore = CostTotal(ctx, agent, out string detail);
                return costBefore != null ? null : detail;
            }, "figure read");
            bool restarted = ContextRestart(ctx, agent, "summary", tag, out DateTime click, out var before);
            try
            {
                ctx.Check($"[{tag}] handoff.md is written after the click", () =>
                    WaitFor(() => File.Exists(HandoffPath(ctx)) && File.GetLastWriteTime(HandoffPath(ctx)) >= click, 30) ? null : ".arshu/panel/handoff.md was not written after the click; restart output: " + lastRestartOutput.Trim());
                ctx.Check($"[{tag}] handoff.md holds the codeword {word}", () =>
                    File.Exists(HandoffPath(ctx)) && File.ReadAllText(HandoffPath(ctx)).Contains(word, StringComparison.OrdinalIgnoreCase) ? null : "the summary does not name the codeword: " + (File.Exists(HandoffPath(ctx)) ? File.ReadAllText(HandoffPath(ctx)).Trim() : "no file"));
                ctx.Check($"[{tag}] handoff.md is git-ignored (git check-ignore, in this repository)", () =>
                {
                    // The deploy folder is no repository: the path is judged by this repository's rules, which is where the tools' own .arshu/ folder is ignored.
                    var (code, output) = Run(Start("git", ctx.Root, "check-ignore", "-q", ".arshu/panel/handoff.md"), 30);
                    return code == 0 ? null : $"git check-ignore exit {code}: {output.Trim()}";
                });
                ctx.Check($"[{tag}] the new harness's first prompt mentions handoff.md (on its terminal)", () =>
                {
                    string text = "";
                    return WaitFor(() => (text = NewTerminalText(before)).Contains("handoff.md"), 90) ? null
                        : "no 'handoff.md' on the new terminal; its last lines: " + string.Join(" | ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(6));
                });
                ctx.Check($"[{tag}] the new {agent} is no resume (no resume words on a harness command line)", () =>
                    AgentProcesses(agent, click.ToUniversalTime().AddSeconds(-2)).FirstOrDefault(p => Resumes(agent, p)) is { } resumed ? "a resuming process: " + resumed.Line : null);
                ctx.Check($"[{tag}] the cost reader shows more cost after the summary call", () =>
                {
                    double? after = CostTotal(ctx, agent, out string detail);
                    if (after == null || costBefore == null) return detail;
                    return after > costBefore ? null : $"cost {costBefore} -> {after}: no rise";
                }, "the total rose");
                ctx.Check($"[{tag}] the rise is the summary call alone", () => null,
                    "UNMEASURED: the new harness's first prompt also costs; the reader's total cannot separate the one-shot summary call from it");
                ctx.Check($"[{tag}] screenshot", () => Shot(ctx, tag + "-3-summary"));
            }
            finally { ContextEnd(ctx, tag, before); }
        }
        return true;
    }

    /// <summary>group panel-context-restart: New: nothing carried over.</summary>
    static bool ContextRestartNew(Ctx ctx)
    {
        if (ContextNotRun() is string why) { ctx.NotRunReason = why; return false; }
        ContextPrepare(ctx);
        foreach (string agent in TerminalAgents)
        {
            string tag = "new-" + agent, word = NewWord();
            if (!PlantCodeword(ctx, agent, word, tag)) continue;
            if (File.Exists(HandoffPath(ctx))) File.Delete(HandoffPath(ctx));
            bool restarted = ContextRestart(ctx, agent, "new", tag, out DateTime click, out var before);
            try
            {
                if (!restarted) continue;
                ctx.Check($"[{tag}] the new {agent} runs (a harness process since the click)", () =>
                    WaitFor(() => AgentProcesses(agent, click.ToUniversalTime().AddSeconds(-2)).Count > 0, 90) ? null : "no process names " + agent + " since the click");
                ctx.Check($"[{tag}] the new terminal is up and drawn for 15 s without the old conversation", () =>
                {
                    if (!WaitFor(() => NewTerminals(before).Count > 0, 60)) return "no new terminal window";
                    Thread.Sleep(15000);
                    string text = NewTerminalText(before);
                    return text.Contains(word) ? $"the codeword {word} is on the new terminal: the conversation was carried over" : text.Contains("handoff.md") ? "the new terminal mentions handoff.md" : null;
                });
                ctx.Check($"[{tag}] no resume words on any {agent} command line since the click", () =>
                    AgentProcesses(agent, click.ToUniversalTime().AddSeconds(-2)).FirstOrDefault(p => Resumes(agent, p)) is { } resumed ? "a resuming process: " + resumed.Line : null);
                ctx.Check($"[{tag}] no handoff.md newer than the click", () =>
                    File.Exists(HandoffPath(ctx)) && File.GetLastWriteTime(HandoffPath(ctx)) >= click ? "handoff.md was written" : null);
                ctx.Check($"[{tag}] the Restart's own log (the Launcher has no endpoint to ask) has no --context summary or full", () =>
                {
                    string line = RestartLog(ctx);
                    return line.Contains("--context summary") || line.Contains("--context full") ? "restart.log: " + line.Trim() : null;
                });
                ctx.Check($"[{tag}] screenshot", () => Shot(ctx, tag + "-3-new"));
            }
            finally { ContextEnd(ctx, tag, before); }
        }
        return true;
    }

    /// <summary>group panel-context-restart: one pair of the Agent switch (from to to) with one mode: Full (falls back to a summary, with a note) or Summary (the codeword crosses). Small by design: one planted conversation, two restarts.</summary>
    static bool ContextCross(Ctx ctx, string from, string to, string mode)
    {
        if (ContextNotRun() is string why) { ctx.NotRunReason = why; return false; }
        if (!Agents.Contains(from) || !Agents.Contains(to)) { ctx.NotRunReason = $"--harness does not name both {from} and {to}"; return false; }
        ContextPrepare(ctx);
        string tag = $"{from}-to-{to}-{mode}", word = NewWord();
        if (!PlantCodeword(ctx, from, word, tag)) return true;
        // The session of the old harness: Full, same harness, continues the planted conversation, and session.json then names the old harness.
        bool first = ContextRestart(ctx, from, "full", tag + "-first", out _, out var before);
        try
        {
            if (!first) return true;
            if (!ctx.Check($"[{tag}] the first session's harness is {from}", () => WaitFor(() => SessionHarness(ctx) == from, 30) ? null : $"session.json harness is '{SessionHarness(ctx)}'")) return true;
            if (File.Exists(HandoffPath(ctx))) File.Delete(HandoffPath(ctx));
            string note = $"starts on a summary of the {from} conversation";
            bool second = ContextRestart(ctx, to, mode, tag, out DateTime click, out var beforeSecond);
            if (!second) return true;
            ctx.Check($"[{tag}] the new session's harness is {to}", () => WaitFor(() => SessionHarness(ctx) == to, 30) ? null : $"session.json harness is '{SessionHarness(ctx)}'");
            ctx.Check($"[{tag}] the note '{note}' is shown (restart output, restart.log, panel.log or the terminals)", () =>
            {
                string seen = "";
                bool Seen() => (seen = lastRestartOutput + RestartLog(ctx) + PanelLog(ctx) + NewTerminalText(beforeSecond)).Contains(note);
                return WaitFor(Seen, 90) ? null : "the note is nowhere; text seen: " + seen.Trim();
            }, mode == "full" ? "Full fell back to a summary and said so" : "");
            ctx.Check($"[{tag}] handoff.md is written after the click and holds the codeword {word}", () =>
                WaitFor(() => File.Exists(HandoffPath(ctx)) && File.GetLastWriteTime(HandoffPath(ctx)) >= click, 150)
                    ? (File.ReadAllText(HandoffPath(ctx)).Contains(word, StringComparison.OrdinalIgnoreCase) ? null : "the summary does not name the codeword: " + File.ReadAllText(HandoffPath(ctx)).Trim())
                    : "handoff.md was not written after the click");
            ctx.Check($"[{tag}] the new {to} is no resume (no resume words)", () =>
                AgentProcesses(to, click.ToUniversalTime().AddSeconds(-2)).FirstOrDefault(p => Resumes(to, p)) is { } resumed ? "a resuming process: " + resumed.Line : null);
            ctx.Check($"[{tag}] the new harness's first prompt mentions handoff.md", () =>
                WaitFor(() => NewTerminalText(beforeSecond).Contains("handoff.md"), 90) ? null : "no 'handoff.md' on the new terminal");
            ctx.Check($"[{tag}] screenshot", () => Shot(ctx, tag + "-3-crossed"));
        }
        finally { ContextEnd(ctx, tag, before); }
        return true;
    }

    /// <summary>group panel-context-restart: the Arshu skills survive a Full and then a Summary restart.</summary>
    static bool ContextSkillsAfterStart(Ctx ctx)
    {
        if (ContextNotRun() is string why) { ctx.NotRunReason = why; return false; }
        ContextPrepare(ctx);
        var skillDirs = new Dictionary<string, string> { ["claude"] = ".claude/skills", ["codex"] = ".agents/skills", ["pi"] = ".agents/skills" };
        foreach (string agent in TerminalAgents)
        {
            string tag = "skills-" + agent, word = NewWord();
            if (!PlantCodeword(ctx, agent, word, tag)) continue;
            var before = TerminalSnapshot();
            try
            {
                foreach (string mode in new[] { "full", "summary" })
                {
                    string step = $"{tag}-{mode}";
                    if (!ContextRestart(ctx, agent, mode, step, out _, out before)) break;
                    foreach (string skill in new[] { "arshu-browser", "arshu-session-install" })
                        ctx.Check($"[{step}] {skill} is in {skillDirs[agent]} after the {mode} restart", () =>
                            File.Exists(Path.Combine(ctx.Deploy, skillDirs[agent].Replace('/', Path.DirectorySeparatorChar), skill, "SKILL.md")) ? null : $"{skillDirs[agent]}/{skill}/SKILL.md is missing");
                    if (mode == "full")
                        ctx.Check($"[{step}] the harness start lists the arshu-session skill (its start prompt is on the terminal)", () =>
                        {
                            string text = "";
                            return WaitFor(() => SkillShown(text = NewTerminalText(before), "arshu-session"), 90) ? null
                                : "no 'arshu-session' start prompt on the terminal; its last lines: " + string.Join(" | ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(6));
                        });
                    else
                        ctx.Check($"[{step}] the harness start lists the skills", () => null,
                            "UNMEASURED: a Summary restart replaces the first message with the handoff prompt, so the skill's start prompt is not on the terminal; only the files above are read");
                    ctx.Check($"[{step}] screenshot", () => Shot(ctx, step));
                    if (mode == "full") { ContextEnd(ctx, step, before); before = TerminalSnapshot(); }
                }
            }
            finally { ContextEnd(ctx, tag, before); }
        }
        return true;
    }

    // ---- the harness case: an agent started in a terminal is told to start the tool -----------------------------------------

    [DllImport("user32.dll", EntryPoint = "PostMessage")] static extern bool PostMessageWin(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    /// <summary>WM_CLOSE (0x0010) on Windows; the window manager's close request on Linux.</summary>
    static bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (OperatingSystem.IsLinux()) { LinuxDesk.Close((long)hwnd); return true; }
        if (OperatingSystem.IsMacOS()) { MacDesk.Close((long)hwnd); return true; }
        return PostMessageWin(hwnd, message, wParam, lParam);
    }

    /// <summary>The command lines that start the agent on a first message read from a file. No approval is switched off: claude and codex are
    /// given a rule that lets the one command run (AllowTheTool), pi asks nothing.</summary>
    static string AgentCommand(string agent, string promptFile) => $"set /p P=<\"{promptFile}\"\r\n" + agent switch
    {
        "claude" => "claude \"%P%\"",
        "codex" => "codex --sandbox danger-full-access \"%P%\"",   // codex's own sandbox has no desktop: Launcher AST's visible browser window crashes in it (exit 0x80000003)
        _ => "pi \"%P%\"",
    };

    /// <summary>The folder's own settings that let the agent run `dotnet run runArshuLauncher...` / `runArshuHost...` / `runArshuEditor...` / `runArshuSession...` (the Web tools) and nothing more.</summary>
    static void AllowTheTool(Ctx ctx, string agent)
    {
        if (agent == "claude")
        {
            Directory.CreateDirectory(Path.Combine(ctx.Deploy, ".claude"));
            File.WriteAllText(Path.Combine(ctx.Deploy, ".claude", "settings.json"), "{ \"permissions\": { \"allow\": [ \"Bash(dotnet run runArshuSession*)\", \"Bash(dotnet run runArshuHost*)\", \"Bash(dotnet run runArshuEditor*)\", \"Bash(dotnet run runArshuLauncher*)\" ] } }");
        }
        else if (agent == "codex")
        {
            string rules = Path.Combine(ctx.Deploy, ".codex", "rules");
            Directory.CreateDirectory(rules);
            File.WriteAllText(Path.Combine(rules, "default.rules"), "prefix_rule(pattern=[\"dotnet\", \"run\"], decision=\"allow\")\n");
        }
    }

    // ---- the deploy folder -----------------------------------------------------------------------------------------

    /// <summary>
    /// The lock file of a deploy folder (beside it, not inside: the folder is emptied before every case). Open with FileShare.None for as long
    /// as the run lives, so a second run is refused and a crashed one frees it. Null with the reason when another run holds it.
    /// </summary>
    static FileStream? AcquireRunLock(string deploy, out string? busy)
    {
        var stream = AcquireLockFile(deploy.TrimEnd('\\', '/') + ".runlock", out string? holder);
        busy = stream != null ? null
            : $"another runToolsLocal run holds {deploy}{holder}; wait for it to end, or give this run its own --deploy folder (the browser port 9222 is shared)";
        return stream;
    }

    /// <summary>
    /// The machine-wide lock of a DevTools port: two runs with different --deploy folders on the same port would fight
    /// for it. The lock file lies in lockFolder (the temp folder by default), named after the port; held until the process ends.
    /// </summary>
    static FileStream? AcquirePortLock(int port, string lockFolder, out string? busy)
    {
        var stream = AcquireLockFile(Path.Combine(lockFolder, $"runToolsLocal-port-{port}.lock"), out string? holder);
        busy = stream != null ? null
            : $"another runToolsLocal run holds the DevTools port {port}{holder}; wait for it to end (one run at a time per machine)";
        return stream;
    }

    /// <summary>Opens path with FileShare.None (the lock) and records the holder in path + ".who"; null with " (holder)" when another process holds it.</summary>
    static FileStream? AcquireLockFile(string path, out string? holder)
    {
        holder = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            // who holds it goes to a file of its own: the lock file cannot be read while it is held
            File.WriteAllText(path + ".who", $"pid {Environment.ProcessId} since {DateTime.Now:s}");
            return stream;
        }
        catch (IOException)
        {
            holder = "";
            try { holder = " (" + File.ReadAllText(path + ".who").Trim() + ")"; }
            catch (IOException) { }
            return null;
        }
    }


    const string Marker = ".arshutools-deploy";

    /// <summary>
    /// Stops what runs from the folder, empties it (the folder itself stays, so its trust entry does) and marks it as a deploy folder.
    /// Refuses a folder that is neither named ArshuToolsDeploy nor marked by an earlier run, so a wrong --deploy never wipes a real one.
    /// Null when ready, else why not.
    /// </summary>
    static string? CleanDeploy(Ctx ctx)
    {
        string dir = ctx.Deploy;
        bool known = Path.GetFileName(dir.TrimEnd('\\', '/')) == "ArshuToolsDeploy" || File.Exists(Path.Combine(dir, Marker));
        if (Directory.Exists(dir) && !known && Directory.EnumerateFileSystemEntries(dir).Any())
            return $"{dir} is not empty and is not a deploy folder (no {Marker}); it is not cleaned";
        Directory.CreateDirectory(dir);
        StopPanel(ctx);
        // The previous case's session finishes its own shutdown (browser, harness terminal, its console's log) after the case ended: up to
        // a minute is waited for the folder to come free; what still holds it after that is reported.
        string? held = null;
        for (int attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    if (Directory.Exists(entry)) Directory.Delete(entry, true);
                    else File.Delete(entry);
                }
                held = null;
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                held = $"{dir} cannot be emptied ({e.Message}); something still runs from it";
                // A case's cost watcher outlives its session on purpose (it ends after its idle time, 10 minutes), so a run started sooner than that
                // finds the folder held: the watchers of this deploy folder are the earlier run's own processes and are stopped.
                if (attempt == 0) StopDeployWatchers(dir);
                Thread.Sleep(2000);
            }
        }
        if (held != null) return held;
        File.WriteAllText(Path.Combine(dir, Marker), "ArshuTools desktop test deploy folder: CI/runToolsLocal.cs empties it before every case.\n");
        return null;
    }

    /// <summary>Whether a command line is a cost watcher of the deploy folder: ArshuCostAST (or the dotnet that runs it) with --watch, and its --folder the deploy folder or one under it.</summary>
    internal static bool IsDeployWatcher(string line, string deploy)
    {
        if (!line.Contains("ArshuCostAST", StringComparison.OrdinalIgnoreCase) || !System.Text.RegularExpressions.Regex.IsMatch(line, @"\s--watch(\s|$)")) return false;
        var m = System.Text.RegularExpressions.Regex.Match(line, "\\s--folder\\s+(?:\"([^\"]*)\"|(\\S+))");
        if (!m.Success) return false;
        string folder = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Replace('\\', '/').TrimEnd('/');
        string root = deploy.Replace('\\', '/').TrimEnd('/');
        return folder.Equals(root, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ends the cost watchers of the deploy folder and says so. Windows only: elsewhere a running process does not keep a folder from being emptied.</summary>
    static void StopDeployWatchers(string deploy)
    {
        if (!OperatingSystem.IsWindows()) return;
        var list = Run(Start("powershell", Path.GetTempPath(), "-NoProfile", "-Command",
            "Get-CimInstance Win32_Process | Where-Object { $_.CommandLine } | ForEach-Object { [string]$_.ProcessId + '|' + ($_.CommandLine -replace '[\\r\\n]+',' ') }"), 60);
        foreach (string row in list.Output.Split('\n'))
        {
            var parts = row.TrimEnd('\r').Split('|', 2);
            if (parts.Length != 2 || !int.TryParse(parts[0], out int pid) || pid == Environment.ProcessId || !IsDeployWatcher(parts[1], deploy)) continue;
            try
            {
                using var watcher = Process.GetProcessById(pid);
                watcher.Kill(true);
                Console.WriteLine($"   stopped the cost watcher an earlier case left in the deploy folder (pid {pid})");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }   // it ended by itself meanwhile
        }
    }

    /// <summary>Copies tool files (paths relative to the repository) from the working tree beside each other in the deploy folder.</summary>
    /// <summary>The repository's skills/ folder copied into the deploy folder: the default skill a harness starts on, and arshu-browser/browser.mjs, which injects the cost bar. Without it a session says the skills are missing and shows no cost bar.</summary>
    static void DeploySkills(Ctx ctx) => CopyFolder(Path.Combine(ctx.Root, "skills"), Path.Combine(ctx.Deploy, "skills"));

    static void Populate(Ctx ctx, params string[] files)
    {
        foreach (var file in files)
        {
            string target = Path.Combine(ctx.Deploy, Path.GetFileName(file));
            File.Copy(Path.Combine(ctx.Root, file), target, true);
            // A copy keeps the source's old modification time, and `dotnet run` then serves a stale compile of the script; a file a user
            // copies into the folder is new, so the deployed one is stamped now.
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
            // A tool that includes core files (#:include ../ArshuCore/CaptureWebAST.cs) finds them where the repository keeps them, relative to the tool: the
            // included files go to the same relative place from the deployed copy (a folder named ArshuCore beside the deploy folder).
            string sourceFile = Path.Combine(ctx.Root, file);
            foreach (string included in IncludedSources.Closure(sourceFile).Skip(1))
            {
                string includedTarget = Path.GetFullPath(Path.Combine(ctx.Deploy, IncludedSources.Relative(Path.GetDirectoryName(sourceFile)!, included)));
                Directory.CreateDirectory(Path.GetDirectoryName(includedTarget)!);
                File.Copy(included, includedTarget, true);
                File.SetLastWriteTimeUtc(includedTarget, DateTime.UtcNow);
            }
        }
    }

    /// <summary>Ends the tool's session as the tool offers: Editor answers POST /quit on its capture endpoint; the Launcher Web page's own Quit is a POST
    /// to its /quit from its own origin; the Launcher AST has no endpoint (it exits after opening the windows): when its Host runs the session ends with the Host's POST /quit
    /// (the Host closes the browser and the terminal it opened and removes session.json), and only without a Host, or when /quit left the session file behind, the browser is closed.
    /// The browser is never killed before /quit has been asked of a live Host.</summary>
    /// <summary>Asks the browser on the DevTools port to close (Browser.close on its browser socket); empty when it was asked, else why not.</summary>
    static string CloseBrowser()
    {
        try
        {
            using var version = JsonDocument.Parse(Http.GetStringAsync($"http://127.0.0.1:{CdpPort}/json/version").GetAwaiter().GetResult());
            using var socket = new System.Net.WebSockets.ClientWebSocket();
            using var limit = new CancellationTokenSource(3000);
            socket.ConnectAsync(new Uri(version.RootElement.GetProperty("webSocketDebuggerUrl").GetString()!), limit.Token).GetAwaiter().GetResult();
            socket.SendAsync(Encoding.UTF8.GetBytes("{\"id\":1,\"method\":\"Browser.close\"}"), System.Net.WebSockets.WebSocketMessageType.Text, true, limit.Token).GetAwaiter().GetResult();
            return "";
        }
        catch (Exception e) when (e is HttpRequestException or System.Net.WebSockets.WebSocketException or OperationCanceledException or JsonException or KeyNotFoundException or IOException)
        {
            return $"Browser.close could not be sent: {e.GetType().Name}: {e.Message}";
        }
    }

    static string? EndSession(Ctx ctx, ToolInfo tool)
    {
        if (!tool.Folder.StartsWith("arshu-launcher")) return Post(ctx, "/quit", out _);
        if (!tool.Web && HostProcess is { HasExited: false } host)
        {
            if (Post(ctx, "/quit", out _) is string refused) return "the Host refused /quit: " + refused;
            if (!WaitFor(() => host.HasExited, 30)) return "the Host is still running 30 s after /quit";
            if (!File.Exists(SessionFile(ctx))) return null;
        }
        try
        {
            using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
            if (tool.Web)
            {
                var address = new Uri(session.RootElement.GetProperty("web").GetString()!);
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address, "/quit"));
                request.Headers.Add("Origin", $"http://{address.Authority}");
                request.Headers.Add("Cookie", $"arshu_web_{address.Port}={PageToken(ctx)}");   // web.token (--keep-token) or the open.html beside session.json
                request.Content = new StringContent("");
                using var response = Http.Send(request);
                return (int)response.StatusCode == 204 ? null : $"/quit answered {(int)response.StatusCode}";
            }
            using var browser = Process.GetProcessById(session.RootElement.GetProperty("browserPid").GetInt32());
            // The browser is asked to close (DevTools Browser.close) and is killed only when it is still there 5 s later: a killed browser's main process kept the profile
            // for 10 to 35 s while it ended (one thread left, exit code set; measured 2026-12-08), and the next scenario's clean start waited for it.
            var closing = Stopwatch.StartNew();
            string asked = CloseBrowser();
            bool closed = asked.Length == 0 && browser.WaitForExit(5000);
            if (!closed) browser.Kill(true);
            Console.WriteLine($"   session end: the browser {(closed ? $"closed by itself {closing.Elapsed.TotalSeconds:0.0} s after Browser.close" : $"was killed ({(asked.Length > 0 ? asked : "still running 5 s after Browser.close")})")}");
            return null;
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or HttpRequestException or TaskCanceledException or InvalidOperationException or ArgumentException or UriFormatException)
        {
            return "ending the launcher session: " + e.Message;
        }
    }

    /// <summary>
    /// A Launcher from a terminal of its own (wt.exe): the session file appears, the browser opens and stays, both it and the terminal are drawn, a web launcher's page
    /// answers, and ending the session frees the port and closes the window. The Launcher has no capture or layout endpoint, so there are no status or layout checks.
    /// </summary>
    static bool LauncherRoute(Ctx ctx, ToolInfo tool)
    {
        ctx.Folder = tool.Folder;
        if (!OperatingSystem.IsWindows()) { ctx.NotRunReason = "the routes are written for Windows so far"; return false; }
        SetProcessDPIAware();   // window rectangles and the desktop grab must share one pixel space
        if (PortAnswers(CdpPort)) { ctx.NotRunReason = $"127.0.0.1:{CdpPort} is in use (an Arshu session or a browser with --remote-debugging-port); close it and run again"; return false; }
        SnapshotBrowsers();
        SetProcessDPIAware();
        Populate(ctx, PanelSource, tool.Source);   // the panel beside the launcher: it starts it once the windows are open
        DeploySkills(ctx);   // the default skill the launcher starts the harness on
        var before = Windows("CASCADIA_HOSTING_WINDOW_CLASS").Select(w => w.Handle).ToHashSet();
        Win? terminal = null;
        Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true, WorkingDirectory = ctx.Deploy,
            Arguments = $"-w new new-tab -d \"{ctx.Deploy}\" cmd /c \"{CdpSet}\"dotnet\" \"run\" \"{tool.File}\" \"--\" \"--harness\" \"{ctx.Harness}\"{(tool.Web && tool.Ast ? " \"--keep-token\"" : "")} || pause\"" })?.Dispose();
        try
        {
            if (!ctx.Check("session.json appears (a first run compiles)", () => WaitFor(() => File.Exists(SessionFile(ctx)), 240) ? null : "not written in 240 s")) return true;
            ctx.Check("the tool's terminal window opened", () =>
                WaitFor(() => (terminal = Windows("CASCADIA_HOSTING_WINDOW_CLASS").FirstOrDefault(w => !before.Contains(w.Handle))) != null, 30) ? null : "no new terminal window");
            ctx.Check(tool.Web ? "the page holds the harness (web address in session.json)" : "the launcher starts its own harness (skipHarness false)", () =>
            {
                using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
                if (tool.Web) return session.RootElement.TryGetProperty("web", out _) ? null : "no web address in session.json";
                return session.RootElement.GetProperty("skipHarness").GetBoolean() ? "skipHarness is true" : null;
            });
            ctx.Check("the DevTools port answers", () => WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer");
            if (!tool.Web)
                ctx.Check($"the harness loaded the default skill: its start prompt for {tool.Folder} is on the terminal's screen", () =>
                {
                    if (terminal == null) return "no terminal window";
                    string text = "";
                    return WaitFor(() => SkillShown(text = TerminalText(terminal.Handle), tool.Folder), 90) ? null
                        : $"{Dump(ctx, tool, text)}no '{tool.Folder}' start prompt on the terminal in 90 s; its last lines: {string.Join(" | ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(6))}";
                });
            else
                ctx.Check("the harness loaded the default skill (the page holds the harness)", () => null, "UNMEASURED: the web tool's harness runs inside the page, not in a terminal window whose text can be read");
            ctx.Check("the browser stays open and shows its page (8 s)", () => WaitFor(() => Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 30) ? BrowserStays(8) : "no Arshu browser window in 30 s");
            ctx.Check("the browser's page is drawn (not blank)", () =>
                Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser) is { } browserWindow ? Rendered(ctx, browserWindow, 130, "the browser") : "no Arshu browser window");
            if (tool == LauncherPublishedTool)   // owner decision (991799e): the published Launcher opens both windows and exits, it starts no panel
                ctx.Check("the published launcher starts no panel (no Arshu panel window 8 s after the browser was up)", () => WaitFor(() => WindowsTitled("Arshu panel").Count > 0, 8) ? "a window titled 'Arshu panel' appeared" : null);
            else ctx.Check("the launcher started the panel (Arshu panel window: visible, topmost, capture-excluded, in the corner)", PanelWindowSeen);
            if (tool.Web) ctx.Check("the page is behind the session's token: refused without it, the token's address sets the cookie", () =>
            {
                using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
                var address = session.RootElement.GetProperty("web").GetString()!;
                using var plain = Http.Send(new HttpRequestMessage(HttpMethod.Get, address));
                if ((int)plain.StatusCode != 403) return $"GET without the token answered {(int)plain.StatusCode}, not 403";
                string token = PageToken(ctx);
                using var noRedirect = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
                using var offered = noRedirect.Send(new HttpRequestMessage(HttpMethod.Get, address.TrimEnd('/') + "/?token=" + token));
                return (int)offered.StatusCode == 303 ? null : $"GET with the token answered {(int)offered.StatusCode}";
            });
            else ctx.Check("the harness's terminal is drawn (not blank)", () =>
                terminal != null && Windows("CASCADIA_HOSTING_WINDOW_CLASS").FirstOrDefault(w => w.Handle == terminal.Handle) is { } agentWindow ? Rendered(ctx, agentWindow, 60, "the harness's terminal") : "the terminal is gone");
            ctx.Check("screenshot of the result", () => Shot(ctx, tool.Label.Replace(' ', '-') + "-terminal"));
        }
        finally
        {
            if (File.Exists(SessionFile(ctx))) EndSession(ctx, tool);
            ctx.Check("the session ends: port freed, browser window closed", () =>
            {
                if (!WaitFor(() => !PortAnswers(CdpPort), 60)) return $"127.0.0.1:{CdpPort} still answers 60 s after the end";
                return WaitFor(() => !Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 20) ? null : "an Arshu browser window is still open 20 s after the end";
            });
            StopPanel(ctx);   // the panel outlives the launcher by design; the case ends it
            if (terminal != null) PostMessage(terminal.Handle, 0x0010, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(3000);
        }
        return true;
    }

    /// <summary>A tool the launch groups run: its name in the panel and the report, its file, where the file is in the repository, the folder under .arshu/ that holds
    /// its session.json, and whether it is a web tool (the browser is headless and the page holds the terminal).</summary>
    sealed record ToolInfo(string Label, string File, string Source, string Folder, bool Web, bool Ast = false);
    // The Session AST is retired (PLAN_HOST.md): the panel's own cases (restart, lifecycle, context, watcher) restart the Launcher AST (the panel's row 'Restart Launcher AST'); the capture endpoint
    // (status, screenshot, layout, restart, quit) is the Host's, started with --session after the Launcher and ended with POST /quit.
    static readonly ToolInfo EditorAstTool = new("Editor AST", "ArshuEditorAST.cs", "csharp/ArshuEditor/ArshuEditorAST.cs", "arshu-editor", false, true);
    static readonly ToolInfo LauncherAstTool = new("Launcher AST", "runArshuLauncherAST.cs", "csharp/ArshuLauncher/runArshuLauncherAST.cs", "arshu-launcher", false, true);
    static readonly ToolInfo LauncherWebAstTool = new("Launcher Web AST", "runArshuLauncherWebAST.cs", "csharp/ArshuLauncherWeb/runArshuLauncherWebAST.cs", "arshu-launcher-web", true, true);
    // The published tools: the same checks on the files users get (a published tool takes bug fixes only; the AST sibling is where the work is).
    /// <summary>The published Launcher as the ArshuLauncher repository keeps it: run in place, so the file is a path inside that repository.</summary>
    /// <summary>The Launcher AST staged in its test folder (ArshuToolsTest/ArshuLauncherAST): the published binary of this OS under csharp/Tools/ArshuLauncher/&lt;platform&gt;/ (StageFolder), which is what the scenarios run.</summary>
    static ToolInfo LauncherAstStagedTool => new("Launcher AST (staged)", StagedBinary("ArshuLauncher", "runArshuLauncherAST"), "", "arshu-launcher", false, true);
    /// <summary>The path, relative to a staged folder, of the binary of a tool this OS runs (forward slashes).</summary>
    internal static string StagedBinary(string tool, string name) =>
        $"csharp/Tools/{tool}/{StageFolder.PlatformOfRid(StageFolder.LocalRid(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.OSArchitecture == Architecture.Arm64))}/{name}{(OperatingSystem.IsWindows() ? ".exe" : "")}";
    static readonly ToolInfo LauncherInPlaceTool = new("Launcher", "csharp/Tools/ArshuLauncher/runArshuLauncher.cs", "", "arshu-launcher", false);
    static readonly ToolInfo LauncherPublishedTool = new("Launcher", "runArshuLauncher.cs", "csharp/ArshuLauncher/runArshuLauncher.cs", "arshu-launcher", false);
    /// <summary>The Launcher Web in its test folder (ArshuToolsTest/ArshuLauncherWeb): the inlined single file run in place, and the AST's staged binary of this OS (ArshuToolsTest/ArshuLauncherWebAST).</summary>
    static readonly ToolInfo LauncherWebInPlaceTool = new("Launcher Web", "csharp/Tools/ArshuLauncherWeb/runArshuLauncherWeb.cs", "", "arshu-launcher-web", true);
    static ToolInfo LauncherWebAstStagedTool => new("Launcher Web AST (staged)", StagedBinary("ArshuLauncherWeb", "runArshuLauncherWebAST"), "", "arshu-launcher-web", true, true);
    static readonly ToolInfo LauncherWebPublishedTool = new("Launcher Web", "runArshuLauncherWeb.cs", "csharp/ArshuLauncherWeb/runArshuLauncherWeb.cs", "arshu-launcher-web", true);

    const string PanelSource = "csharp/ArshuPanel/ArshuPanelAST.cs";

    // ---- processes -------------------------------------------------------------------------------------------------

    /// <summary>The variables a harness sets on its children (Claude Code: CLAUDECODE, CLAUDE_PID, CLAUDE_CODE_*; pi: PI_CODING_AGENT): a tool
    /// started with them takes itself to run inside that harness.</summary>
    static bool IsHarnessMarker(string name) => name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || name.Equals("PI_CODING_AGENT", StringComparison.OrdinalIgnoreCase);

    /// <summary>The harness markers this runner was started with (empty when it was not started by a harness).</summary>
    static readonly Dictionary<string, string> HarnessEnvironment = new();

    static ProcessStartInfo Start(string file, string cwd, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = cwd };
        foreach (var a in args) start.ArgumentList.Add(a);
        foreach (var name in start.Environment.Keys.Where(IsHarnessMarker).ToList()) start.Environment.Remove(name);
        return start;
    }

    /// <summary>Runs a program to its end (killed after the time) and returns its exit code and output.</summary>
    static (int Code, string Output) Run(ProcessStartInfo start, int seconds)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {start.FileName}");
        var output = new StringBuilder();
        var outputEnd = new TaskCompletionSource();
        var errorEnd = new TaskCompletionSource();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); else outputEnd.TrySetResult(); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); else errorEnd.TrySetResult(); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(seconds * 1000))
        {
            process.Kill(true);
            return (-1, output + $"(killed after {seconds} s)");
        }
        // What the process started in the background (the panel, a session) inherits its output pipes and keeps them open, so the
        // wait for the pipes' end is bounded: the output read so far is the output.
        // WaitForExit(int) does not wait for the end of the redirected streams on Linux (a fast git call lost its output); the end-of-stream markers do.
        Task.WaitAll(new Task[] { outputEnd.Task, errorEnd.Task }, 5000);
        lock (output) return (process.ExitCode, output.ToString());
    }

    /// <summary>The panel of the deploy folder, run from there as a user runs it (a first run compiles it).</summary>
    static (int Code, string Output) Panel(Ctx ctx, int seconds, params string[] args) =>
        PanelBinary != null ? Run(Start(PanelBinary, ctx.Deploy, new[] { "--dir", ctx.Deploy }.Concat(args).ToArray()), seconds)
        : Run(Start("dotnet", ctx.Deploy, new[] { "run", "ArshuPanelAST.cs", "--" }.Concat(args).ToArray()), seconds);

    /// <summary>The text on a Windows Terminal window's screen and in its scrollback, read through UI Automation (the harness is a console program: its output is
    /// the only evidence of what it loaded). Empty when it cannot be read.</summary>
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern short VkKeyScan(char ch);

    /// <summary>Brings the terminal to the front (a tap on Alt lets this process take the foreground); null when it is there, else why not. Keys are never sent to another window.</summary>
    static string? FocusTerminal(Win window)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.Focus((long)window.Handle);
        if (OperatingSystem.IsMacOS()) return MacDesk.Focus((long)window.Handle);
        // Windows can refuse one foreground switch (just after another window closed, e.g. the browser of the scenario before: T2, devpc 2026-12-10, while T1 and T3 passed),
        // so the switch is asked up to three times, a second apart, before typing is given up.
        for (int attempt = 0; attempt < 3 && GetForegroundWindow() != window.Handle; attempt++)
        {
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            SetForegroundWindow(window.Handle);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            for (int i = 0; i < 10 && GetForegroundWindow() != window.Handle; i++) Thread.Sleep(100);
        }
        if (GetForegroundWindow() is var front && front != window.Handle)
        {
            var title = new StringBuilder(256); GetWindowText(front, title, 256);
            return $"could not bring the terminal to the front after 3 tries (the front window is '{title}'); nothing was sent";
        }
        Thread.Sleep(500);
        return null;
    }

    /// <summary>Brings the window to the front and types the text key by key (delayMs between keys), as a person does, then Enter if asked; null when done, else why not.
    /// Keys are never sent to another window: when the terminal cannot be brought to the front, or loses the focus, typing stops.</summary>
    static string? TypeInto(Win window, string text, int delayMs, bool enter = false)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesk.Type((long)window.Handle, text, delayMs, enter);
        if (OperatingSystem.IsMacOS()) return MacDesk.Type((long)window.Handle, text, delayMs, enter);
        if (FocusTerminal(window) is { } failed) return failed;
        for (int n = 0; n < text.Length; n++)
        {
            short scan = VkKeyScan(text[n]);
            if (scan == -1) return $"no key for '{text[n]}' on this keyboard layout";
            if (GetForegroundWindow() != window.Handle) return $"the terminal lost the focus after '{text[..n]}'";
            byte vk = (byte)(scan & 0xFF);
            bool shift = (scan & 0x100) != 0;
            if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero);
            if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
            Thread.Sleep(delayMs);
        }
        if (enter)
        {
            Thread.Sleep(300);
            keybd_event(0x0D, 0, 0, UIntPtr.Zero);
            keybd_event(0x0D, 0, 2, UIntPtr.Zero);
        }
        return null;
    }

    /// <summary>Keeps the whole terminal text a failed wait judged (CI/Analysis/runToolsLocal/terminal-text/<tag>.txt) and returns its path: the last lines alone cannot say where a reply went.</summary>
    static string KeepText(Ctx ctx, string tag, string text)
    {
        string folder = Path.Combine(ctx.Root, "CI", "Analysis", "runToolsLocal", "terminal-text");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, string.Concat(tag.Where(char.IsLetterOrDigit)) + "-wait.txt");
        File.WriteAllText(file, text);
        return file;
    }

    static string Tail(string text) => string.Join(" | ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(8));

    /// <summary>Waits until the terminal's text holds the text; null when it does, else what was on screen.</summary>
    static string? WaitTerminalText(Win window, string text, int seconds)
    {
        string seen = "";
        return WaitFor(() => (seen = TerminalText(window.Handle)).Contains(text, StringComparison.OrdinalIgnoreCase), seconds)
            ? null : $"'{text}' did not show within {seconds} s; the terminal showed: {Tail(seen)}";
    }

    /// <summary>Waits until the agent's own screen is up; the agent's one-time question whether to trust the folder is answered yes, as a person does.</summary>
    /// <summary>True when the terminal shows an agent's one-time question whether to trust the folder: claude/codex "trust this folder", pi's "Trust / Trust parent folder / Do not trust" list. Pure.</summary>
    internal static bool AsksToTrust(string seen) =>
        seen.Contains("trust this folder", StringComparison.OrdinalIgnoreCase) || (seen.Contains("Trust parent folder", StringComparison.Ordinal) && seen.Contains("Do not trust", StringComparison.Ordinal));

    static string? WaitAgentUp(Win window, string ready, int seconds)
    {
        string seen = "";
        bool trusted = false;
        return WaitFor(() =>
        {
            seen = TerminalText(window.Handle);
            if (!trusted && AsksToTrust(seen))
                trusted = (seen.Contains("No, exit", StringComparison.Ordinal) ? PressKeys(window, 0x28, 0x0D) : TypeInto(window, "", 0, enter: true)) == null;   // claude defaults to "No, exit": Down, Enter is "Yes, I trust this folder"; pi and codex default to Trust: Enter
            return seen.Contains(ready, StringComparison.OrdinalIgnoreCase) && !AsksToTrust(seen);
        }, seconds) ? null : $"'{ready}' did not show within {seconds} s; the terminal showed: {Tail(seen)}";
    }

    /// <summary>The Launcher Web's page window, once a step picked the target "pane": its terminal text is the pane's, read by PaneText.</summary>
    static IntPtr PaneWindow;

    /// <summary>
    /// The screen of the Launcher Web's terminal pane, read from its pseudo console (Windows): the harness in the pane runs in a console the tool created (a headless conhost), and a
    /// process attached to that console reads its screen buffer as the desktop reader reads a terminal window's text. Nothing is typed and nothing is resized: the page's terminal
    /// cannot be read from outside (its rows are hidden from accessibility, its window has no DevTools port), and joining it as a second viewer resizes the user's pane.
    /// The console is that of the tool's child that runs the harness (its shell): not a browser, the conhost or the cost watcher. An error is returned as its text.
    /// </summary>
    static string PaneText()
    {
        if (!OperatingSystem.IsWindows()) return "(the pane is read on Windows only)";
        var parents = ProcessParents();
        var tools = Process.GetProcesses().Where(p => p.ProcessName.StartsWith("runArshuLauncherWeb", StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToHashSet();
        if (tools.Count == 0) return "(no runArshuLauncherWeb process)";
        lock (ConsoleGate)
        {
            string problem = "(no child of runArshuLauncherWeb has a console of its own)";
            bool blank = false;   // another child's console may read as an empty screen (the AST build's cost reader): the pane is the one that holds text
            foreach (var (pid, parent) in parents)
            {
                if (!tools.Contains(parent)) continue;
                // the tool's other children: its browsers, the headless conhost that hosts the pane, and the cost watcher, whose hidden console of its own reads as an empty screen
                string name;
                try { name = Process.GetProcessById(pid).ProcessName; } catch (ArgumentException) { continue; }
                if (name is "chrome" or "msedge" or "brave" or "chromium" or "conhost" or "OpenConsole" or "dotnet") continue;
                string? text = ConsoleScreen(pid, tools, out string why);
                if (text is { Length: > 0 }) return text;
                blank |= text != null;
                if (why.Length > 0) problem = why;
            }
            return blank ? "" : problem;
        }
    }

    static readonly object ConsoleGate = new();

    /// <summary>The visible screen of a process's console; null (why: "" for the tool's own console, else the reason) when it is not the pane's.</summary>
    static string? ConsoleScreen(int pid, HashSet<int> tools, out string why)
    {
        why = "";
        bool redirected = Console.IsOutputRedirected;
        FreeConsole();
        try
        {
            if (!AttachConsole((uint)pid)) return null;   // a process without a console (the page's window, the headless conhost itself)
            var list = new uint[64];
            uint count = GetConsoleProcessList(list, (uint)list.Length);
            if (list.Take((int)Math.Min(count, (uint)list.Length)).Any(p => tools.Contains((int)p))) return null;   // the tool's own console: the browser and the cost watcher
            IntPtr output = CreateFileW("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (output == new IntPtr(-1)) { why = $"(the pane's console could not be opened: {Marshal.GetLastWin32Error()})"; return null; }
            try
            {
                if (!GetConsoleScreenBufferInfo(output, out var info)) { why = $"(the pane's console gave no size: {Marshal.GetLastWin32Error()})"; return null; }
                int width = info.Size.X;
                var line = new char[width];
                var text = new StringBuilder();
                for (int y = info.Window.Top; y <= info.Window.Bottom; y++)
                {
                    ReadConsoleOutputCharacterW(output, line, (uint)width, new ConsoleCoord { X = 0, Y = (short)y }, out uint got);
                    text.Append(new string(line, 0, (int)got).TrimEnd()).Append('\n');
                }
                return text.ToString().TrimEnd();
            }
            finally { CloseHandle(output); }
        }
        finally
        {
            FreeConsole();
            AttachConsole(0xFFFFFFFF);   // back to the runner's own console (its parent's)
            if (!redirected) Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });   // the old handle went with the console it was taken from
        }
    }

    /// <summary>Every process with its parent (Windows: one Toolhelp snapshot).</summary>
    static List<(int Pid, int Parent)> ProcessParents()
    {
        var list = new List<(int, int)>();
        IntPtr snap = CreateToolhelp32Snapshot(0x2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var entry = new ToolhelpProcess { Size = (uint)Marshal.SizeOf<ToolhelpProcess>(), ExeFile = "" };
            for (bool ok = Process32FirstW(snap, ref entry); ok; ok = Process32NextW(snap, ref entry)) list.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
        }
        finally { CloseHandle(snap); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ToolhelpProcess
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
    struct ConsoleCoord { public short X, Y; }
    struct ConsoleRect { public short Left, Top, Right, Bottom; }
    struct ConsoleBufferInfo { public ConsoleCoord Size, Cursor; public ushort Attributes; public ConsoleRect Window; public ConsoleCoord MaxSize; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref ToolhelpProcess entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref ToolhelpProcess entry);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint GetConsoleProcessList([Out] uint[] list, uint count);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetConsoleScreenBufferInfo(IntPtr output, out ConsoleBufferInfo info);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ReadConsoleOutputCharacterW(IntPtr output, [Out] char[] buffer, uint length, ConsoleCoord at, out uint read);

    static string TerminalText(IntPtr window)
    {
        if (window != IntPtr.Zero && window == PaneWindow) return PaneText();
        if (OperatingSystem.IsLinux()) return LinuxDesk.TerminalText((long)window);
        if (OperatingSystem.IsMacOS()) return MacDesk.TerminalText((long)window);
        var readWatch = Stopwatch.StartNew();
        try { return TerminalTextRead(window); }
        finally { if (readWatch.ElapsedMilliseconds > 1000) Console.WriteLine($"   terminal text: a read of window {window.ToInt64()} took {readWatch.Elapsed.TotalSeconds:0.0} s"); }
    }

    /// <summary>The text of a window's text patterns, read in this process through UI Automation's COM interface. A PowerShell reader did this before: its start took 6 to 10 s
    /// (measured 2026-12-08 on devpc), which the first step that read a terminal waited for. An error is returned as its message, as the reader's error text was.</summary>
    static string TerminalTextRead(IntPtr window)
    {
        if (window == IntPtr.Zero) return "(no window)";
        var read = Task.Run(() =>
        {
            try
            {
                var automation = (IUIAutomation)new CUIAutomation();
                var root = automation.ElementFromHandle(window);
                // only the elements that have a text pattern are fetched (UIA_IsTextPatternAvailablePropertyId 30040), the whole tree below the window (TreeScope_Descendants 4)
                var found = root.FindAll(4, automation.CreatePropertyCondition(30040, true));
                var text = new StringBuilder();
                for (int n = 0; n < found.Length; n++)
                    if (found.GetElement(n).GetCurrentPattern(10014) is IUIAutomationTextPattern pattern)   // UIA_TextPatternId
                        text.AppendLine(pattern.DocumentRange.GetText(-1));
                return text.ToString();
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) { return e.Message; }
        });
        return read.Wait(30000) ? read.Result : "(the terminal text was not read in 30 s)";
    }

    // UI Automation's COM interfaces, as far as the read needs them. A method the read does not call is a numbered slot: the order is the interface's own (UIAutomationClient.h).
    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    class CUIAutomation { }

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void S0(); void S1(); void S2();
        IUIAutomationElement ElementFromHandle(IntPtr window);
        void S4(); void S5(); void S6(); void S7(); void S8(); void S9(); void S10(); void S11(); void S12(); void S13(); void S14(); void S15(); void S16(); void S17(); void S18(); void S19();
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)]
        object CreatePropertyCondition(int property, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Struct)] object value);
    }

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void S0(); void S1(); void S2();
        IUIAutomationElementArray FindAll(int scope, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] object condition);
        void S4(); void S5(); void S6(); void S7(); void S8(); void S9(); void S10(); void S11(); void S12();
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)]
        object? GetCurrentPattern(int pattern);
    }

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElementArray
    {
        int Length { get; }
        IUIAutomationElement GetElement(int index);
    }

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationTextPattern
    {
        void S0(); void S1(); void S2(); void S3();
        IUIAutomationTextRange DocumentRange { get; }
    }

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationTextRange
    {
        void S0(); void S1(); void S2(); void S3(); void S4(); void S5(); void S6(); void S7(); void S8();
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.BStr)]
        string GetText(int maxLength);
    }

    /// <summary>The harness's first message names the skill with its harness's prefix (claude /, codex $); pi shows the skill it took as '[skill] name': that, as a word of its own, is on the terminal's
    /// screen once the harness has started and taken the skill. The tool's own log lines name the skill in brackets or paths, which this does not match.</summary>
    static bool SkillShown(string text, string skill) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, @"([/$:]|\[skill\] )" + System.Text.RegularExpressions.Regex.Escape(skill) + @"(?![-\w])");

    /// <summary>Keeps the terminal text a check judged (CI/Analysis/runToolsLocal/terminal-text/), and says where it is.</summary>
    static string Dump(Ctx ctx, ToolInfo tool, string text)
    {
        string folder = Path.Combine(ctx.Root, "CI", "Analysis", "runToolsLocal", "terminal-text");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, tool.Folder + "-" + ctx.Harness + ".txt");
        File.WriteAllText(file, text);
        return $"[terminal text kept in {file}] ";
    }

    /// <summary>Copies a folder with its files and subfolders (a deploy copy, like Populate: new files, stamped now).</summary>
    static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            string target = Path.Combine(to, Path.GetFileName(file));
            File.Copy(file, target, true);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
        }
        foreach (var folder in Directory.GetDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    /// <summary>The arshu-browser skill's cost bar command, run from the deploy folder as the tool runs it (node needs Playwright: ~/.arshu-browser).</summary>
    static (int Code, string Output) CostBar(Ctx ctx, params string[] args) =>
        Run(Start("node", ctx.Deploy, new[] { Path.Combine("skills", "arshu-browser", "browser.mjs"), "costbar" }.Concat(args).ToArray()), 60);

    static void StopPanel(Ctx ctx)
    {
        if (PanelBinary == null && !File.Exists(Path.Combine(ctx.Deploy, "ArshuPanelAST.cs"))) return;
        if (PanelBinary != null && !File.Exists(PanelBinary)) return;
        Panel(ctx, 120, "--stop");
    }

    /// <summary>The cost bar's right padding in px as the page has it now (14 plus what the panel told the daemon), or -1 when the page has no readable bar.</summary>
    static int CostBarPadding(Ctx ctx)
    {
        var (code, output) = Run(Start("node", ctx.Deploy, Path.Combine("skills", "arshu-browser", "browser.mjs"), "eval",
            "(() => { const bar = document.getElementById('jc-costbar'); return bar && bar.__bar ? bar.__bar.style.paddingRight : 'none'; })()"), 30);
        var m = System.Text.RegularExpressions.Regex.Match(output, @"(\d+)px");
        return code == 0 && m.Success ? int.Parse(m.Groups[1].Value) : -1;
    }

    /// <summary>Copies a clone of a published tool as a user has it: everything but its history, its own session folder and its web pages.</summary>
    static void CopyClone(string from, string to)
    {
        foreach (var entry in Directory.GetFileSystemEntries(from))
        {
            string name = Path.GetFileName(entry);
            if (name is ".git" or ".arshu" or "Verification" or "ArshuCaptures" or "docs") continue;
            string target = Path.Combine(to, name);
            if (Directory.Exists(entry))
            {
                if (name == "dist")   // six panel builds, 57 MB: only this machine's runs
                {
                    Directory.CreateDirectory(target);
                    foreach (var f in Directory.GetFiles(entry, "*win-" + (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64") + ".exe")) File.Copy(f, Path.Combine(target, Path.GetFileName(f)), true);
                }
                else CopyFolder(entry, target);
            }
            else { File.Copy(entry, target, true); File.SetLastWriteTimeUtc(target, DateTime.UtcNow); }
        }
    }

    static string PanelLog(Ctx ctx) => ReadShared(Path.Combine(ctx.Deploy, ".arshu", "panel", "panel.log"));

    /// <summary>A file another process is writing (File.ReadAllText refuses it); empty while it is not there yet.</summary>
    static string ReadShared(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    const int DrawnSeconds = 10;

    /// <summary>Asks the probe until it has no complaint, for the seconds given: null then, else its last complaint.</summary>
    static string? Settled(Func<string?> probe, int seconds)
    {
        string? complaint = null;
        return WaitFor(() => (complaint = probe()) is null, seconds) ? null : complaint;
    }

    static bool WaitFor(Func<bool> condition, int seconds)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; Thread.Sleep(250))
            if (condition()) return true;
        return condition();
    }

    /// <summary>
    /// The DevTools port of the tool under test. The tools take the port ARSHU_CDP_PORT names (none, or a value that is no port, ends an AST tool with an error). A run
    /// started from inside an Arshu session finds 9222 held by that session; it must not close it, so it gives its tool a free port from 9322 on and says so. The variable is
    /// set in this process (with 9222 free it names 9222: the AST tools refuse to start without a named port), so every terminal, harness and tool the case starts inherits it.
    /// </summary>
    static int CdpPort = 9222;

    /// <summary>The environment of a terminal opened with wt.exe: "wt -w new" hands the command to the Terminal already running and does not forward this process's variables,
    /// so the port goes into the command itself. CdpSet prefixes a cmd command line, CdpSetKeep turns a plain "cmd" into one that sets it and stays open. Both are empty only before the port is chosen.</summary>
    static string CdpSet => string.Concat(TerminalVariables().Select(v => $"set \"{v.Name}={v.Value}\"&& "));
    static string CdpSetKeep => TerminalVariables().ToList() is { Count: > 0 } set ? " /k " + string.Join("&& ", set.Select(v => $"set {v.Name}={v.Value}")) : "";

    /// <summary>The cost bar of a session under test reads the cost every this many seconds (arshu-browser's default is 60), so a scenario that reads the bar does not wait a minute.</summary>
    const string CostRefreshVariable = "ARSHU_COST_REFRESH_SECONDS", CostRefreshSeconds = "10";

    /// <summary>The launchers' skill catalog (off, an https address or a 127.0.0.1 one); a run sets it to off unless the caller named one.</summary>
    const string SkillsCatalogVariable = "ARSHU_SKILLS_CATALOG";

    /// <summary>The runner's variables a terminal it opens must be told, those that are set.</summary>
    static IEnumerable<(string Name, string Value)> TerminalVariables() =>
        new[] { "ARSHU_CDP_PORT", CostRefreshVariable, SkillsCatalogVariable }.Select(n => (Name: n, Value: Environment.GetEnvironmentVariable(n) ?? "")).Where(v => v.Value.Length > 0);

    static string? ChooseCdpPort()
    {
        string? given = Environment.GetEnvironmentVariable("ARSHU_CDP_PORT");
        if (!string.IsNullOrEmpty(given))
        {
            if (!int.TryParse(given, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int fixedPort) || fixedPort < 1024 || fixedPort > 65535)
                return $"ARSHU_CDP_PORT '{given}' is not a port: a whole number from 1024 to 65535.";
            CdpPort = fixedPort;
            Console.WriteLine($"   DevTools port {CdpPort} (ARSHU_CDP_PORT)");
            return null;
        }
        if (!PortAnswers(9222)) { CdpPort = 9222; Environment.SetEnvironmentVariable("ARSHU_CDP_PORT", "9222"); return null; }
        for (int candidate = 9322; candidate < 9400; candidate++)
        {
            if (PortAnswers(candidate)) continue;
            CdpPort = candidate;
            Environment.SetEnvironmentVariable("ARSHU_CDP_PORT", candidate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Console.WriteLine($"   127.0.0.1:9222 is held by another session: the tool under test gets DevTools port {CdpPort} (ARSHU_CDP_PORT)");
            return null;
        }
        return "127.0.0.1:9222 is held by another session and no port from 9322 to 9399 is free.";
    }

    static bool PortAnswers(int port)
    {
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync(IPAddress.Loopback, port).Wait(500) && client.Connected;
        }
        catch (AggregateException) { return false; }
    }

    static List<string> RestartRows(string dryRun) =>
        dryRun.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("menu: ")).SelectMany(l => l[6..].Split(" | ").Select(r => r.Trim())).Where(r => r.StartsWith("Restart ")).ToList();

    // ---- the session of the deploy folder: the endpoint the panel and the harness use ----------------------------------

    static string SessionFile(Ctx ctx) => Path.Combine(ctx.Deploy, ".arshu", ctx.Folder, "session.json");

    /// <summary>The web page's token of the session: web.token beside session.json when the tool kept it (AST --keep-token), else the token= of the address in open.html (the desktop window's start page) beside it.</summary>
    static string PageToken(Ctx ctx)
    {
        string dir = Path.GetDirectoryName(SessionFile(ctx))!;
        string tokenFile = Path.Combine(dir, "web.token");
        if (File.Exists(tokenFile)) return File.ReadAllText(tokenFile).Trim();
        string openFile = Path.Combine(dir, "open.html");
        if (!File.Exists(openFile)) throw new InvalidOperationException($"no page token: neither web.token nor open.html in {dir}");
        var match = System.Text.RegularExpressions.Regex.Match(ReadShared(openFile), "token=([0-9a-f]{32})");
        return match.Success ? match.Groups[1].Value : throw new InvalidOperationException($"no token= in {openFile}");
    }

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    /// <summary>One endpoint call with the session's token; the answer's JSON, or null with why.</summary>
    static JsonDocument? Call(Ctx ctx, HttpMethod method, string path, out string error)
    {
        error = "";
        try
        {
            using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
            using var request = new HttpRequestMessage(method, new Uri(new Uri(session.RootElement.GetProperty("capture").GetString()!), path));
            request.Headers.Add("X-Arshu-Capture-Token", session.RootElement.GetProperty("captureToken").GetString()!);
            if (method == HttpMethod.Post) request.Content = new StringContent("");
            using var response = Http.Send(request);
            using var stream = response.Content.ReadAsStream();
            return JsonDocument.Parse(stream);
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            error = e.Message;
            return null;
        }
    }

    /// <summary>An action that must succeed: its message, or the reason it did not.</summary>
    static string? Post(Ctx ctx, string path, out string message)
    {
        message = "";
        using var doc = Call(ctx, HttpMethod.Post, path, out string error);
        if (doc == null) return $"{path}: {error}";
        bool ok = doc.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        return ok ? null : $"{path} refused: {message}";
    }

    static string? Str(Ctx ctx, string name)
    {
        using var doc = Call(ctx, HttpMethod.Get, "/status", out _);
        return doc != null && doc.RootElement.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
    }

    // ---- the cases ---------------------------------------------------------------------------------------------------

    static bool PanelMenu(Ctx ctx)
    {
        Populate(ctx, PanelSource);
        string DryRun() => Panel(ctx, 240, "--dry-run").Output;
        ctx.Check("no tool in the folder: no Restart rows", () =>
        {
            var rows = RestartRows(DryRun());
            return rows.Count == 0 ? null : $"rows: {string.Join(", ", rows)}";
        }, "none");
        Populate(ctx, LauncherAstTool.Source);
        ctx.Check("runArshuLauncherAST.cs added: one row", () =>
        {
            var rows = RestartRows(DryRun());
            return rows.SequenceEqual(new[] { "Restart Launcher AST" }) ? null : $"rows: {string.Join(", ", rows)}";
        }, "Restart Launcher AST");
        Populate(ctx, "csharp/ArshuCost/ArshuCostAST.cs");
        ctx.Check("ArshuCostAST.cs added: still one row (not a session)", () =>
        {
            var rows = RestartRows(DryRun());
            return rows.Count == 1 ? null : $"rows: {string.Join(", ", rows)}";
        }, "one row");
        File.Delete(Path.Combine(ctx.Deploy, "runArshuLauncherAST.cs"));
        ctx.Check("tool file removed: the row is gone", () =>
        {
            var rows = RestartRows(DryRun());
            return rows.Count == 0 ? null : $"rows: {string.Join(", ", rows)}";
        }, "none");
        return true;
    }

    static bool PanelLifecycle(Ctx ctx)
    {
        Populate(ctx, PanelSource);
        string log = Path.Combine(ctx.Deploy, ".arshu", "panel", "panel.log");
        if (!ctx.Check("start: returns the terminal, says it runs in the background", () =>
            {
                var (code, output) = Panel(ctx, 240);
                return code == 0 && output.Contains("running in the background") ? null : $"exit {code}: {output.Trim()}";
            })) return true;
        ctx.Check("the panel opened its window (log)", () => WaitFor(() => PanelLog(ctx).Contains("panel in the"), 10) ? null : $"log: {PanelLog(ctx).Trim()}");
        ctx.Check("a second start says a panel already runs", () =>
        {
            var (code, output) = Panel(ctx, 120);
            return code == 0 && output.Contains("already runs") ? null : $"exit {code}: {output.Trim()}";
        });
        ctx.Check("--stop ends it", () =>
        {
            var (code, output) = Panel(ctx, 120, "--stop");
            return code == 0 && output.Contains("stopped the panel") ? null : $"exit {code}: {output.Trim()}";
        });
        ctx.Check("after --stop a new panel starts", () =>
        {
            var (code, output) = Panel(ctx, 240);
            return code == 0 && output.Contains("running in the background") ? null : $"exit {code}: {output.Trim()}";
        });
        return true;
    }

    /// <summary>The tool's own words (what it printed while starting); the terminal route has none (the harness owns that console).</summary>
    static string ToolOutput(Ctx ctx) => ReadShared(Path.Combine(ctx.Deploy, "session-out.txt"));

    static Process? harnessRoute;

    /// <summary>
    /// One launch route, one list of checks. terminal: a Windows Terminal window running the tool; panel: ArshuPanelAST --restart (the
    /// Restart row), with the arguments of ArshuPanelAST.json; harness: the tool as a harness runs it. The route differs only in
    /// who is the session's harness (a harness route starts none: the calling one is the session's).
    /// </summary>
    static bool SessionRoute(Ctx ctx, string route, ToolInfo? toolInfo = null, bool host = false, string? clone = null)
    {
        var tool = toolInfo ?? LauncherAstTool;
        ctx.Folder = tool.Folder;
        if (!OperatingSystem.IsWindows()) { ctx.NotRunReason = "the routes are written for Windows so far"; return false; }
        if (PortAnswers(CdpPort)) { ctx.NotRunReason = $"127.0.0.1:{CdpPort} is in use (an Arshu session or a browser with --remote-debugging-port); close it and run again"; return false; }
        SnapshotBrowsers();
        SetProcessDPIAware();   // the click on Quit is aimed at the panel's pixels from rows.json
        if (route == "harness" && HarnessEnvironment.Count == 0) { ctx.NotRunReason = "this runner was not started by a harness: it has no markers to give the tool"; return false; }
        if (clone != null)
        {
            if (!Directory.Exists(clone)) { ctx.NotRunReason = $"{clone} is missing (--folder is the ArshuLauncherHost clone)"; return false; }
            string dist = Path.Combine(clone, "dist", "ArshuPanelAST-win-" + (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64") + ".exe");
            if (!File.Exists(dist)) { ctx.NotRunReason = dist + " is missing"; return false; }
            CopyClone(clone, ctx.Deploy);
            PanelBinary = Path.Combine(ctx.Deploy, "dist", Path.GetFileName(dist));
        }
        else
        {
            PanelBinary = null;
            Populate(ctx, PanelSource, tool.Source, "csharp/ArshuCost/ArshuCostAST.cs");
            DeploySkills(ctx);   // the cost bar is injected by skills/arshu-browser/browser.mjs
        }
        Environment.SetEnvironmentVariable("ARSHU_PANEL_ROWS", "1");   // the panel writes rows.json: Quit is clicked where the panel says it is
        CostBar(ctx, "stop");   // the bar's daemon is one per user: an old one (another folder) would answer "already running"
        bool harnessSession = route == "harness";   // the calling harness is the session's: no harness is started
        HashSet<IntPtr> terminalsBefore = new();
        // A web tool's page starts the harness, also inside a harness, so it is always told which one.
        string[] toolArgs = harnessSession && !tool.Web ? Array.Empty<string>() : new[] { "--harness", ctx.Harness };
        string Quoted(IEnumerable<string> a) => string.Join(" ", a.Select(x => "\"" + x + "\""));
        switch (route)
        {
            case "terminal":
            {
                // A Windows Terminal window of its own: the tool runs in its tab (the shell under windowsterminal), starts the harness there and
                // moves that window. No redirect: the harness owns the console.
                terminalsBefore = Windows("CASCADIA_HOSTING_WINDOW_CLASS").Select(w => w.Handle).ToHashSet();
                var start = new ProcessStartInfo("wt.exe") { UseShellExecute = true, WorkingDirectory = ctx.Deploy };
                start.Arguments = $"-w new new-tab -d \"{ctx.Deploy}\" cmd /c \"{CdpSet}{Quoted(new[] { "dotnet", "run", tool.File, "--" }.Concat(toolArgs))} || pause\"";
                Process.Start(start)?.Dispose();
                break;
            }
            case "panel":
            {
                if (tool != LauncherAstTool) { ctx.NotRunReason = "the panel route is written for the Launcher AST"; return false; }
                terminalsBefore = TerminalSnapshot();   // the session's terminal is the one window that is new afterwards
                // The Restart row's arguments come from the panel's settings beside it, as a user would set them.
                File.WriteAllText(Path.Combine(ctx.Deploy, "ArshuPanelAST.json"),
                    "{ \"StartArguments\": { \"Launcher AST\": [" + string.Join(", ", new[] { "--harness", ctx.Harness, "--newterminal" }.Select(x => "\"" + x + "\"")) + "] } }");
                if (!ctx.Check("panel --restart \"Launcher AST\" starts the tool", () =>
                    {
                        var (code, output) = Panel(ctx, 240, "--restart", "Launcher AST");
                        return code == 0 && output.Contains("started Launcher AST") ? null : $"exit {code}: {output.Trim()}";
                    })) return true;
                break;
            }
            default:
            {
                var start = Start("dotnet", ctx.Deploy, new[] { "run", tool.File, "--" }.Concat(toolArgs).ToArray());
                foreach (var (name, value) in HarnessEnvironment) start.Environment[name] = value;
                start.RedirectStandardInput = true;   // a tool run by a harness has no console input
                harnessRoute = Process.Start(start);
                string log = Path.Combine(ctx.Deploy, "session-out.txt");
                harnessRoute!.OutputDataReceived += (_, e) => { if (e.Data != null) lock (log) File.AppendAllText(log, e.Data + "\n"); };
                harnessRoute.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) File.AppendAllText(log, e.Data + "\n"); };
                harnessRoute.BeginOutputReadLine();
                harnessRoute.BeginErrorReadLine();
                break;
            }
        }
        try
        {
            if (!ctx.Check("session.json appears (a first run compiles)", () => WaitFor(() => File.Exists(SessionFile(ctx)), 240) ? null : "not written in 240 s" + (route == "terminal" ? "" : "; tool output: " + ToolOutput(ctx).Trim()))) return true;
            // The Launcher has no endpoint: the capture, layout, restart and quit the checks below call are the Host's, started on the session the Launcher recorded.
            if (!tool.Web && !ctx.Check("runArshuHost attaches to the recorded session and prints its ready line", () => StartHost(ctx, 240, fromSource: true))) return true;
            ctx.Check(tool.Web ? "the page holds the harness (web address in session.json)" : harnessSession ? "the calling harness is the session's (skipHarness)" : "the session starts its own harness (skipHarness false)", () =>
            {
                using var session = JsonDocument.Parse(ReadShared(SessionFile(ctx)));
                if (tool.Web) return session.RootElement.TryGetProperty("web", out _) ? null : "no web address in session.json";   // the web tool keeps its harness in the page
                bool skip = session.RootElement.GetProperty("skipHarness").GetBoolean();
                return skip == harnessSession ? null : $"skipHarness is {skip}";
            });
            // A harness's own terminal is the session's terminal, and the tool moves it only when it is a window it can reach (a Windows
            // Terminal tab or a classic console). Where it says it cannot (it opens the browser alone), there is no layout to measure.
            bool movable = !(harnessSession && ToolOutput(ctx).Contains("the browser alone"));
            if (!movable)
                ctx.Check("layout: the calling harness's window is not one the tool can move here", () => null,
                    "UNMEASURED: " + (ToolOutput(ctx).Split((char)10).FirstOrDefault(l => l.Contains("the browser alone"))?.Trim() ?? ""));
            ctx.Check("the DevTools port answers", () => WaitFor(() => PortAnswers(CdpPort), 30) ? null : $"{CdpPort} does not answer");
            // The session ends only after the harness has loaded the skill and the browser is up and drawn (the checks below). It is looked for first: a harness that prints a lot pushes its start prompt off the screen.
            if (route == "terminal" && !tool.Web)
                ctx.Check($"the harness loaded the default skill: its start prompt for {tool.Folder} is on the terminal's screen", () =>
                {
                    Win? shell = null;
                    if (!WaitFor(() => (shell = Windows("CASCADIA_HOSTING_WINDOW_CLASS").FirstOrDefault(w => !terminalsBefore.Contains(w.Handle))) != null, 30)) return "no new terminal window";
                    string text = "";
                    return WaitFor(() => SkillShown(text = TerminalText(shell!.Handle), tool.Folder), 90) ? null
                        : $"{Dump(ctx, tool, text)}no '{tool.Folder}' start prompt on the terminal in 90 s; its last lines: {string.Join(" | ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(6))}";
                });
            else if (route == "terminal")
                ctx.Check("the harness loaded the default skill (the page holds the harness)", () => null, "UNMEASURED: the web tool's harness runs inside the page, not in a terminal window whose text can be read");
            ctx.Check("the browser stays open and shows its page (5 s)", () => WaitFor(() => Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 30) ? BrowserStays(5) : "no Arshu browser window in 30 s");
            ctx.Check("the cost bar is in the browser's page", () =>
            {
                // The first cost read runs dotnet (up to 40 s), so the bar may take that long; it is measured, not skipped.
                if (!File.Exists(Path.Combine(ctx.Deploy, "skills", "arshu-browser", "browser.mjs"))) return "skills/arshu-browser/browser.mjs is not in the deploy folder: the cost bar cannot start";
                string last = "";
                bool seen = WaitFor(() =>
                {
                    var (code, output) = Run(Start("node", ctx.Deploy, Path.Combine("skills", "arshu-browser", "browser.mjs"), "eval", "(() => { const bar = document.getElementById('jc-costbar'); return bar && bar.__bar ? bar.__bar.style.paddingRight + '|' + bar.__n.textContent + '|' + bar.__c.textContent : 'none'; })()"), 30);
                    last = output.Trim();
                    return code == 0 && last.Contains("px") && last.Contains("AI cost:") && !last.Contains("unavailable");
                }, 60);
                if (!seen) return $"no readable jc-costbar in the page after 60 s (it needs the padding, 'AI cost:' and no 'unavailable'; last: {last}); tool output: {ToolOutput(ctx).Trim()}";
                // No panel runs yet (the tools start none): the text keeps only its own 14 px; the panel's offset is checked once the case has started the panel.
                // The bar's text is "AI cost:Session$x.xx|Group <name>$y.yy": the figures are there, not just the element.
                return System.Text.RegularExpressions.Regex.IsMatch(last, @"AI cost:\s*Session\s*\$\d+\.\d\d") ? null : $"the bar has no session figure: '{last}'";
            });
            ctx.Check("the browser's page is drawn (not blank)", () =>
                Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser) is { } browserWindow ? Rendered(ctx, browserWindow, 130, "the browser") : "no Arshu browser window");
            bool ownPanel = route != "panel";   // the panel route is started by a panel: it already runs
            if (ownPanel)
            {
                ctx.Check("the session starts no panel (no Arshu panel window, no panel.pid, 8 s after the browser was up)", () =>
                    WaitFor(() => WindowsTitled("Arshu panel").Count > 0 || File.Exists(Path.Combine(ctx.Deploy, ".arshu", "panel", "panel.pid")), 8) ? "a panel appeared without anyone starting it" : null);
                ctx.Check("no panel yet: the cost bar text keeps only its own 14 px on the right", () =>
                    CostBarPadding(ctx) is var px && px == 14 ? null : $"the bar's right padding is {px} px, not 14");
                ctx.Check("the panel is started as a user starts it (the panel program, beside the running session)", () =>
                {
                    var (code, output) = Panel(ctx, 240);
                    return code == 0 && output.Contains("running in the background") ? null : $"exit {code}: {output.Trim()}";
                });
                ctx.Check("the panel opened its window (log), once", () =>
                {
                    if (!WaitFor(() => PanelLog(ctx).Contains("panel in the"), 20)) return $"log: {PanelLog(ctx).Trim()}";
                    return PanelLog(ctx).Split("panel in the").Length == 2 ? null : "the panel opened more than once";
                });
            }
            ctx.Check("the panel's window is up, topmost, capture-excluded, in the corner (Arshu panel; not in screenshots by design)", PanelWindowSeen);
            ctx.Check("the panel told the cost bar its offset: the text keeps clear of the panel's corner (right padding >= 50 px)", () =>
            {
                int px = 0;
                return WaitFor(() => (px = CostBarPadding(ctx)) >= 50, 30) ? null : $"the bar's right padding is {px} px 30 s after the panel opened: the text runs under the panel";
            }, detail: () => $"right padding {CostBarPadding(ctx)} px");
            ctx.Check("screenshot of the desktop with the browser", () => Shot(ctx, tool.Label.Replace(' ', '-') + "-" + route + "-browser"));
            ctx.Check("GET /status offers capture and layout", () =>
            {
                using var doc = Call(ctx, HttpMethod.Get, "/status", out string error);
                if (doc == null) return error;
                var r = doc.RootElement;
                bool shot = r.TryGetProperty("screenshot", out var s) && s.ValueKind == JsonValueKind.True;
                bool layout = r.TryGetProperty("position", out var p) && p.ValueKind == JsonValueKind.String;
                bool command = r.TryGetProperty("commandLine", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0;
                return shot && (layout || !movable) && command && !(layout && !movable) ? null : $"screenshot {shot}, position {layout}, commandLine {command}; tool output: {ToolOutput(ctx).Trim()}";
            }, "screenshot, commandLine" + (movable ? ", position" : " (no position: nothing to arrange)"));
            ctx.Check("POST /screenshot writes a file", () =>
            {
                string? folder = Str(ctx, "folder");
                if (folder == null) return "no capture folder in /status";
                int before = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.png").Length : 0;
                // A web tool's default is a Session capture, which waits for a person to share the page's tab: the test asks for the browser's own.
                if (Post(ctx, tool.Web ? "/screenshot?target=browser" : "/screenshot", out _) is string refused) return refused;
                int after = Directory.GetFiles(folder, "*.png").Length;
                return after == before + 1 ? null : $"png files {before} -> {after}";
            });
            string first = Str(ctx, "position") ?? "";
            string other = first == "top:bottom" ? "left:right" : "top:bottom";
            if (movable) ctx.Check($"POST /layout?to={other} moves the windows", () =>
            {
                if (Post(ctx, "/layout?to=" + Uri.EscapeDataString(other), out _) is string refused) return refused;
                string now = Str(ctx, "position") ?? "";
                return now == other ? null : $"position {first} -> {now}";
            });
            if (movable) ctx.Check($"POST /layout?to={first} restores them", () =>
            {
                if (Post(ctx, "/layout?to=" + Uri.EscapeDataString(first), out _) is string refused) return refused;
                return Str(ctx, "position") == first ? null : "position not restored";
            });
            ctx.Check("POST /layout with a wrong position is refused", () =>
            {
                using var doc = Call(ctx, HttpMethod.Post, "/layout?to=sideways", out _);
                return doc != null && doc.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False ? null : "accepted";
            }, movable ? "" : "refused: nothing to arrange");
            if (host && movable && route != "harness") HostChecks(ctx, tool, route, terminalsBefore, first, other);
            // Quit, clicked where the panel says its row is: the panel ends and nothing else does; the cost bar text returns to the edge.
            ctx.Check("click Quit: only the panel ends (panel window gone, panel process gone)", () =>
            {
                if (ClickRow(ctx, "Quit") is string refused) return refused;
                if (!WaitFor(() => WindowsTitled("Arshu panel").Count == 0, 20)) return "the Arshu panel window is still there 20 s after the click on Quit";
                string pidFile = Path.Combine(ctx.Deploy, ".arshu", "panel", "panel.pid");   // only --stop deletes it; Quit leaves it, and the process is what ends
                return !int.TryParse(ReadShared(pidFile).Trim(), out int panelPid) ? "panel.pid holds no pid"
                    : WaitFor(() => !ProcessAlive(panelPid), 20) ? null : $"the panel process {panelPid} still runs 20 s after Quit";
            });
            ctx.Check("after Quit the session goes on: session.json, the DevTools port and the browser window", () =>
                !File.Exists(SessionFile(ctx)) ? "session.json is gone"
                : !PortAnswers(CdpPort) ? $"{CdpPort} does not answer"
                : Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser) ? null : "the Arshu browser window is gone");
            ctx.Check("after Quit the cost bar text returns to the edge (right padding 14 px: the panel told the bar right=0)", () =>
            {
                int px = 0;
                return WaitFor(() => (px = CostBarPadding(ctx)) == 14, 20) ? null : $"the bar's right padding is {px} px 20 s after Quit";
            });
        }
        finally
        {
            string quitSaid = "";
            ctx.Check("POST /quit ends the session", () =>
            {
                if (!File.Exists(SessionFile(ctx))) return null;   // it already ended: the checks above say why
                if (Post(ctx, "/quit", out quitSaid) is string refused) return refused;
                return WaitFor(() => !PortAnswers(CdpPort), 60) ? null : "the DevTools port still answers 60 s after /quit";
            }, detail: () => "reply: " + quitSaid);
            if (host && route == "panel")
                ctx.Check("the terminal window the session opened is closed by /quit (SessionHost closeSession)", () =>
                    WaitFor(() => !Windows("CASCADIA_HOSTING_WINDOW_CLASS").Any(w => !terminalsBefore.Contains(w.Handle)), 30) ? null
                    : "a terminal window that this session opened is still open 30 s after /quit: " + string.Join("; ", Windows("CASCADIA_HOSTING_WINDOW_CLASS").Where(w => !terminalsBefore.Contains(w.Handle)).Select(w => $"{w.Title} {w.Left},{w.Top},{w.Right},{w.Bottom}")));
            ctx.Check("session.json is removed once the session ends", () =>
                WaitFor(() => !File.Exists(SessionFile(ctx)), 30) ? null : "session.json is still there 30 s after /quit");
            ctx.Check("the browser window is closed once the session ends", () =>
                WaitFor(() => !Windows("Chrome_WidgetWin_1").Any(IsArshuBrowser), 20) ? null : "an Arshu browser window is still open 20 s after /quit");
            if (harnessRoute is { HasExited: false }) { harnessRoute.WaitForExit(15000); if (!harnessRoute.HasExited) harnessRoute.Kill(true); }
            harnessRoute = null;
            StopHost();   // the Host ends itself on /quit; a run that failed before that has it killed here
            CostBar(ctx, "stop");   // it holds the deploy folder (its working folder) and the browser's DevTools port
        }
        return true;
    }

    /// <summary>
    /// A position as the host states it ("top:bottom": the terminal above the browser, "left:right": the terminal left of it) against the two windows' rectangles
    /// (left, top, right, bottom): null when the windows are arranged so, else what is wrong. Windows adds an invisible frame, so `slack` pixels are allowed on every edge.
    /// </summary>
    internal static string? ArrangedProblem(string position, (int Left, int Top, int Right, int Bottom) terminal, (int Left, int Top, int Right, int Bottom) browser, int slack)
    {
        bool Near(int a, int b) => Math.Abs(a - b) <= slack;
        string at = $"terminal {terminal.Left},{terminal.Top},{terminal.Right},{terminal.Bottom}; browser {browser.Left},{browser.Top},{browser.Right},{browser.Bottom}";
        switch (position)
        {
            case "top:bottom":
                return terminal.Bottom <= browser.Top + slack && terminal.Top < browser.Top && Near(terminal.Left, browser.Left) && Near(terminal.Right, browser.Right) ? null : $"not top:bottom ({at})";
            case "bottom:top":
                return browser.Bottom <= terminal.Top + slack && browser.Top < terminal.Top && Near(terminal.Left, browser.Left) && Near(terminal.Right, browser.Right) ? null : $"not bottom:top ({at})";
            case "left:right":
                return terminal.Right <= browser.Left + slack && terminal.Left < browser.Left && Near(terminal.Top, browser.Top) && Near(terminal.Bottom, browser.Bottom) ? null : $"not left:right ({at})";
            case "right:left":
                return browser.Right <= terminal.Left + slack && browser.Left < terminal.Left && Near(terminal.Top, browser.Top) && Near(terminal.Bottom, browser.Bottom) ? null : $"not right:left ({at})";
            default: return $"position '{position}' is not one of top:bottom, bottom:top, left:right, right:left";
        }
    }

    /// <summary>
    /// The Session host's own steps beyond the endpoints' replies, measured on the windows: the layout moves the terminal and the browser to where the position says
    /// (their rectangles), a Restart (POST /restart) opens a new browser (and, from the panel, a new terminal) in the layout the session was moved to, closes the
    /// old ones and says what it restarted, and the layout still moves the new windows after it. The close at /quit is checked by the caller.
    /// </summary>
    static void HostChecks(Ctx ctx, ToolInfo tool, string route, HashSet<IntPtr> terminalsBefore, string first, string other)
    {
        const int Slack = 24;   // the invisible frame Windows adds around a window
        Win? SessionTerminal() => Windows("CASCADIA_HOSTING_WINDOW_CLASS").FirstOrDefault(w => !terminalsBefore.Contains(w.Handle));
        Win? SessionBrowser() => Windows("Chrome_WidgetWin_1").FirstOrDefault(IsArshuBrowser);
        string seen = "";
        bool Arranged(string position)
        {
            if (SessionTerminal() is not { } t || SessionBrowser() is not { } b) { seen = "terminal window found " + (SessionTerminal() != null) + ", browser window found " + (SessionBrowser() != null); return false; }
            seen = ArrangedProblem(position, (t.Left, t.Top, t.Right, t.Bottom), (b.Left, b.Top, b.Right, b.Bottom), Slack) ?? "";
            return seen.Length == 0;
        }
        ctx.Check($"[host] the layout {first} arranges the terminal and the browser as measured on the windows", () =>
            WaitFor(() => Arranged(first), 10) ? null : seen, "terminal and browser rectangles agree with the position");
        string layoutSaid = "";
        ctx.Check($"[host] POST /layout?to={other}: the windows are arranged {other} (measured)", () =>
        {
            if (Post(ctx, "/layout?to=" + Uri.EscapeDataString(other), out layoutSaid) is string refused) return refused;
            return WaitFor(() => Arranged(other), 10) ? null : seen;
        }, detail: () => "reply: " + layoutSaid);
        int oldPid = BrowserOfSession(ctx)?.Pid ?? 0;
        string? oldStarted = SessionStarted(ctx);
        IntPtr oldTerminal = SessionTerminal()?.Handle ?? IntPtr.Zero;
        string restartSaid = "";
        var restartClock = Stopwatch.StartNew();
        bool restarted = ctx.Check("[host] POST /restart: ok, and the reply names what was restarted", () =>
        {
            if (Post(ctx, "/restart", out restartSaid) is string refused) return refused;
            const string want = "restarted the browser";   // the Host restarts the browser only: the terminal stays (the session file records its window)
            return restartSaid.Contains(want) ? null : $"reply '{restartSaid}' lacks '{want}'";
        }, detail: () => $"reply: {restartSaid} ({restartClock.ElapsedMilliseconds} ms)");
        if (!restarted) return;
        ctx.Check("[host] after the restart session.json has a new browserPid, the old browser process is gone and 9222 answers", () =>
        {
            if (!WaitFor(() => BrowserOfSession(ctx) is { } b && b.Pid != oldPid, 60)) return $"browserPid is still {oldPid}";
            if (!WaitFor(() => !ProcessAlive(oldPid), 20)) return $"the old browser (pid {oldPid}) still runs";
            return WaitFor(() => PortAnswers(CdpPort), 60) ? null : $"{CdpPort} does not answer";
        }, detail: () => $"browserPid {oldPid} -> {BrowserOfSession(ctx)?.Pid}");
        ctx.Check("[host] session.json was rewritten for the new session (started changed)", () =>
            SessionStarted(ctx) is string now && now != oldStarted ? null : "session.json is the same text as before the restart");
        ctx.Check($"[host] the restarted windows keep the layout {other} (measured; a restart opens them where the session was moved)", () =>
            WaitFor(() => Arranged(other), 60) ? null : seen, "terminal and browser rectangles agree with the position");
        ctx.Check("[host] the terminal the session runs in is the same window (a Host restart reopens the browser only)", () =>
            SessionTerminal()?.Handle == oldTerminal ? null : $"terminal {oldTerminal} -> {SessionTerminal()?.Handle}");
        ctx.Check("[host] /status after the restart still offers capture and the layout position", () =>
            Str(ctx, "position") == other && Str(ctx, "screenshot") == "True" ? null : $"position {Str(ctx, "position")}, screenshot {Str(ctx, "screenshot")}");
        string backSaid = "";
        ctx.Check($"[host] POST /layout?to={first} after the restart moves the new windows back (measured)", () =>
        {
            if (Post(ctx, "/layout?to=" + Uri.EscapeDataString(first), out backSaid) is string refused) return refused;
            return WaitFor(() => Arranged(first), 15) ? null : seen;
        }, detail: () => "reply: " + backSaid);
    }

}

/// <summary>
/// The Launcher's scenarios verified on THIS machine only (PLAN_Release.md): the trimmed form of runToolsLocal for the ArshuLauncherVerified repository. It runs the published Launcher
/// in place (the repository it sits in), for the groups harness, terminal and cost of the Launcher; no other tool, no AST variant, no staging, no publishing, no remote or parallel lane.
/// The engine is the same file as runToolsLocal's (CI/LocalEngine.cs), so a scenario means the same thing in both. Verification/ (the index, pages, GIFs, screenshots) is written by this runner and is git-ignored.
/// A run in the repository itself plays its scenarios in a copy of it, .verify/work (WorkFolder): the published Launcher keeps one browser profile, session.json and
/// runArshuLauncher.json per folder, so a scenario's clean start in the repository ended the Arshu session the verify page runs in (its browser closed, its defaults reset).
///   dotnet run CI/runVerifyLauncher.cs -- --groups                        the groups and their scenarios
///   dotnet run CI/runVerifyLauncher.cs -- --group harness [--harness claude,codex,pi] [--scenario H1,H2]
///   dotnet run CI/runVerifyLauncher.cs -- --index                         rebuild Verification/ index
/// Exit 1 when a scenario fails; NOT RUN scenarios are listed and do not fail the run.
/// </summary>
partial class RunToolsLocal
{
    static partial string Runner => "runVerifyLauncher";
    static int Main(string[] args)
    {
        string? refused = Refused(args);
        if (refused != null) { Console.Error.WriteLine(refused); return 2; }
        string here = Path.GetDirectoryName((string)AppContext.GetData("EntryPointFilePath")!)!;
        string repo = Path.GetFullPath(Path.Combine(here, ".."));
        if (PlaysScenarios(args) && SameFolder(FolderOf(args) ?? repo, repo))
        {
            string work = Path.Combine(repo, ".verify", "work");
            if (StageWork(repo, work) is { } problem) { Console.Error.WriteLine($"Error: {problem}"); return 1; }
            Console.WriteLine($"   the scenarios run in {work} (a copy of the Launcher, its cost reader and skills), so an Arshu session in {repo} keeps its browser; Verification/ stays in {repo}");
            args = WithFolder(args, work);
            RecordRepo = repo;
        }
        return RunMain(WithDefaults(WithSkillsOfGroups(args, Path.Combine(here, "Scenarios.json"))));
    }

    /// <summary>
    /// The arguments with --skills added for the skills whose groups --group names (hackernews, localai): the verify page offers those groups beside the Launcher's own and sends only --group.
    /// Unchanged when --skills is given, when no group is a skill's, or when the catalog cannot be read. Pure apart from reading the catalog file.
    /// </summary>
    static string[] WithSkillsOfGroups(string[] args, string catalogFile)
    {
        if (args.Contains("--skills") || !File.Exists(catalogFile)) return args;
        try
        {
            var catalog = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(catalogFile))!.AsObject();
            var skills = catalog["skills"]?.AsObject().Select(kv => kv.Key).ToHashSet() ?? new HashSet<string>();
            var wanted = new List<string>();
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--group")
                    foreach (string g in args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (catalog["groups"]?[g]?.GetValue<string>() is { } owner && skills.Contains(owner) && !wanted.Contains(owner)) wanted.Add(owner);
            return wanted.Count == 0 ? args : args.Concat(new[] { "--skills", string.Join(",", wanted) }).ToArray();
        }
        catch (Exception) { return args; }
    }

    /// <summary>True when the arguments run scenarios (not --groups, --list-options, --index or --clean). Pure.</summary>
    static bool PlaysScenarios(string[] args) => !args.Any(a => a is "--groups" or "--list-options" or "--index" or "--clean");

    /// <summary>The value of --folder, or null when none is given. Pure.</summary>
    static string? FolderOf(string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--folder") return args[i + 1];
        return null;
    }

    static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The arguments with --folder set to `folder` (replaced, or added). Pure.</summary>
    static string[] WithFolder(string[] args, string folder)
    {
        var list = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--folder" && i + 1 < args.Length) { i++; continue; }
            list.Add(args[i]);
        }
        list.Add("--folder"); list.Add(folder);
        return list.ToArray();
    }

    /// <summary>The work folder of a run: the repository's published Launcher, its cost reader and its skills/, as a clone holds them (its own .arshu, .claude
    /// and runArshuLauncher.json are the scenarios' and are kept between runs). Null when it is ready, else why not.</summary>
    static string? StageWork(string repo, string work)
    {
        try
        {
            foreach (string file in new[] { "csharp/Tools/ArshuLauncher/runArshuLauncher.cs", "csharp/Tools/ArshuCost/ArshuCostAST.cs" })
            {
                string from = Path.Combine(repo, file), to = Path.Combine(work, file);
                if (!File.Exists(from)) { if (file.Contains("ArshuLauncher")) return $"{from} is not there"; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (!File.Exists(to) || !File.ReadAllBytes(from).AsSpan().SequenceEqual(File.ReadAllBytes(to))) File.Copy(from, to, true);
            }
            string skills = Path.Combine(work, "skills");
            if (Directory.Exists(skills)) Directory.Delete(skills, true);
            foreach (string dir in Directory.GetDirectories(Path.Combine(repo, "skills"), "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(skills, Path.GetRelativePath(Path.Combine(repo, "skills"), dir)));
            foreach (string f in Directory.GetFiles(Path.Combine(repo, "skills"), "*", SearchOption.AllDirectories))
                File.Copy(f, Path.Combine(skills, Path.GetRelativePath(Path.Combine(repo, "skills"), f)), true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return $"the work folder {work} could not be made ready: {e.Message}"; }
    }

    static readonly string[] Allowed = { "--group", "--groups", "--harness", "--scenario", "--retry-failed", "--stop-after", "--slowmo", "--novideo", "--index", "--clean", "--folder", "--deploy", "--events", "--shots", "--list-options" };

    /// <summary>The first argument this runner does not take (null: all are taken). Pure.</summary>
    static string? Refused(string[] args)
    {
        foreach (string a in args)
            if (a.StartsWith("--", StringComparison.Ordinal) && Array.IndexOf(Allowed, a) < 0)
                return $"Error: '{a}' is not an option of runVerifyLauncher (local run of the published Launcher only; --group --groups --harness --scenario --retry-failed --stop-after --slowmo --novideo --index --clean --folder --deploy --events --shots --list-options).";
        return null;
    }

    /// <summary>The arguments the engine gets: the Launcher, the published variant, in place, no staging, the deploy folder inside the repository. Pure.</summary>
    static string[] WithDefaults(string[] args)
    {
        string here = Path.GetDirectoryName((string)AppContext.GetData("EntryPointFilePath")!)!;
        string repo = Path.GetFullPath(Path.Combine(here, ".."));
        var list = new List<string>(args);
        bool has(string o) { foreach (string a in args) if (a == o) return true; return false; }
        if (!has("--folder")) { list.Add("--folder"); list.Add(repo); }
        if (!has("--deploy")) { list.Add("--deploy"); list.Add(Path.Combine(repo, ".verify", "deploy")); }
        list.Add("--tool"); list.Add("launcher");
        list.Add("--variant"); list.Add("published");
        list.Add("--no-stage");
        return list.ToArray();
    }

    static readonly Handler[] handlers =
    {
        new() { Name = "scenarios", Summary = "the Launcher's scenarios (CI/Scenarios.json), typed in real terminals for every agent, the end state measured; --group and --scenario pick them", Run = CatalogScenarios },
    };
    static partial Handler[] Handlers => handlers;
}
