#!/usr/bin/dotnet run
#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishTrimmed=false
#:property PublishAot=false

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Records scripted demos of the tools at human speed and cuts them into GIFs for the repository and its web pages. It records FEATURES
/// only: a script waits for what it needs to continue and nothing more; what each feature must do is asserted by runToolsLocal. One JSON script
/// (CI/Recordings/**.json) names the panes to record, the steps to play and the GIFs to cut; a folder of scripts is one demo in groups,
/// played in name order (01-launch.json before 02-...), so the launch is always recorded first and each feature after it.
///
///   PANES   "screen": one rectangle of the desktop (never the whole desktop: a rectangle is required), recorded with ffmpeg
///           (Windows gdigrab, Linux x11grab). "cdp": one browser tab read through its DevTools port (loopback only), a screenshot per
///           frame, so no window in front of the browser can cover it. A cdp pane may start before its browser exists (a launch is
///           recorded): it waits for the tab, and the picture is blank until the first frame.
///   GUARD   (Windows; a script says "StallGuard": false when its screen has no readable text, e.g. a desktop app's web view) while the steps play, a stall check stops the run when neither the terminal's text nor the browser's text changed for 10 s,
///           and a window that is not the terminal or the browser the launch opens (or one the hide minimised that comes back) pauses the steps
///           until it is closed; the take is then reported TAINTED (exit 1): the picture held that window.
///   STEPS   play on the clock of the recording, at human speed, every action followed by Dwell seconds (default 1.5):
///             wait (Seconds) | mark (Name: the GIFs cut between marks)
///             run (Command, Cwd relative to the script's folder: a shell command, e.g. the launcher)
///             hide (Keep: window title texts or "rect:x,y,width,height"): minimise every other application window (Windows); they are
///               restored when the whole demo ends, also when it fails. The launcher's windows opened later are not touched.
///             keys (Window: a title text or rect:, Keys, KeyDelayMs default 90): bring that window to the front and press the keys
///               one by one like a person. Keys are text plus {Enter} {Tab} {Space} {Up} {Down} {Left} {Right} {Esc} {Backspace},
///               each with an optional repeat, {Down*3}. The window must come to the front or the run stops (never typed elsewhere).
///             The steps that look at the screen, so nothing needs a fixed pause (Windows Terminal text through UI Automation):
///               waittext (Window, Text, Seconds = the longest wait, default 90): until the text is in the window.
///               pick (Window, Text, Select = the key that chooses, default Enter; WaitFor, Expect): in a numbered list of options read
///                 from the screen, move the cursor to the option containing Text (Up or Down as many as needed) and press Select. The
///                 order of the options does not matter.
///               form (Window, Prefer = the options to prefer, Seconds = the longest wait for each question): answers a question form whose
///                 questions are not known in advance (an assistant writes them, and they differ from launch to launch): for each question
///                 on screen it chooses the option containing one of the Prefer texts (ticked with Space and moved on with Tab when the
///                 options are check boxes), else keeps the default; at the review screen it chooses "Submit answers".
///               keys also takes WaitFor (the text that must be on screen first), Expect (it must be there after, or the run stops: the
///                 flow is validated as it plays), Until (wait until one more of it appears than before the keys: a reply is done) and
///                 Optional (skip the step quietly when WaitFor does not appear within Seconds, default 5).
///               waitjs (Pane, Expression, Seconds): until the page's JavaScript is true, for example that an element exists.
///             navigate (Pane, Url) | scroll (Pane, Y, Seconds: moves in small steps, never in one jump)
///           There is no faster mode: a GIF plays at the speed it was recorded. Do not touch keyboard or mouse while keys play.
///   GIFS    each cuts From mark To mark of the joined video (panes side by side, equal height) at its own Width and Fps.
///   OUT     CI/Analysis/&lt;runner&gt;/&lt;name&gt;/ (ignored by git): full.mp4, the GIFs, record.json, RecordReport.md per script.
///           --copy-gifs &lt;dir&gt; copies the GIFs to a folder of the repository that embeds them.
///
/// Usage (from the repository root):
///   dotnet run CI/runToolsRecord.cs -- --scripts-dir CI/Recordings/hackernews --var LAUNCHER=&lt;the ArshuLauncher clone&gt;
///   dotnet run CI/runToolsRecord.cs -- --script CI/Recordings/hackernews/02-front-page.json       one group, on a session already open
///   dotnet run CI/runToolsRecord.cs -- --scripts-dir ... --dry-run                                  the plan and the ffmpeg commands, nothing runs
///   dotnet run CI/runToolsRecord.cs -- --scripts-dir ... --check                                    ffmpeg usable, nothing recorded
///   dotnet run CI/runToolsRecord.cs -- --serve                                                      no film: one step (a JSON object per line on stdin) at a time, "ok" or "error: ..." back; the launcher scenarios drive a desktop app with it
///   dotnet run CI/runToolsRecord.cs -- --scripts-dir ... --regif                                    cut the GIFs again from the last take (full.mp4, record.json marks) at the scripts' Width and Fps
///   options: --out &lt;dir&gt;  --copy-gifs &lt;dir&gt;  --var NAME=value
///   A script names a folder outside this repository as ${NAME} in Command, Cwd, Keys, Window, Url or Text (this repository holds no path to another one).
/// </summary>
class RunToolsRecord
{
    internal sealed record Pane(string Name, string Kind, int[]? Rect, string? Cdp, string? UrlMatch, int Height);
    internal sealed record Step(string Do, string? Pane, string? Name, double Seconds, string? Url, int Y, string? Command, double Dwell,
        string? Cwd, string? Window, string? Keys, int KeyDelayMs, List<string> Keep, List<string> Prefer,
        string? Text, string? WaitFor, string? Expect, string? Until, string? Select, string? Expression, bool Optional);
    internal sealed record Gif(string Name, string From, string To, int Width, int Fps, List<(string From, string To)>? Skip = null);
    internal sealed record Script(string Name, int Fps, List<Pane> Panes, List<Step> Steps, List<Gif> Gifs, bool StallGuard = true);

    const double DefaultDwell = 1.5;

    static int Main(string[] args)
    {
        // window rectangles are real pixels (as the screen pane's Rect is), not the scaled ones a display set to 150% hands a program that is not DPI aware
        if (OperatingSystem.IsWindows()) SetProcessDpiAwarenessContext(new IntPtr(-4));   // per-monitor v2
        string? scriptPath = null, scriptsDir = null, outDir = null, copyGifs = null;
        var vars = new Dictionary<string, string>();
        bool dryRun = false, check = false, regif = false, serve = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--script" && i + 1 < args.Length) scriptPath = args[++i];
            else if (args[i] == "--scripts-dir" && i + 1 < args.Length) scriptsDir = args[++i];
            else if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--copy-gifs" && i + 1 < args.Length) copyGifs = args[++i];
            else if (args[i] == "--var" && i + 1 < args.Length && args[i + 1].IndexOf('=') > 0)
            {
                string kv = args[++i];
                vars[kv[..kv.IndexOf('=')]] = kv[(kv.IndexOf('=') + 1)..];
            }
            else if (args[i] == "--dry-run") dryRun = true;
            else if (args[i] == "--check") check = true;
            else if (args[i] == "--regif") regif = true;
            else if (args[i] == "--serve") serve = true;
            else { Console.WriteLine($"Error: unknown argument '{args[i]}'."); return 1; }
        }
        if (serve) return Serve();
        if ((scriptPath == null) == (scriptsDir == null)) { Console.WriteLine("Error: give --script <file> or --scripts-dir <folder> (see CI/Recordings)."); return 1; }
        string here = Path.GetDirectoryName((string)AppContext.GetData("EntryPointFilePath")!)!;
        string root = Path.GetFullPath(Path.Combine(here, ".."));
        var files = scriptPath != null ? new List<string> { scriptPath } : Directory.GetFiles(scriptsDir!, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (files.Count == 0) { Console.WriteLine($"Error: no .json script in {scriptsDir}."); return 1; }
        var scripts = new List<(Script S, string Dir)>();
        foreach (var f in files)
        {
            try { scripts.Add((ParseScript(File.ReadAllText(f), vars), Path.GetDirectoryName(Path.GetFullPath(f))!)); }
            catch (Exception e) when (e is InvalidDataException or IOException or JsonException or KeyNotFoundException) { Console.WriteLine($"Error: {f}: {e.Message}"); return 1; }
        }
        if (scripts.Select(x => x.S.Name).Distinct().Count() != scripts.Count) { Console.WriteLine("Error: two scripts have the same Name."); return 1; }
        string baseDir = outDir ?? Path.Combine(root, "CI", "Analysis", "runToolsRecord", scriptsDir != null ? Path.GetFileName(Path.GetFullPath(scriptsDir)) : scripts[0].S.Name);
        string OutOf(Script s) => scriptsDir != null ? Path.Combine(baseDir, s.Name) : baseDir;
        if (dryRun) { foreach (var (s, _) in scripts) PrintPlan(s, OutOf(s)); return 0; }
        if (check) return Check() ? 0 : 1;
        if (regif)
        {
            if (!Check()) return 1;
            int code = 0;
            foreach (var (s, _) in scripts)
                try { if (Regif(s, OutOf(s), copyGifs) != 0) code = 1; }
                catch (Exception e) when (e is InvalidDataException or IOException or JsonException or InvalidOperationException) { Console.WriteLine($"Error: {s.Name}: {e.Message}"); code = 1; }
            return code;
        }
        if (!Check()) return 1;
        int exit = 0;
        try
        {
            foreach (var (s, dir) in scripts)
            {
                Console.WriteLine($"== {s.Name}");
                exit = Record(s, OutOf(s), copyGifs, dir).GetAwaiter().GetResult();
                if (exit != 0) break;
            }
        }
        catch (Exception e) { Console.WriteLine($"Error: {e.Message}"); exit = 1; }
        finally { RestoreWindows(); }
        return exit;
    }

    // ---- the script -------------------------------------------------------------------------------------------------------------

    /// <summary>Replaces each ${NAME} of the text by its --var value; an unresolved one is an error (a path outside the repository is given, never written here).</summary>
    internal static string Expand(string text, IReadOnlyDictionary<string, string> vars)
    {
        foreach (var kv in vars) text = text.Replace("${" + kv.Key + "}", kv.Value);
        int i = text.IndexOf("${", StringComparison.Ordinal);
        if (i >= 0) throw new InvalidDataException($"{text[i..Math.Min(text.Length, text.IndexOf('}', i) + 1)]} has no value: pass --var NAME=value");
        return text;
    }

    static bool GoodWindowText(string t) => t.Length >= 4 || ParseRect(t) != null;

    internal static Script ParseScript(string json, IReadOnlyDictionary<string, string>? vars = null)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var r = doc.RootElement;
        string Str(JsonElement e, string key, bool required = true)
        {
            if (e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Length > 0) return v.GetString()!;
            if (required) throw new InvalidDataException($"'{key}' must be a non-empty string");
            return "";
        }
        string? Opt(JsonElement e, string key) => Str(e, key, false) is { Length: > 0 } v ? v : null;
        double Num(JsonElement e, string key, double def) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
        string? Var(string? text) => text != null && vars != null && text.Contains("${") ? Expand(text, vars) : text;
        string name = Str(r, "Name");
        if (name.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_'))) throw new InvalidDataException("Name takes letters, digits, - and _ only");
        int fps = (int)Num(r, "Fps", 6);
        if (fps < 1 || fps > 15) throw new InvalidDataException("Fps must be 1 to 15");
        var panes = new List<Pane>();
        foreach (var p in r.GetProperty("Panes").EnumerateArray())
        {
            string pn = Str(p, "Name"), kind = Str(p, "Kind");
            int height = (int)Num(p, "Height", 900);
            if (panes.Any(x => x.Name == pn)) throw new InvalidDataException($"pane '{pn}' twice");
            if (kind == "screen")
            {
                var parts = (p.TryGetProperty("Rect", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString()! : "").Split(',');
                if (parts.Length != 4 || !parts.All(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                    throw new InvalidDataException($"pane '{pn}': Rect is \"x,y,width,height\" in pixels (a screen pane records one rectangle, never the whole desktop)");
                var rect = parts.Select(int.Parse).ToArray();
                if (rect[2] < 16 || rect[3] < 16) throw new InvalidDataException($"pane '{pn}': Rect is too small");
                panes.Add(new Pane(pn, kind, rect, null, null, height));
            }
            else if (kind == "cdp")
            {
                string cdp = Str(p, "Cdp");
                if (!Uri.TryCreate(cdp, UriKind.Absolute, out var u) || u.Scheme != "http" || !(u.Host is "127.0.0.1" or "localhost"))
                    throw new InvalidDataException($"pane '{pn}': Cdp must be http://127.0.0.1:<port> or http://localhost:<port> (loopback only)");
                panes.Add(new Pane(pn, kind, null, cdp.TrimEnd('/'), Opt(p, "UrlMatch"), height));
            }
            else throw new InvalidDataException($"pane '{pn}': Kind is \"screen\" or \"cdp\"");
        }
        if (panes.Count == 0) throw new InvalidDataException("at least one pane");
        if (panes.Select(p => p.Height).Distinct().Count() != 1) throw new InvalidDataException("all panes need the same Height (they are joined side by side)");
        var steps = new List<Step>();
        var marks = new HashSet<string> { "start", "end" };
        foreach (var s in r.GetProperty("Steps").EnumerateArray())
        {
            string d = Str(s, "Do");
            string? pane = Opt(s, "Pane");
            var keep = new List<string>();
            if (s.TryGetProperty("Keep", out var kp))
                foreach (var k in kp.EnumerateArray())
                {
                    if (k.ValueKind != JsonValueKind.String || !GoodWindowText(k.GetString()!)) throw new InvalidDataException("Keep takes window title texts of at least 4 characters (a short text would keep unrelated windows) or \"rect:x,y,width,height\"");
                    keep.Add(k.GetString()!);
                }
            var prefer = new List<string>();
            if (s.TryGetProperty("Prefer", out var pp))
                foreach (var k in pp.EnumerateArray())
                {
                    if (k.ValueKind != JsonValueKind.String || k.GetString()!.Length == 0) throw new InvalidDataException("Prefer takes option texts (non-empty strings)");
                    prefer.Add(k.GetString()!);
                }
            var step = new Step(d, pane, Opt(s, "Name"), Num(s, "Seconds", 0), Var(Opt(s, "Url")), (int)Num(s, "Y", 0), Var(Opt(s, "Command")), Num(s, "Dwell", DefaultDwell),
                Var(Opt(s, "Cwd")), Var(Opt(s, "Window")), Var(Opt(s, "Keys")), (int)Num(s, "KeyDelayMs", 90), keep, prefer,
                Var(Opt(s, "Text")), Opt(s, "WaitFor"), Opt(s, "Expect"), Opt(s, "Until"), Opt(s, "Select"), Opt(s, "Expression"),
                s.TryGetProperty("Optional", out var op) && op.ValueKind == JsonValueKind.True);
            switch (d)
            {
                case "wait": if (step.Seconds <= 0) throw new InvalidDataException("wait needs Seconds > 0"); break;
                case "mark": if (step.Name == null) throw new InvalidDataException("mark needs Name"); if (!marks.Add(step.Name)) throw new InvalidDataException($"mark '{step.Name}' twice"); break;
                case "navigate": case "scroll":
                    if (pane == null || panes.FirstOrDefault(p => p.Name == pane)?.Kind != "cdp") throw new InvalidDataException($"{d} needs Pane naming a cdp pane");
                    if (d == "navigate" && step.Url == null) throw new InvalidDataException("navigate needs Url");
                    if (d == "scroll" && step.Seconds <= 0) throw new InvalidDataException("scroll needs Seconds > 0 (it moves in small steps, never in one jump)");
                    break;
                case "run": if (step.Command == null) throw new InvalidDataException("run needs Command"); break;
                case "hide":
                    if (!OperatingSystem.IsWindows()) throw new InvalidDataException("hide works on Windows only");
                    break;
                case "closebrowser": break;
                case "noport": break;
                case "waitapp": case "absentapp":
                    if (!OperatingSystem.IsWindows()) throw new InvalidDataException("waitapp works on Windows only");
                    if (step.Window == null || !GoodWindowText(step.Window)) throw new InvalidDataException("waitapp needs Window: the app's title text (at least 4 characters)");
                    if (step.Text == null) throw new InvalidDataException("waitapp needs Text (part of the name of something the app shows, for example a line of the assistant's reply) and Seconds");
                    break;
                case "waitpage":
                    if (step.Text == null) throw new InvalidDataException("waitpage needs Text (part of the page title in the shared browser) and Seconds (how long to wait)");
                    break;
                case "app":
                    if (!OperatingSystem.IsWindows()) throw new InvalidDataException("app works on Windows only");
                    if (step.Window == null || !GoodWindowText(step.Window)) throw new InvalidDataException("app needs Window: the app's title text (at least 4 characters)");
                    if (step.Command == null || !(step.Command is "open" or "idle" or "newsession" or "hidepanel" or "deletesession" || step.Command.StartsWith("place:") || step.Command.StartsWith("click:"))) throw new InvalidDataException("app: Command is open (Url = how to start it), place:x,y,w,h, click:x,y (from the window's top-left), newsession, hidepanel or deletesession");
                    break;
                case "waittext": case "pick":
                    if (!OperatingSystem.IsWindows()) throw new InvalidDataException($"{d} works on Windows only");
                    if (step.Window == null || !GoodWindowText(step.Window)) throw new InvalidDataException($"{d} needs Window: a title text of at least 4 characters or \"rect:x,y,width,height\"");
                    if (step.Text == null) throw new InvalidDataException($"{d} needs Text");
                    if (step.Select != null && !NamedKeys.ContainsKey(step.Select)) throw new InvalidDataException($"{d}: Select is one of {string.Join(" ", NamedKeys.Keys)}");
                    break;
                case "form":
                    if (!OperatingSystem.IsWindows()) throw new InvalidDataException("form works on Windows only");
                    if (step.Window == null || !GoodWindowText(step.Window)) throw new InvalidDataException("form needs Window: a title text of at least 4 characters or \"rect:x,y,width,height\"");
                    if (step.Prefer.Count == 0) throw new InvalidDataException("form needs Prefer: the option texts to prefer (an option containing one is chosen; otherwise the default)");
                    break;
                case "waitjs":
                    if (pane == null || panes.FirstOrDefault(p => p.Name == pane)?.Kind != "cdp") throw new InvalidDataException("waitjs needs Pane naming a cdp pane");
                    if (step.Expression == null) throw new InvalidDataException("waitjs needs Expression (JavaScript that is true when the page is ready)");
                    break;
                case "keys":
                    if (!OperatingSystem.IsWindows()) throw new InvalidDataException("keys works on Windows only");
                    if (step.Window == null || !GoodWindowText(step.Window)) throw new InvalidDataException("keys needs Window: a title text of at least 4 characters or \"rect:x,y,width,height\"");
                    if (step.Keys == null) throw new InvalidDataException("keys needs Keys");
                    ParseKeys(step.Keys);
                    if (step.KeyDelayMs < 20 || step.KeyDelayMs > 1000) throw new InvalidDataException("KeyDelayMs must be 20 to 1000 (human speed)");
                    break;
                default: throw new InvalidDataException($"Do '{d}' is not wait, mark, run, hide, app, closebrowser, waitpage, keys, pick, form, waittext, waitjs, noport, waitapp, navigate or scroll");
            }
            steps.Add(step);
        }
        var gifs = new List<Gif>();
        if (r.TryGetProperty("Gifs", out var gs))
            foreach (var g in gs.EnumerateArray())
            {
                var gif = new Gif(Str(g, "Name"), Str(g, "From"), Str(g, "To"), (int)Num(g, "Width", 720), (int)Num(g, "Fps", 8));
                if (g.TryGetProperty("Skip", out var sk))
                {
                    var skips = new List<(string, string)>();
                    foreach (var pair in sk.EnumerateArray())
                    {
                        var ab = pair.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                        if (ab.Length != 2 || !marks.Contains(ab[0]) || !marks.Contains(ab[1])) throw new InvalidDataException($"gif '{gif.Name}': Skip is a list of [markA, markB] pairs of marks of Steps");
                        skips.Add((ab[0], ab[1]));
                    }
                    gif = gif with { Skip = skips };
                }
                if (!marks.Contains(gif.From) || !marks.Contains(gif.To)) throw new InvalidDataException($"gif '{gif.Name}': From and To must be marks of Steps (or start, end)");
                if (gif.Fps < 1 || gif.Fps > 25) throw new InvalidDataException($"gif '{gif.Name}': Fps");
                if (gif.Width < 160 || gif.Width > 1920) throw new InvalidDataException($"gif '{gif.Name}': Width must be 160 to 1920");
                gifs.Add(gif);
            }
        bool stallGuard = !(r.TryGetProperty("StallGuard", out var sg) && sg.ValueKind == JsonValueKind.False);
        return new Script(name, fps, panes, steps, gifs, stallGuard);
    }

    /// <summary>The keys of a Keys text: a character, or a named key with a repeat ({Down*3}). Throws on an unknown name.</summary>
    internal static List<(string? Named, char Ch, int Repeat)> ParseKeys(string keys)
    {
        var list = new List<(string?, char, int)>();
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i] != '{') { list.Add((null, keys[i], 1)); continue; }
            int end = keys.IndexOf('}', i);
            if (end < 0) throw new InvalidDataException($"Keys: '{{' at {i} is never closed");
            string token = keys[(i + 1)..end];
            int repeat = 1;
            if (token.Contains('*'))
            {
                if (!int.TryParse(token[(token.IndexOf('*') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out repeat) || repeat < 1 || repeat > 50) throw new InvalidDataException($"Keys: repeat in {{{token}}} is 1 to 50");
                token = token[..token.IndexOf('*')];
            }
            if (!NamedKeys.ContainsKey(token)) throw new InvalidDataException($"Keys: {{{token}}} is not one of {string.Join(" ", NamedKeys.Keys.Select(k => "{" + k + "}"))}");
            list.Add((token, '\0', repeat));
            i = end;
        }
        return list;
    }

    static readonly Dictionary<string, byte> NamedKeys = new()
    {
        ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Space"] = 0x20, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27, ["Esc"] = 0x1B, ["Backspace"] = 0x08,
    };

    // ---- ffmpeg command lines (pure, tested) ------------------------------------------------------------------------------------

    /// <summary>The crop makes the width and height even, which the h264 encoder needs (a window is often an odd number of pixels wide).</summary>
    internal static string ScreenArgs(Pane p, int fps, string raw, bool windows) => windows
        ? $"-y -loglevel error -f gdigrab -framerate {fps} -offset_x {p.Rect![0]} -offset_y {p.Rect[1]} -video_size {p.Rect[2]}x{p.Rect[3]} -i desktop -vf \"crop=trunc(iw/2)*2:trunc(ih/2)*2\" -c:v libx264 -preset ultrafast -pix_fmt yuv420p \"{raw}\""
        : $"-y -loglevel error -f x11grab -framerate {fps} -video_size {p.Rect![2]}x{p.Rect[3]} -i :0.0+{p.Rect[0]},{p.Rect[1]} -vf \"crop=trunc(iw/2)*2:trunc(ih/2)*2\" -c:v libx264 -preset ultrafast -pix_fmt yuv420p \"{raw}\"";

    internal static string NormalizeArgs(string input, bool concat, Pane p, int fps, double seconds, string output) =>
        $"-y -loglevel error {(concat ? "-f concat -safe 0 " : "")}-i \"{input}\" -vf \"fps={fps},scale=-2:{p.Height}\" -t {Inv(seconds)} -c:v libx264 -preset veryfast -pix_fmt yuv420p \"{output}\"";

    internal static string JoinArgs(IReadOnlyList<string> inputs, string output) => inputs.Count == 1
        ? $"-y -loglevel error -i \"{inputs[0]}\" -c copy \"{output}\""
        : $"-y -loglevel error {string.Join(" ", inputs.Select(i => $"-i \"{i}\""))} -filter_complex \"{string.Concat(inputs.Select((_, k) => $"[{k}:v]"))}hstack=inputs={inputs.Count}[v]\" -map \"[v]\" -c:v libx264 -preset veryfast -pix_fmt yuv420p \"{output}\"";

    /// <summary>One GIF at the speed it was recorded (no setpts: a GIF never plays faster than the recording).</summary>
    internal static string GifArgs(string full, double from, double to, Gif g, string output, IReadOnlyList<(double From, double To)>? skips = null) =>
        $"-y -loglevel error -ss {Inv(from)} -to {Inv(to)} -i \"{full}\" -vf \"{(skips is { Count: > 0 } ? $"select='{string.Join("*", skips.Select(k => $"not(between(t,{Inv(k.From - from)},{Inv(k.To - from)}))"))}',setpts=N/FRAME_RATE/TB," : "")}fps={g.Fps},scale={g.Width}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=bayer:bayer_scale=3\" -loop 0 \"{output}\"";

    static string Inv(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    // ---- check and dry run ------------------------------------------------------------------------------------------------------

    static string Describe(Step st) => st.Do switch
    {
        "mark" => $"mark {st.Name}",
        "wait" => $"wait {st.Seconds}s",
        "run" => $"run {st.Command}" + (st.Cwd != null ? $"   (in {st.Cwd})" : ""),
        "closebrowser" => "close the Arshu session browser on port 9222, if one is open (never another browser)",
        "noport" => $"the shared browser must NOT open: nothing may answer on port 9222 for {st.Seconds:0}s",
        "waitapp" => $"wait until the app '{st.Window}' shows '{st.Text}' (up to {st.Seconds:0}s)",
        "absentapp" => $"the app '{st.Window}' must not show '{st.Text}'",
        "waitpage" => $"wait until a browser page is titled '{st.Text}' (up to {st.Seconds:0}s)",
        "app" => $"app '{st.Window}': {st.Command}",
        "hide" => "hide every window except " + (st.Keep.Count == 0 ? "(none)" : string.Join(" | ", st.Keep)),
        "keys" => $"keys {st.Keys}   (to {st.Window}, {st.KeyDelayMs} ms per key{(st.WaitFor != null ? $", after '{st.WaitFor}' shows" : "")}{(st.Optional ? ", optional" : "")})",
        "pick" => $"pick '{st.Text}' in {st.Window} and press {st.Select ?? "Enter"}",
        "waittext" => $"wait until '{st.Text}' is in {st.Window}",
        "form" => $"answer the question form in {st.Window}, preferring {string.Join(" | ", st.Prefer)}",
        "waitjs" => $"wait until the page says: {st.Expression}",
        "navigate" => $"navigate {st.Url}",
        "scroll" => $"scroll {st.Y}px over {st.Seconds}s",
        _ => st.Do,
    };

    static void PrintPlan(Script s, string outDir)
    {
        Console.WriteLine($"Recording '{s.Name}' at {s.Fps} fps, human speed, into {outDir}");
        bool win = OperatingSystem.IsWindows();
        foreach (var p in s.Panes)
            Console.WriteLine(p.Kind == "screen" ? $"  pane {p.Name}: screen rectangle {string.Join(",", p.Rect!)}  ffmpeg {ScreenArgs(p, s.Fps, "<raw>", win)}" : $"  pane {p.Name}: {p.Cdp} tab matching '{p.UrlMatch ?? "(first page)"}' (waits for it to open)");
        double t = 0;
        foreach (var st in s.Steps)
        {
            double d = st.Do switch { "wait" => st.Seconds, "scroll" => st.Seconds + st.Dwell, "keys" => ParseKeys(st.Keys!).Sum(k => k.Repeat) * st.KeyDelayMs / 1000.0 + st.Dwell, "mark" => 0, "waittext" or "waitjs" or "form" => 0, _ => st.Dwell };
            Console.WriteLine($"  {t,6:0.0}s  {Describe(st)}");
            t += d;
        }
        Console.WriteLine($"  about {t:0}s in all, then the GIFs:");
        foreach (var g in s.Gifs) Console.WriteLine($"  {g.Name}.gif  {g.From} -> {g.To}  {g.Width}px {g.Fps} fps");
    }

    static bool Check()
    {
        try { var (code, o) = Run("ffmpeg", "-version"); Console.WriteLine(code == 0 ? $"ffmpeg: {o.Split('\n')[0].Trim()}" : "ffmpeg: not usable"); return code == 0; }
        catch (Exception e) { Console.WriteLine($"ffmpeg: not found ({e.Message}); install it first."); return false; }
    }

    // ---- CDP --------------------------------------------------------------------------------------------------------------------

    sealed record Target(string Url, string Ws);

    static async Task<Target> FindTarget(Pane p)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        using var doc = JsonDocument.Parse(await http.GetStringAsync(p.Cdp + "/json"));
        foreach (var t in doc.RootElement.EnumerateArray())
        {
            if (t.GetProperty("type").GetString() != "page") continue;
            string url = t.GetProperty("url").GetString() ?? "";
            if (p.UrlMatch == null || url.Contains(p.UrlMatch, StringComparison.OrdinalIgnoreCase))
                return new Target(url, t.GetProperty("webSocketDebuggerUrl").GetString()!);
        }
        throw new NoTargetException($"no page matching '{p.UrlMatch ?? "(any)"}' on {p.Cdp}");
    }

    /// <summary>The browser has no page for the pane yet (it is still starting or navigating).</summary>
    sealed class NoTargetException : InvalidOperationException { public NoTargetException(string message) : base(message) { } }

    /// <summary>The browser answered a DevTools command with an error (a page that is navigating or closing).</summary>
    sealed class CdpErrorException : InvalidOperationException { public CdpErrorException(string message) : base(message) { } }

    /// <summary>
    /// The errors a browser pane's frame loop expects and retries: the browser not up yet or gone for a moment (HTTP, socket, WebSocket),
    /// a DevTools call that timed out, no page yet, an error reply of the browser. Anything else (a bug, a disk error, bad JSON) is not retried.
    /// </summary>
    static bool IsTransientCaptureError(Exception e) =>
        e is HttpRequestException or WebSocketException or SocketException or NoTargetException or CdpErrorException
          or OperationCanceledException or TimeoutException
        || (e is IOException && e.InnerException is SocketException or WebSocketException);

    /// <summary>The target, waiting up to the seconds for the browser to open it.</summary>
    static async Task<Target> WaitTarget(Pane p, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            try { return await FindTarget(p); }
            catch (Exception e) when (DateTime.UtcNow < end && e is NoTargetException or HttpRequestException or OperationCanceledException) { await Task.Delay(300); }
        }
    }

    sealed class Cdp : IDisposable
    {
        readonly ClientWebSocket ws = new();
        int id;
        public static async Task<Cdp> Open(Target t)
        {
            var c = new Cdp();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await c.ws.ConnectAsync(new Uri(t.Ws), cts.Token);
            return c;
        }
        /// <summary>One DevTools command; the parameters are written by hand (reflection-based serialization is off in a single-file program).</summary>
        public async Task<JsonElement> Call(string method, params (string Key, object Value)[] args)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            int mine = ++id;
            var json = new MemoryStream();
            using (var w = new Utf8JsonWriter(json))
            {
                w.WriteStartObject();
                w.WriteNumber("id", mine);
                w.WriteString("method", method);
                w.WriteStartObject("params");
                foreach (var (key, value) in args)
                    switch (value)
                    {
                        case string text: w.WriteString(key, text); break;
                        case int number: w.WriteNumber(key, number); break;
                        case bool flag: w.WriteBoolean(key, flag); break;
                        default: throw new InvalidOperationException($"DevTools parameter {key}: {value.GetType().Name} is not written");
                    }
                w.WriteEndObject();
                w.WriteEndObject();
            }
            var bytes = json.ToArray();
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
            var buf = new byte[1 << 16];
            while (true)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do { r = await ws.ReceiveAsync(buf, cts.Token); ms.Write(buf, 0, r.Count); } while (!r.EndOfMessage);
                var doc = JsonDocument.Parse(ms.ToArray());
                if (doc.RootElement.TryGetProperty("id", out var got) && got.GetInt32() == mine)
                {
                    if (doc.RootElement.TryGetProperty("error", out var err)) throw new CdpErrorException($"{method}: {err.GetProperty("message").GetString()}");
                    return doc.RootElement.GetProperty("result").Clone();
                }
            }
        }
        public void Dispose() => ws.Dispose();
    }

    // ---- recorders --------------------------------------------------------------------------------------------------------------

    sealed class Recorder
    {
        public readonly Pane Pane;
        public readonly string Dir;
        public Process? Ffmpeg;
        public readonly List<(double T, string File)> Frames = new();
        public string? LastError;
        public Task? Loop;
        readonly CancellationTokenSource stop = new();
        public Recorder(Pane p, string dir) { Pane = p; Dir = dir; }
        public string Raw => Path.Combine(Dir, Pane.Name + ".raw.mp4");

        public async Task Start(int fps, Stopwatch clock)
        {
            if (Pane.Kind == "screen")
            {
                Ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg", ScreenArgs(Pane, fps, Raw, OperatingSystem.IsWindows())) { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })
                    ?? throw new InvalidOperationException("ffmpeg did not start");
                for (int i = 0; i < 100 && !(File.Exists(Raw) && new FileInfo(Raw).Length > 0); i++) await Task.Delay(100);
                if (!File.Exists(Raw)) throw new InvalidOperationException($"pane {Pane.Name}: ffmpeg wrote nothing");
                return;
            }
            // a browser pane starts at once and takes frames as soon as the browser has a tab: the launch itself is recorded
            Loop = Task.Run(async () =>
            {
                Cdp? cdp = null;
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        double t0 = clock.Elapsed.TotalSeconds;
                        try
                        {
                            cdp ??= await Cdp.Open(await FindTarget(Pane));
                            var shot = await cdp.Call("Page.captureScreenshot", ("format", "jpeg"), ("quality", 80));
                            string f = Path.Combine(Dir, $"{Pane.Name}-{Frames.Count:D5}.jpg");
                            await File.WriteAllBytesAsync(f, Convert.FromBase64String(shot.GetProperty("data").GetString()!));
                            Frames.Add((t0, f));
                        }
                        catch (Exception e) when (IsTransientCaptureError(e) && (e is not OperationCanceledException || !stop.IsCancellationRequested))
                        {
                            LastError = e.Message;
                            cdp?.Dispose(); cdp = null;
                            await Task.Delay(300);
                            continue;
                        }
                        int wait = (int)(1000.0 / fps - (clock.Elapsed.TotalSeconds - t0) * 1000);
                        if (wait > 0) await Task.Delay(wait);
                    }
                }
                finally { cdp?.Dispose(); }
            });
        }

        public async Task Stop()
        {
            stop.Cancel();
            if (Loop != null) { try { await Loop; } catch (OperationCanceledException) { /* the capture was in a call when the pane was stopped: the frames taken so far are the film */ } }
            if (Ffmpeg != null)
            {
                try { Ffmpeg.StandardInput.Write("q"); Ffmpeg.StandardInput.Flush(); } catch (IOException) { }
                if (!Ffmpeg.WaitForExit(20000)) { Ffmpeg.Kill(); throw new InvalidOperationException($"pane {Pane.Name}: ffmpeg did not finish its file"); }
            }
        }
    }

    // ---- the run ----------------------------------------------------------------------------------------------------------------

    /// <summary>Cuts each GIF of the script from the joined video at its marks.</summary>
    static List<(string Name, string Path, long Bytes)> CutGifs(Script s, string outDir, string full, IReadOnlyList<(string Name, double T)> marks)
    {
        var made = new List<(string Name, string Path, long Bytes)>();
        foreach (var (g, from, to) in GifCuts(s, marks))
        {
            string path = Path.Combine(outDir, g.Name + ".gif");
            double T(string m) => marks.First(x => x.Name == m).T;
            Ffmpeg(GifArgs(full, from, to, g, path, g.Skip?.Select(k => (T(k.From), T(k.To))).ToList()));
            made.Add((g.Name, path, new FileInfo(path).Length));
        }
        return made;
    }

    /// <summary>The GIFs of a script with the times of their marks; a mark the recording does not have is an error (the script and the take no longer match).</summary>
    internal static List<(Gif Gif, double From, double To)> GifCuts(Script s, IReadOnlyList<(string Name, double T)> marks)
    {
        double At(string name) => marks.Any(m => m.Name == name) ? marks.First(m => m.Name == name).T
            : throw new InvalidDataException($"mark '{name}' is not in the recording (record.json has {string.Join(", ", marks.Select(m => m.Name))})");
        return s.Gifs.Select(g => (g, At(g.From), At(g.To))).ToList();
    }

    /// <summary>The marks of a record.json written by an earlier take.</summary>
    internal static List<(string Name, double T)> MarksOfRecord(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("marks", out var ms) || ms.ValueKind != JsonValueKind.Array) throw new InvalidDataException("record.json has no marks");
        return ms.EnumerateArray().Select(m => (m.GetProperty("name").GetString()!, m.GetProperty("t").GetDouble())).ToList();
    }

    static void WriteRecord(Script s, string outDir, double total, IReadOnlyList<(string Name, double T)> marks, IReadOnlyList<(string Name, string Path, long Bytes)> made)
    {
        using (var rj = File.Create(Path.Combine(outDir, "record.json")))
        using (var w = new Utf8JsonWriter(rj, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("name", s.Name); w.WriteNumber("fps", s.Fps); w.WriteNumber("seconds", Math.Round(total, 1));
            w.WriteStartArray("marks");
            foreach (var m in marks) { w.WriteStartObject(); w.WriteString("name", m.Name); w.WriteNumber("t", Math.Round(m.T, 3)); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteStartArray("gifs");
            foreach (var m in made) { w.WriteStartObject(); w.WriteString("name", m.Name); w.WriteNumber("bytes", m.Bytes); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        var md = new StringBuilder($"# Recording {s.Name}\n\nHuman speed, {total:0.0}s, {s.Fps} fps, panes: {string.Join(", ", s.Panes.Select(p => p.Name))}.\n\n| GIF | size |\n|---|---|\n");
        foreach (var m in made) md.Append($"| {m.Name}.gif | {m.Bytes / 1024} KB |\n");
        File.WriteAllText(Path.Combine(outDir, "RecordReport.md"), md.ToString());
    }

    static void ReportGifs(IReadOnlyList<(string Name, string Path, long Bytes)> made, string? copyGifs)
    {
        foreach (var m in made) Console.WriteLine($"  {m.Name}.gif  {m.Bytes / 1024} KB{(m.Bytes > 8 * 1024 * 1024 ? "  (over 8 MB: GitHub README images should be smaller; lower Width or Fps)" : "")}");
        if (copyGifs != null)
        {
            Directory.CreateDirectory(copyGifs);
            foreach (var m in made) File.Copy(m.Path, Path.Combine(copyGifs, m.Name + ".gif"), true);
            Console.WriteLine($"Copied {made.Count} GIF(s) to {copyGifs}");
        }
    }

    /// <summary>--regif: cuts the GIFs again from an earlier take's full.mp4 and the marks of its record.json, at the Width and Fps the script has now.</summary>
    static int Regif(Script s, string outDir, string? copyGifs)
    {
        string full = Path.Combine(outDir, "full.mp4"), rec = Path.Combine(outDir, "record.json");
        if (!File.Exists(full) || !File.Exists(rec)) { Console.WriteLine($"Error: {s.Name}: no earlier take in {outDir} (full.mp4 and record.json); record it first."); return 1; }
        var marks = MarksOfRecord(File.ReadAllText(rec));
        double total = marks.Last(m => m.Name == "end").T;
        var made = CutGifs(s, outDir, full, marks);
        WriteRecord(s, outDir, total, marks, made);
        Console.WriteLine($"Re-cut {made.Count} GIF(s) of {s.Name} from {full}");
        ReportGifs(made, copyGifs);
        return 0;
    }

    /// <summary>True when a browser pane's last frame is more than 3 s before the end and the loop saw an error: the browser went away mid-recording.</summary>
    internal static bool FramesStoppedEarly(double lastFrameT, double endT, string? lastError) => lastError != null && endT - lastFrameT > 3;

    static async Task<int> Record(Script s, string outDir, string? copyGifs, string scriptDir)
    {
        Directory.CreateDirectory(outDir);
        foreach (var f in Directory.GetFiles(outDir)) File.Delete(f);
        var clock = Stopwatch.StartNew();
        var recorders = s.Panes.Select(p => new Recorder(p, outDir)).ToList();
        var marks = new List<(string Name, double T)>();
        double t0 = 0;
        Exception? failure = null;
        try
        {
            foreach (var r in recorders) await r.Start(s.Fps, clock);
            t0 = clock.Elapsed.TotalSeconds;
            Console.WriteLine($"Recording {s.Panes.Count} pane(s), human speed.");
            marks.Add(("start", 0));
            if (OperatingSystem.IsWindows())
            {
                Dog = new Guard(s, clock);
                if (!s.Steps.Any(x => x.Do == "hide")) Dog.Arm();
                Dog.Start();
            }
            foreach (var st in s.Steps)
            {
                double now = clock.Elapsed.TotalSeconds - t0;
                Dog?.Check();
                Console.WriteLine($"  {now,6:0.0}s  {Describe(st)}");
                switch (st.Do)
                {
                    case "mark": marks.Add((st.Name!, now)); break;
                    case "wait":
                        for (var until = DateTime.UtcNow.AddSeconds(st.Seconds); DateTime.UtcNow < until;) { Dog?.Check(); await Task.Delay(250); }
                        break;
                    case "closebrowser": await CloseSessionBrowser(); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "noport": await ExpectNoPort(st.Seconds > 0 ? st.Seconds : 20); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "waitapp": await WaitApp(st.Window!, st.Text!, st.Seconds > 0 ? st.Seconds : 60); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "waitpage": await WaitPage(st.Text!, st.Seconds > 0 ? st.Seconds : 60); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "app": AppStep(st); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "hide": HideAllExcept(st.Keep); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); Dog?.Arm(); break;
                    case "keys":
                        {
                            string? win = st.Window!;
                            if (st.WaitFor != null && !WaitText(win, st.WaitFor, st.Seconds > 0 ? st.Seconds : st.Optional ? 5 : 90, st.Optional)) { Console.WriteLine($"          skipped: '{st.WaitFor}' did not show"); break; }
                            int before = st.Until != null ? CountText(win, st.Until) : 0;
                            PressKeys(win, st.Keys!, st.KeyDelayMs);
                            AfterKeys(st, win, before);
                            await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                        }
                    case "pick":
                        {
                            string win = st.Window!;
                            if (st.WaitFor != null) WaitText(win, st.WaitFor, st.Seconds > 0 ? st.Seconds : 90, false);
                            int before = st.Until != null ? CountText(win, st.Until) : 0;
                            string moves = PickKeys(ReadText(win), st.Text!, st.Select ?? "Enter");
                            Console.WriteLine($"          keys: {moves}");
                            PressKeys(win, moves, st.KeyDelayMs);
                            AfterKeys(st, win, before);
                            await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                        }
                    case "waittext": WaitText(st.Window!, st.Text!, st.Seconds > 0 ? st.Seconds : 90, false); break;
                    case "form": AnswerForm(st.Window!, st.Prefer, st.KeyDelayMs, st.Seconds > 0 ? st.Seconds : 60); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "waitjs":
                        {
                            var pane = s.Panes.First(p => p.Name == st.Pane);
                            var end = DateTime.UtcNow.AddSeconds(st.Seconds > 0 ? st.Seconds : 90);
                            bool ok = false;
                            while (DateTime.UtcNow < end && !ok)
                            {
                                Dog?.Check();
                                try
                                {
                                    using var c = await Cdp.Open(await FindTarget(pane));
                                    var res = await c.Call("Runtime.evaluate", ("expression", st.Expression!), ("returnByValue", true), ("awaitPromise", true));
                                    ok = res.TryGetProperty("result", out var rv) && rv.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.True;
                                }
                                catch (Exception e) when (e is InvalidOperationException or HttpRequestException or WebSocketException or OperationCanceledException) { }
                                if (!ok) await Task.Delay(500);
                            }
                            if (!ok) throw new InvalidOperationException($"waitjs: '{st.Expression}' was not true within {(st.Seconds > 0 ? st.Seconds : 90)} s");
                            break;
                        }
                    case "navigate": await Act(s, st, async c => await c.Call("Page.navigate", ("url", st.Url!))); await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "scroll":
                        await Act(s, st, async c =>
                        {
                            int steps = Math.Max(1, (int)(st.Seconds * 20));
                            for (int i = 0; i < steps; i++)
                            {
                                await c.Call("Runtime.evaluate", ("expression", $"window.scrollBy(0, {Inv(st.Y / (double)steps)})"));
                                await Task.Delay(TimeSpan.FromSeconds(st.Seconds / steps));
                            }
                        });
                        await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                    case "run":
                        string cwd = Path.GetFullPath(Path.Combine(scriptDir, st.Cwd ?? "."));
                        var (code, o) = Run(OperatingSystem.IsWindows() ? "cmd" : "sh", OperatingSystem.IsWindows() ? "/c " + st.Command : "-c \"" + st.Command!.Replace("\"", "\\\"") + "\"", cwd);
                        if (code != 0) throw new InvalidOperationException($"run '{st.Command}' exited {code}: {o.Trim()}");
                        await Task.Delay(TimeSpan.FromSeconds(st.Dwell)); break;
                }
            }
            marks.Add(("end", clock.Elapsed.TotalSeconds - t0));
        }
        catch (Exception e) { failure = e; }
        var pauses = Dog?.Pauses.ToList() ?? new List<(double From, double To, string Title)>();
        if (Dog != null) { await Dog.Stop(); Dog = null; }
        foreach (var r in recorders) { try { await r.Stop(); } catch (Exception e) { failure ??= e; } }
        if (failure != null) { Console.WriteLine($"Recording stopped: {failure.Message}"); return 1; }
        double total = marks.Last().T;
        var norm = new List<string>();
        foreach (var r in recorders)
        {
            string output = Path.Combine(outDir, r.Pane.Name + ".mp4");
            string input = r.Raw; bool concat = false;
            if (r.Pane.Kind == "cdp")
            {
                if (r.Frames.Count == 0) { Console.WriteLine($"Error: pane {r.Pane.Name}: the browser never gave a frame ({r.LastError ?? "no tab appeared"})."); return 1; }
                // frames that stop before the end mean the browser went away mid-recording: that is a failure, never a shorter picture
                if (FramesStoppedEarly(r.Frames.Last().T, t0 + total, r.LastError)) { Console.WriteLine($"Error: pane {r.Pane.Name}: the browser stopped giving frames {t0 + total - r.Frames.Last().T:0.0} s before the end ({r.LastError})."); return 1; }
                input = Path.Combine(outDir, r.Pane.Name + ".txt");
                var frames = r.Frames.ToList();
                if (frames[0].T > t0 + 0.3)
                {
                    // the browser opened after the recording began: show it blank until then
                    string blank = Path.Combine(outDir, r.Pane.Name + "-blank.jpg");
                    Ffmpeg($"-y -loglevel error -i \"{frames[0].File}\" -vf \"drawbox=x=0:y=0:w=iw:h=ih:color=0xf0f0f0:t=fill\" -frames:v 1 \"{blank}\"");
                    frames.Insert(0, (t0, blank));
                }
                var sb = new StringBuilder();
                for (int i = 0; i < frames.Count; i++)
                {
                    double next = i + 1 < frames.Count ? frames[i + 1].T : t0 + total;
                    sb.Append($"file '{frames[i].File.Replace('\\', '/')}'\nduration {Inv(Math.Max(1.0 / s.Fps, next - Math.Max(frames[i].T, t0)))}\n");
                }
                sb.Append($"file '{frames.Last().File.Replace('\\', '/')}'\n");
                File.WriteAllText(input, sb.ToString());
                concat = true;
            }
            Ffmpeg(NormalizeArgs(input, concat, r.Pane, s.Fps, total, output));
            norm.Add(output);
        }
        string full = Path.Combine(outDir, "full.mp4");
        Ffmpeg(JoinArgs(norm, full));
        var made = CutGifs(s, outDir, full, marks);
        foreach (var f in Directory.GetFiles(outDir, "*.jpg")) File.Delete(f);
        foreach (var f in Directory.GetFiles(outDir, "*.raw.mp4")) File.Delete(f);
        WriteRecord(s, outDir, total, marks, made);
        Console.WriteLine($"Done: {full}");
        ReportGifs(made, copyGifs);
        foreach (var (from, to, title) in pauses) Console.WriteLine($"TAINTED: the window '{title}' was in the picture from {from:0.0} s to {to:0.0} s: take this recording again.");
        return pauses.Count > 0 ? 1 : 0;
    }

    // ---- windows: hiding what must not be in the recording, and pressing keys like a person (Windows) -------------------------------

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short VkKeyScan(char ch);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }

    static readonly List<IntPtr> Hidden = new();

    /// <summary>Closes the browser an earlier take left on port 9222 (Browser.close over DevTools), so every take starts clean without a hand. Only a browser that shows an Arshu page is closed: any other browser on the port is an error.</summary>
    static async Task CloseSessionBrowser()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        string pages, version;
        try { pages = await http.GetStringAsync("http://127.0.0.1:9222/json/list"); version = await http.GetStringAsync("http://127.0.0.1:9222/json/version"); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return; }                       // nothing on the port: already clean
        if (!pages.Contains("\"title\": \"Arshu", StringComparison.OrdinalIgnoreCase) && !pages.Contains("\"title\": \"Hacker News", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("port 9222 holds a browser that shows no Arshu page: close it yourself, it is not this recorder's");
        string ws = JsonDocument.Parse(version).RootElement.GetProperty("webSocketDebuggerUrl").GetString()!;
        using var c = await Cdp.Open(new Target("", ws));
        try { await c.Call("Browser.close"); } catch (Exception e) when (e is WebSocketException or IOException or InvalidOperationException) { }   // it closes the socket as it goes
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            try { await http.GetStringAsync("http://127.0.0.1:9222/json/version"); } catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return; }
        }
        throw new InvalidOperationException("the browser on port 9222 did not close");
    }

    /// <summary>Waits until a page of the shared browser (DevTools port 9222) has the text in its title; the recordings that film the whole screen have no browser pane to read.</summary>
    /// <summary>The refusal scenarios: nothing may answer on the Arshu session port (9222) for this long, or the run stops (a browser opened that must not have).</summary>
    static async Task ExpectNoPort(double seconds)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(500))
        {
            Dog?.Check();
            try { await http.GetStringAsync("http://127.0.0.1:9222/json/version"); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { continue; }
            throw new InvalidOperationException("noport: a browser answered on port 9222 although none may open");
        }
    }

    /// <summary>Until the desktop app shows something whose accessible name contains the text (UI Automation, as idle reads the app), for example a line of the assistant's reply.</summary>
    /// <summary>--serve: one step per stdin line (a JSON object of the script's step form), executed with the same code as a script's step but with no film and no pane; the answer is "ok" or "error: why" on one line.</summary>
    static int Serve()
    {
        Console.WriteLine("ready");
        string? line;
        while ((line = Console.In.ReadLine()) != null)
        {
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line == "quit") break;
            try
            {
                var st = ParseScript("{\"Name\":\"serve\",\"Panes\":[{\"Name\":\"screen\",\"Kind\":\"screen\",\"Rect\":\"0,0,100,100\",\"Height\":100}],\"Steps\":[" + line + "]}").Steps[0];
                ServeStep(st).GetAwaiter().GetResult();
                Console.WriteLine("ok");
            }
            catch (Exception e) { Console.WriteLine("error: " + e.Message.Replace('\r', ' ').Replace('\n', ' ')); }
        }
        RestoreWindows();
        return 0;
    }

    static async Task ServeStep(Step st)
    {
        switch (st.Do)
        {
            case "wait": await Task.Delay(TimeSpan.FromSeconds(st.Seconds)); break;
            case "closebrowser": await CloseSessionBrowser(); break;
            case "waitapp": await WaitApp(st.Window!, st.Text!, st.Seconds > 0 ? st.Seconds : 60); break;
            case "absentapp": { var h = FindAppWindow(st.Window!); if (h != IntPtr.Zero && Uia.ExistsContains(h, st.Text!)) throw new InvalidOperationException($"absentapp: '{st.Window}' shows '{st.Text}'"); break; }
            case "waitpage": await WaitPage(st.Text!, st.Seconds > 0 ? st.Seconds : 60); break;
            case "app": AppStep(st); break;
            case "hide": HideAllExcept(st.Keep); break;
            case "keys": PressKeys(st.Window!, st.Keys!, st.KeyDelayMs); break;
            default: throw new InvalidOperationException($"serve: Do '{st.Do}' is not served (wait, closebrowser, waitapp, absentapp, waitpage, app, hide, keys)");
        }
        if (st.Dwell > 0) await Task.Delay(TimeSpan.FromSeconds(st.Dwell));
    }

    static async Task WaitApp(string window, string text, double seconds)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(500))
        {
            Dog?.Check();
            var h = FindAppWindow(window);
            if (h != IntPtr.Zero && text.Split('|').Any(t => Uia.ExistsContains(h, t))) return;   // "a|b": either
        }
        throw new InvalidOperationException($"waitapp: '{window}' never showed '{text}' within {seconds:0} s");
    }

    static async Task WaitPage(string text, double seconds)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(300))
        {
            Dog?.Check();
            try { if ((await http.GetStringAsync("http://127.0.0.1:9222/json/list")).Contains("\"title\": \"" + text, StringComparison.OrdinalIgnoreCase)) return; }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        }
        throw new InvalidOperationException($"no browser page titled '{text}' within {seconds:0} s");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

    /// <summary>The app's window by title text (exact title first), minimised or not; zero when it has none (a tray app has no window).</summary>
    static IntPtr FindAppWindow(string text)
    {
        IntPtr exact = IntPtr.Zero, partial = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var t = new StringBuilder(512); GetWindowText(h, t, 512);
            var c = new StringBuilder(256); GetClassName(h, c, 256);
            if (c.ToString().StartsWith("CASCADIA") || (GetWindowLong(h, -20) & 0x80) != 0) return true;   // a terminal is never the app
            if (t.ToString() == text) exact = h; else if (partial == IntPtr.Zero && t.ToString().Contains(text, StringComparison.OrdinalIgnoreCase)) partial = h;
            return true;
        }, IntPtr.Zero);
        return exact != IntPtr.Zero ? exact : partial;
    }

    /// <summary>Key (with Ctrl when ctrl is not 0), a tap.</summary>
    static void Key(byte ctrl, byte vk)
    {
        if (ctrl != 0) keybd_event(ctrl, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero);
        if (ctrl != 0) keybd_event(ctrl, 0, 2, UIntPtr.Zero);
    }

    /// <summary>How many sampled pixels of a window rectangle are bright (x from the left edge, or from the right edge when rightAnchored): a crude "is this lit" check for a desktop app whose web view cannot be read.</summary>
    static int Bright(IntPtr h, int x, int y, int w, int ht, bool rightAnchored = false)
    {
        GetWindowRect(h, out var r);
        int left = (rightAnchored ? r.R : r.L) + x, top = r.T + y, n = 0;
        var dc = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(dc); var bmp = CreateCompatibleBitmap(dc, w, ht); var old = SelectObject(mem, bmp);
        BitBlt(mem, 0, 0, w, ht, dc, left, top, 0x00CC0020);                 // one copy of the rectangle; reading the pixels of the memory copy is fast, of the screen it is not
        for (int i = 0; i < w; i += 2) for (int j = 0; j < ht; j += 2) { uint c = GetPixel(mem, i, j); if ((c & 255) + ((c >> 8) & 255) + ((c >> 16) & 255) > 450) n++; }
        SelectObject(mem, old); DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, dc);
        return n;
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    static void ClickAt(IntPtr h, int dx, int dy)
    {
        GetWindowRect(h, out var r);
        int x = dx >= 0 ? r.L + dx : r.R + dx, y = dy >= 0 ? r.T + dy : r.B + dy;
        SetCursorPos(x, y); Thread.Sleep(150);
        mouse_event(0x02, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(60); mouse_event(0x04, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(300);
    }

    static void ToFront(IntPtr h)
    {
        ShowWindow(h, 9);
        keybd_event(0x7E, 0, 0, UIntPtr.Zero); SetForegroundWindow(h); keybd_event(0x7E, 0, 2, UIntPtr.Zero);
        for (int i = 0; i < 10 && GetForegroundWindow() != h; i++) Thread.Sleep(100);
        if (GetForegroundWindow() != h) throw new InvalidOperationException("app: could not bring the window to the front");
        Thread.Sleep(200);
    }

    /// <summary>Everything before a take, in this process (no PowerShell): start the app, put it where the script says, click inside it.</summary>
    static Dictionary<string, int> CodexChatsBefore = new();
    static Dictionary<string, int> Count(IEnumerable<string> names) => names.GroupBy(n => n).ToDictionary(g => g.Key, g => g.Count());

    static void AppStep(Step st)
    {
        var h = FindAppWindow(st.Window!);
        var cmd = st.Command!;
        if (cmd == "open")
        {
            if (h == IntPtr.Zero)
            {
                if (st.Url == null) throw new InvalidOperationException($"app: no window '{st.Window}' and no Url to start it with");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", st.Url) { UseShellExecute = false });
                for (int i = 0; i < 60 && h == IntPtr.Zero; i++) { Thread.Sleep(250); h = FindAppWindow(st.Window!); }
                if (h == IntPtr.Zero) throw new InvalidOperationException($"app: '{st.Window}' did not open within 15 s");
            }
            ToFront(h); return;
        }
        if (h == IntPtr.Zero) throw new InvalidOperationException($"app: no window '{st.Window}'");
        if (cmd.StartsWith("place:"))
        {
            var p = cmd[6..].Split(',').Select(int.Parse).ToArray();
            ShowWindow(h, 9); MoveWindow(h, p[0], p[1], p[2], p[3], true); Thread.Sleep(500); return;
        }
        ToFront(h);
        if (st.Window == "ChatGPT")
        {
            // the Codex desktop app (its window is titled ChatGPT): a new chat, the sidebar closed (it shows the account), and at the end only the chat the take made is archived
            if (cmd == "newsession")
            {
                if (!Uia.Exists(h, "New chat", 1500)) { Uia.Press(h, "Show sidebar", 1500); Thread.Sleep(600); }
                if (!Uia.Exists(h, "New chat", 20000)) throw new InvalidOperationException("app: the ChatGPT window shows no New chat button within 20 s");
                CodexChatsBefore = Count(Uia.Recents(h).Select(c => c.Item.Current.Name));
                Uia.Press(h, "New chat", 1000); Thread.Sleep(500);
                if (Uia.Press(h, "Hide sidebar", 1500)) { Thread.Sleep(400); Console.WriteLine("          sidebar closed"); }
                return;
            }
            if (cmd == "hidepanel") return;
            if (cmd == "deletesession")
            {
                // Not automated: the sidebar order is not reliably newest first, so the step could archive a chat the test did not make. The chats of the take stay; archive them by hand.
                Console.WriteLine("          the chat of this take is left in the Codex sidebar (archive it by hand)"); return;
            }
        }
        if (cmd.StartsWith("click:")) { var p = cmd[6..].Split(',').Select(int.Parse).ToArray(); ClickAt(h, p[0], p[1]); return; }
        if (cmd == "idle")
        {
            // done = the app shows neither "Stop" nor "Claude is responding", 4 s in a row, after a run was seen (the tree can drop a control for a moment between tool calls)
            double limit = st.Seconds > 0 ? st.Seconds : 120; var t0 = DateTime.UtcNow;
            bool Busy() => Uia.Exists(h, "Stop", 0) || Uia.Exists(h, "Claude is responding", 0) || Uia.ExistsContains(h, " tokens");
            bool seen = false;
            for (int quiet = 0; quiet < 16; )
            {
                if ((DateTime.UtcNow - t0).TotalSeconds > limit) throw new InvalidOperationException($"app: the assistant was still working after {limit:0} s");
                if (Environment.GetEnvironmentVariable("ARSHU_REC_DEBUG") == "1" && (int)((DateTime.UtcNow - t0).TotalMilliseconds / 250) % 4 == 0)
                    Console.WriteLine($"          idle? stop={Uia.Exists(h, "Stop", 0)} responding={Uia.Exists(h, "Claude is responding", 0)} finished={Uia.Exists(h, "Claude finished the response", 0)} seen={seen} quiet={quiet}");
                if (Busy()) { seen = true; quiet = 0; }
                else if (seen) quiet++;
                Thread.Sleep(250);
            }
            Console.WriteLine($"          assistant idle after {(DateTime.UtcNow - t0).TotalSeconds:0.0} s");
            return;
        }
        if (cmd == "newsession")
        {
            // Ctrl+N opens an empty session with the prompt box focused; a freshly started app shows its sidebar (the account, the old sessions): close it by its button
            GetWindowRect(h, out var nr); SetCursorPos((nr.L + nr.R) / 2, nr.T + (nr.B - nr.T) * 4 / 5);   // the mouse rests in the chat area, not on a button (the last take's delete leaves it on "More options")
            Key(0x11, 0x4E); Thread.Sleep(1000);
            if (Uia.Press(h, "Hide sidebar", 1500)) { Thread.Sleep(600); Console.WriteLine("          sidebar closed"); }
            return;
        }
        if (cmd == "hidepanel")
        {
            // once a session has started the app shows a side panel (Environment) on the right: the "Activity panel" button closes it
            if (Uia.Exists(h, "Environment", 1200) && Uia.Press(h, "Activity panel", 500)) { Thread.Sleep(600); Console.WriteLine("          side panel closed"); }
            return;
        }
        if (cmd == "deletesession")
        {
            // the title bar has "More options for <session>": its menu has Delete, the confirmation dialog a Delete button
            var opts = Uia.FindStartsWith(h, "More options for ", 3000) ?? throw new InvalidOperationException("app: no session to delete");
            Uia.Click(h, opts); Thread.Sleep(500);
            if (!Uia.Press(h, "Delete", 3000)) throw new InvalidOperationException("app: the session menu has no Delete");
            Thread.Sleep(600);
            if (!Uia.Press(h, "Delete", 3000)) throw new InvalidOperationException("app: the delete dialog did not appear");
            Thread.Sleep(900);
            Console.WriteLine("          session deleted");
            return;
        }
    }

    /// <summary>UI Automation of a desktop app: find a control by its accessible name, press it (invoke pattern, else a click at the middle of its rectangle).</summary>
    static class Uia
    {
        static System.Windows.Automation.AutomationElement? Find(IntPtr h, Func<string, bool> match, int waitMs)
        {
            var root = System.Windows.Automation.AutomationElement.FromHandle(h);
            for (int waited = 0; ; waited += 200)
            {
                foreach (System.Windows.Automation.AutomationElement e in root.FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
                {
                    string n; try { n = e.Current.Name; } catch { continue; }
                    if (n.Length > 0 && match(n) && !e.Current.IsOffscreen) return e;
                }
                if (waited >= waitMs) return null;
                Thread.Sleep(200);
            }
        }
        /// <summary>The Codex (ChatGPT) app's chats under "Recents", newest first: the list items, and the "Archive chat" button that follows each in the tree.</summary>
        public static List<(System.Windows.Automation.AutomationElement Item, System.Windows.Automation.AutomationElement? Archive)> Recents(IntPtr h)
        {
            var found = new List<(System.Windows.Automation.AutomationElement, System.Windows.Automation.AutomationElement?)>();
            bool inRecents = false;
            foreach (System.Windows.Automation.AutomationElement e in System.Windows.Automation.AutomationElement.FromHandle(h).FindAll(System.Windows.Automation.TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition))
            {
                string n; System.Windows.Automation.ControlType t; try { n = e.Current.Name; t = e.Current.ControlType; } catch { continue; }
                if (t == System.Windows.Automation.ControlType.Text && n == "Recents") { inRecents = true; continue; }
                if (!inRecents) continue;
                if (t == System.Windows.Automation.ControlType.Group && n == "Getting started") break;
                if (t == System.Windows.Automation.ControlType.ListItem) found.Add((e, null));
                else if (t == System.Windows.Automation.ControlType.Button && n == "Archive chat" && found.Count > 0 && found[^1].Item2 == null) found[^1] = (found[^1].Item1, e);
            }
            return found;
        }
        public static bool ExistsContains(IntPtr h, string part) => Find(h, n => n.Contains(part, StringComparison.Ordinal), 0) != null;
        public static bool Exists(IntPtr h, string name, int waitMs) => Find(h, n => n == name, waitMs) != null;
        public static System.Windows.Automation.AutomationElement? FindStartsWith(IntPtr h, string prefix, int waitMs) => Find(h, n => n.StartsWith(prefix, StringComparison.Ordinal), waitMs);
        public static bool Press(IntPtr h, string name, int waitMs)
        {
            var e = Find(h, n => n == name, waitMs); if (e == null) return false;
            Click(h, e); return true;
        }
        public static void Click(IntPtr h, System.Windows.Automation.AutomationElement e)
        {
            if (e.TryGetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern, out var pat)) { ((System.Windows.Automation.InvokePattern)pat).Invoke(); return; }
            var r = e.Current.BoundingRectangle;
            ToFront(h); SetCursorPos((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)); Thread.Sleep(120);
            mouse_event(0x02, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(60); mouse_event(0x04, 0, 0, 0, UIntPtr.Zero);
        }
    }

    internal static int[]? ParseRect(string text)
    {
        if (!text.StartsWith("rect:", StringComparison.Ordinal)) return null;
        var parts = text[5..].Split(',');
        return parts.Length == 4 && parts.All(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out _)) ? parts.Select(int.Parse).ToArray() : null;
    }

    /// <summary>Whether the entry holds this window: its title contains the text, or its centre is inside the rectangle.</summary>
    internal static bool Keeps(string entry, string title, int cx, int cy) =>
        ParseRect(entry) is { } r ? cx >= r[0] && cx < r[0] + r[2] && cy >= r[1] && cy < r[1] + r[3] : title.Contains(entry, StringComparison.OrdinalIgnoreCase);

    /// <summary>The visible application windows (titled, not cloaked, not tool windows, not the desktop or the taskbar) that are not minimised.</summary>
    static List<(IntPtr H, string Title, int Cx, int Cy)> AppWindows()
    {
        var list = new List<(IntPtr, string, int, int)>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            var title = new StringBuilder(512); GetWindowText(h, title, 512);
            var cls = new StringBuilder(256); GetClassName(h, cls, 256);
            if (title.Length == 0 || cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if ((GetWindowLong(h, -20) & 0x80) != 0) return true;                                      // WS_EX_TOOLWINDOW
            if (DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;    // DWMWA_CLOAKED
            GetWindowRect(h, out var rc);
            list.Add((h, title.ToString(), (rc.L + rc.R) / 2, (rc.T + rc.B) / 2));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Minimises every application window the keep entries do not hold; they come back at RestoreWindows.</summary>
    static void HideAllExcept(IReadOnlyList<string> keep)
    {
        foreach (var (h, title, cx, cy) in AppWindows())
        {
            if (keep.Any(k => Keeps(k, title, cx, cy))) { Console.WriteLine($"          kept:   {title}"); continue; }
            ShowWindow(h, 6);
            Hidden.Add(h);
            Console.WriteLine($"          hidden: {title}");
        }
        Thread.Sleep(1000);
    }

    static void RestoreWindows()
    {
        foreach (var h in Hidden) ShowWindow(h, 9);
        if (Hidden.Count > 0) Console.WriteLine($"  restored {Hidden.Count} window(s)");
        Hidden.Clear();
    }

    /// <summary>Brings the window to the front, or throws: keys are never typed into another window.</summary>
    static void Focus(string window)
    {
        var w = AppWindows().FirstOrDefault(x => Keeps(window, x.Title, x.Cx, x.Cy));
        if (w.H == IntPtr.Zero) throw new InvalidOperationException($"keys: no visible window for '{window}'");
        keybd_event(0x7E, 0, 0, UIntPtr.Zero);          // a tap on F15 lets this process take the foreground (never Alt: it opens a desktop app's menu bar and the typed letters pick menu items)
        SetForegroundWindow(w.H);
        keybd_event(0x7E, 0, 2, UIntPtr.Zero);
        for (int i = 0; i < 10 && GetForegroundWindow() != w.H; i++) Thread.Sleep(100);
        if (GetForegroundWindow() != w.H) throw new InvalidOperationException($"keys: could not bring '{w.Title}' to the front");
        Thread.Sleep(300);
    }

    static void PressKeys(string window, string keys, int delayMs)
    {
        Focus(window);
        foreach (var (named, ch, repeat) in ParseKeys(keys))
            for (int n = 0; n < repeat; n++)
            {
                byte vk; bool shift = false;
                if (named != null) vk = NamedKeys[named];
                else
                {
                    short scan = VkKeyScan(ch);
                    if (scan == -1) throw new InvalidOperationException($"keys: no key for '{ch}' on this keyboard layout");
                    vk = (byte)(scan & 0xFF); shift = (scan & 0x100) != 0;
                }
                if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
                keybd_event(vk, 0, 0, UIntPtr.Zero);
                keybd_event(vk, 0, 2, UIntPtr.Zero);
                if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
                Thread.Sleep(delayMs);
            }
    }

    // ---- reading the terminal: Windows Terminal's text through UI Automation (a short PowerShell, about a second a read) ---------------

    const string UiaScript = @"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Hwnd)
$el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Document)))
if (-not $el) { $el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, 'TermControl'))) }
if (-not $el) { [Console]::Error.WriteLine('no text element'); exit 1 }
$text = $el.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(-1)
$text.Substring([Math]::Max(0, $text.Length - 6000))
";

    static string ReadText(string window)
    {
        var w = AppWindows().FirstOrDefault(x => Keeps(window, x.Title, x.Cx, x.Cy));
        if (w.H == IntPtr.Zero) throw new InvalidOperationException($"no visible window for '{window}'");
        string script = $"$Hwnd = {w.H.ToInt64()}\n{UiaScript}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var read = Run("powershell", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}", utf8: true, timeoutMs: 30000);
        if (read.Code != 0) throw new InvalidOperationException($"cannot read the text of '{w.Title}': {read.Stderr.Trim()}");
        return read.Stdout;
    }

    static int CountText(string window, string text)
    {
        string all = ReadText(window);
        int n = 0, i = 0;
        while ((i = all.IndexOf(text, i, StringComparison.OrdinalIgnoreCase)) >= 0) { n++; i += text.Length; }
        return n;
    }

    /// <summary>Waits until the text is on screen; false when optional and it did not come, else throws with what was on screen.</summary>
    const int StallSeconds = 10;

    static bool WaitText(string window, string text, double seconds, bool optional)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        string last = "", before = "";
        var changed = DateTime.UtcNow;
        while (true)
        {
            // a window that is not there yet (the launcher is still opening its terminal) or has no text yet is not an error before the deadline
            try { last = ReadText(window); }
            catch (InvalidOperationException e) when (DateTime.UtcNow < end) { last = e.Message; Thread.Sleep(500); continue; }
            if (last.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
            Dog?.Check();
            // fail fast: a terminal that has stopped changing (the assistant finished or stopped without showing the text) will not show it
            // later; waiting out the whole limit only hides the failure
            if (last != before) { before = last; changed = DateTime.UtcNow; }
            bool stalled = !optional && last.Trim().Length > 0 && (DateTime.UtcNow - changed).TotalSeconds >= StallSeconds;
            if (stalled || DateTime.UtcNow >= end)
            {
                if (optional) return false;
                var tail = last.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(8);
                throw new InvalidOperationException($"'{text}' did not show in '{window}' {(stalled ? $"and the screen has not changed for {StallSeconds} s (it will not come)" : $"within {seconds:0} s")}. The screen ended with:\n  {string.Join("\n  ", tail)}");
            }
            Thread.Sleep(300);
        }
    }

    // ---- the guard: a screen that stopped changing, and a window that is not part of the recording ----------------------------------

    /// <summary>
    /// Watches the recording while the steps play. (1) Stall: the terminal's text and the browser's text (with its scroll position) are read every
    /// 2 s; when neither changed for StallSeconds the run stops with what the screen showed (a finished or stuck assistant never lets a fixed
    /// wait run on). (2) Foreign window: a window that is not one of the panes' own (a window the recorder hid that comes back, or any new
    /// window beyond the terminal and the browser the launch opens) pauses the steps until it is closed, so the user can act and talk to the
    /// assistant; the pause is reported, and the take is marked tainted because the picture holds that window for that time.
    /// </summary>
    sealed class Guard
    {
        readonly Script script; readonly Stopwatch clock;
        readonly HashSet<IntPtr> allowed = new(); HashSet<IntPtr> hiddenBefore = new(); int newAllowed;
        volatile bool armed; volatile string? foreign; volatile string? stalled; string terminalTail = "";
        readonly CancellationTokenSource stop = new(); Task loop = Task.CompletedTask;
        public readonly List<(double From, double To, string Title)> Pauses = new();

        public Guard(Script s, Stopwatch c) { script = s; clock = c; }
        public void Start() { loop = Task.Run(() => Loop(stop.Token)); }
        public async Task Stop() { stop.Cancel(); try { await loop; } catch (OperationCanceledException) { } }

        /// <summary>From now on every visible window not yet known is checked: the windows left after the hide are the kept ones, those the hide minimised are foreign if they come back.</summary>
        public void Arm()
        {
            foreach (var w in AppWindows()) allowed.Add(w.H);
            hiddenBefore = new HashSet<IntPtr>(Hidden);
            armed = true;
        }

        bool IsAllowed(IntPtr h)
        {
            if (allowed.Contains(h)) return true;
            if (hiddenBefore.Contains(h) || newAllowed >= script.Panes.Count) return false;
            newAllowed++; allowed.Add(h); return true;                                              // the terminal and the browser the launch opens
        }

        /// <summary>Called after every action and inside every wait: blocks while a foreign window is open, throws when the screen stalled.</summary>
        public void Check()
        {
            if (foreign != null)
            {
                string title = foreign; double from = clock.Elapsed.TotalSeconds;
                Console.WriteLine($"          PAUSED: the window '{title}' is open and is not part of the recording; close it to go on (the picture holds it meanwhile)");
                while (foreign != null) Thread.Sleep(500);
                Pauses.Add((from, clock.Elapsed.TotalSeconds, title));
                Console.WriteLine("          resumed");
            }
            if (stalled is { } m) throw new InvalidOperationException(m);
        }

        string? Signature()
        {
            var parts = new List<string>();
            foreach (var p in script.Panes)
            {
                try
                {
                    if (p.Kind == "screen" && p.Rect != null)
                    {
                        string t = ReadText("rect:" + string.Join(",", p.Rect));
                        terminalTail = string.Join("\n  ", t.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(8));
                        parts.Add(t);
                    }
                    else if (p.Kind == "cdp")
                    {
                        using var c = Cdp.Open(FindTarget(p).GetAwaiter().GetResult()).GetAwaiter().GetResult();
                        var res = c.Call("Runtime.evaluate", ("expression", "document.body ? (location.href + '|' + scrollY + '|' + document.body.innerText) : ''"), ("returnByValue", true)).GetAwaiter().GetResult();
                        if (res.TryGetProperty("result", out var rv) && rv.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String) parts.Add(v.GetString()!);
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or HttpRequestException or WebSocketException or OperationCanceledException or IOException) { }   // the pane is not there yet
            }
            return parts.Count == 0 ? null : string.Join("\u0001", parts);
        }

        async Task Loop(CancellationToken ct)
        {
            string last = ""; var changed = DateTime.UtcNow; var lastRead = DateTime.MinValue;
            while (!ct.IsCancellationRequested)
            {
                if (armed && script.StallGuard) foreign = AppWindows().Where(w => !IsAllowed(w.H)).Select(w => w.Title).FirstOrDefault();
                var now = DateTime.UtcNow;
                if (foreign != null) changed = now;
                else if ((now - lastRead).TotalSeconds >= 2)
                {
                    lastRead = now;
                    string? sig = await Task.Run(Signature);
                    if (sig == null || sig != last) { last = sig ?? ""; changed = DateTime.UtcNow; }
                    else if (script.StallGuard && (DateTime.UtcNow - changed).TotalSeconds >= StallSeconds)
                        stalled = $"nothing changed on the terminal or in the browser for {StallSeconds} s: the run is stuck or finished early. The terminal ended with:\n  {terminalTail}";
                }
                await Task.Delay(500, ct);
            }
        }
    }

    static Guard? Dog;

    /// <summary>After keys: Until (one more than before), then Expect (must be there), else the run stops with what the screen shows.</summary>
    static void AfterKeys(Step st, string window, int before)
    {
        if (st.Until != null)
        {
            var end = DateTime.UtcNow.AddSeconds(st.Seconds > 0 ? st.Seconds : 120);
            string seen = "";
            var moved = DateTime.UtcNow;
            while (CountText(window, st.Until) <= before)
            {
                Dog?.Check();
                string now = ReadText(window);
                if (now != seen) { seen = now; moved = DateTime.UtcNow; }
                if ((DateTime.UtcNow - moved).TotalSeconds >= StallSeconds) throw new InvalidOperationException($"'{st.Until}' did not come after the keys and the screen has not changed for {StallSeconds} s");
                if (DateTime.UtcNow >= end) throw new InvalidOperationException($"'{st.Until}' did not come after the keys within {(st.Seconds > 0 ? st.Seconds : 120)} s");
                Thread.Sleep(500);
            }
        }
        if (st.Expect != null) WaitText(window, st.Expect, 10, false);
    }

    /// <summary>The keys that move a numbered list's cursor from its current option to the one containing the text, then the select key.
    /// The options are the lines "1. text" / "❯ 2. text" above the last "Enter to select" on screen (or the last 30 lines when there is none).</summary>
    internal static string PickKeys(string screen, string text, string select)
    {
        var lines = screen.Replace("\r", "").Split('\n').ToList();
        int footer = lines.FindLastIndex(l => l.Contains("Enter to select", StringComparison.OrdinalIgnoreCase));
        if (footer < 0) footer = lines.Count;       // the review screen ("Ready to submit your answers?") has options but no footer line
        var option = new System.Text.RegularExpressions.Regex(@"^\s*(?<cur>[❯>›»]\s*)?(?:\[[ xX✓☒☐]\]\s*)?(?<n>\d+)\.\s");
        var options = new List<(int N, bool Cursor, string Line)>();
        for (int i = Math.Max(0, footer - 30); i < footer; i++)
        {
            var m = option.Match(lines[i]);
            if (m.Success) options.Add((int.Parse(m.Groups["n"].Value), m.Groups["cur"].Success, lines[i]));
        }
        int cursor = options.FindIndex(o => o.Cursor);
        if (cursor < 0) throw new InvalidOperationException("pick: the list shows no cursor (❯) on any option");
        int target = options.FindIndex(o => o.Line.Contains(text, StringComparison.OrdinalIgnoreCase));
        if (target < 0) throw new InvalidOperationException($"pick: no option contains '{text}'; the options are: {string.Join(" | ", options.Select(o => o.Line.Trim()))}");
        int delta = target - cursor;
        string moves = delta == 0 ? "" : delta > 0 ? "{Down*" + delta + "}" : "{Up*" + (-delta) + "}";
        return moves + "{" + select + "}";
    }

    static readonly System.Text.RegularExpressions.Regex CheckBoxOption = new(@"\d+\.\s+\[[ xX✓☒☐]\]");

    /// <summary>The first option line of the current question that contains one of the texts, else null.</summary>
    internal static string? PreferredOption(string screen, IReadOnlyList<string> prefer)
    {
        var lines = screen.Replace("\r", "").Split('\n').ToList();
        int footer = lines.FindLastIndex(l => l.Contains("Enter to select", StringComparison.OrdinalIgnoreCase));
        if (footer < 0) footer = lines.Count;
        foreach (string want in prefer)
            for (int i = Math.Max(0, footer - 30); i < footer; i++)
                if (System.Text.RegularExpressions.Regex.IsMatch(lines[i], @"^\s*[❯>›»]?\s*\d+\.\s") && lines[i].Contains(want, StringComparison.OrdinalIgnoreCase)) return want;
        return null;
    }

    /// <summary>Whether the current question's options are check boxes (several may be ticked): "1. [ ] Reader".</summary>
    internal static bool IsMultiSelect(string screen)
    {
        var lines = screen.Replace("\r", "").Split('\n').ToList();
        int footer = lines.FindLastIndex(l => l.Contains("Enter to select", StringComparison.OrdinalIgnoreCase));
        if (footer < 0) footer = lines.Count;
        for (int i = Math.Max(0, footer - 30); i < footer; i++) if (CheckBoxOption.IsMatch(lines[i])) return true;
        return false;
    }

    /// <summary>Answers an AskUserQuestion-style form as it appears: each question by the preferred option or its default, then Submit.</summary>
    static void AnswerForm(string window, IReadOnlyList<string> prefer, int delayMs, double seconds)
    {
        string screen = "";
        for (int round = 0; round < 12; round++)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                screen = ReadText(window);
                if (screen.Contains("Ready to submit", StringComparison.OrdinalIgnoreCase) || screen.Contains("Enter to select", StringComparison.OrdinalIgnoreCase)) break;
                if (DateTime.UtcNow >= end) throw new InvalidOperationException($"form: no question on screen within {seconds:0} s");
                Thread.Sleep(300);
            }
            string keys;
            if (screen.Contains("Ready to submit", StringComparison.OrdinalIgnoreCase))
            {
                keys = PickKeys(screen, "Submit answers", "Enter");
                Console.WriteLine($"          form: review screen, keys {keys}");
                PressKeys(window, keys, delayMs);
                return;
            }
            string? want = PreferredOption(screen, prefer);
            if (IsMultiSelect(screen)) keys = (want != null ? PickKeys(screen, want, "Space") : "") + "{Tab}";
            else keys = want != null ? PickKeys(screen, want, "Enter") : "{Enter}";
            Console.WriteLine($"          form: question, {(want != null ? "choosing '" + want + "'" : "default")}, keys {keys}");
            PressKeys(window, keys, delayMs);
            // wait for the screen to move on to the next question or the review
            var changeEnd = DateTime.UtcNow.AddSeconds(10);
            while (ReadText(window) == screen && DateTime.UtcNow < changeEnd) Thread.Sleep(300);
        }
        throw new InvalidOperationException("form: still asking after 12 questions");
    }

    static async Task Act(Script s, Step st, Func<Cdp, Task> act)
    {
        var pane = s.Panes.First(p => p.Name == st.Pane);
        using var c = await Cdp.Open(await WaitTarget(pane, 30));
        await act(c);
    }

    static void Ffmpeg(string args)
    {
        var (code, o) = Run("ffmpeg", args);
        if (code != 0) throw new InvalidOperationException($"ffmpeg {args}\n{o.Trim()}");
    }

    /// <summary>A finished process: its exit code and its two streams (Deconstruct gives the code and both streams joined).</summary>
    internal readonly record struct RunResult(int Code, string Stdout, string Stderr)
    {
        public void Deconstruct(out int code, out string output) { code = Code; output = Stdout + Stderr; }
    }

    /// <summary>Runs a program to its end (default limit 5 minutes). utf8 reads both streams as UTF-8 (the text of a terminal is not the console code page).</summary>
    internal static RunResult Run(string file, string args, string? cwd = null, bool utf8 = false, int timeoutMs = 300000)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args)
        {
            WorkingDirectory = cwd ?? "", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = utf8 ? Encoding.UTF8 : null, StandardErrorEncoding = utf8 ? Encoding.UTF8 : null,
        }) ?? throw new InvalidOperationException($"{file} did not start");
        var err = p.StandardError.ReadToEndAsync();
        var outText = p.StandardOutput.ReadToEndAsync();
        // the limit is on the process, not on its pipes: a program that keeps running and keeps its output open is killed at the limit
        if (!p.WaitForExit(timeoutMs)) { p.Kill(true); throw new InvalidOperationException($"{file} took over {Math.Max(1, timeoutMs / 1000)} s"); }
        p.WaitForExit();
        return new RunResult(p.ExitCode, outText.GetAwaiter().GetResult(), err.GetAwaiter().GetResult());
    }
}
