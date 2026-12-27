#:property PublishAot=false
#:property JsonSerializerIsReflectionEnabledByDefault=true
// For the author of this repository: prepares the folder the recordings are made in, and copies them into what GitHub and the website show.
//   runPublish.bat --setup          the work folder of runPublish.json: the published launcher, the skill and a copy of Verification/
//   runPublish.bat [--force]        after Record Walkthrough and Record Verification: copies what is new
// The website gif gets the walkthrough part named in runPublish.json. Verification/ gets the files the runner wrote in the work folder.
// Every run records the screen again, so bytes always differ: a recording is taken only when its picture changed (gif compare,
// runPublish.json), a page only when its text changed beside the dates. Nothing is deleted, committed or pushed. Needs ffmpeg and ffprobe.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
string repo = Here();
var config = JsonNode.Parse(File.ReadAllText(Path.Combine(repo, "runPublish.json")))!;
string work = Path.GetFullPath(Path.Combine(repo, (string)config["work"]!));
int samples = (int)config["gifCompare"]!["samples"]!;
double threshold = (double)config["gifCompare"]!["threshold"]!;
bool force = args.Length == 1 && args[0] == "--force";
if (args.Length == 1 && args[0] == "--setup") return Setup();
if (args.Length > 0 && !force) return Stop("usage: runPublish [--setup | --force]");

string os = OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osxarm64" : "linux64";
string walk = Path.Combine(work, "ArshuCaptures", "lv-walkthrough"), run = Path.Combine(work, "Verification"), target = Path.Combine(repo, "Verification");

// ---- everything is checked before anything is written ----
if (!File.Exists(Path.Combine(walk, "results.json"))) return Stop($"no walkthrough in {walk}");
var walked = JsonNode.Parse(File.ReadAllText(Path.Combine(walk, "results.json")))!.AsArray().Select(n => n!.AsObject()).ToList();
if (walked.Any(r => (string)r["result"]! != "pass")) return Stop("the walkthrough has parts that did not pass");
string part = (string)config["website"]!["part"]!;
string fresh = Path.Combine(walk, os, "media", part + ".gif");
if (!File.Exists(fresh)) return Stop($"the walkthrough has no recording {part}");
string timings = Path.Combine(run, os, "timings.json"), published = Path.Combine(target, os, "timings.json");
if (!File.Exists(timings)) return Stop($"no verification in {run} (run --setup, then Record Verification)");
JsonObject now = JsonNode.Parse(File.ReadAllText(timings))!.AsObject();
JsonObject before = File.Exists(published) ? JsonNode.Parse(File.ReadAllText(published))!.AsObject() : new JsonObject();
var lost = before.Select(h => h.Key).Where(h => now[h] is null).ToList();
if (lost.Count > 0) return Stop($"the work folder has no results for {string.Join(", ", lost)}: it was not seeded from Verification/ (--setup)");
var failed = now.SelectMany(h => h.Value!.AsObject().Where(s => !(bool)s.Value!["pass"]!).Select(s => $"{h.Key} {s.Key}")).ToList();
if (failed.Count > 0) return Stop("these scenarios did not pass: " + string.Join(", ", failed));
var leaks = Directory.GetFiles(run, "*.md", SearchOption.AllDirectories).Where(f => Regex.IsMatch(File.ReadAllText(f), @"\b[A-Za-z]:\\Users\\|/Users/[a-z]|/home/[a-z]")).ToList();
if (leaks.Count > 0) return Stop("a user folder is written in: " + string.Join(", ", leaks));

// ---- what is new: recordings by their picture, a film or still picture with the gifs of its scenario, text beside its dates ----
var written = new List<string>();
var files = Directory.GetFiles(run, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(run, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
var changed = new HashSet<string>();   // "<harness>-<scenario>" of the gifs taken
foreach (string rel in files.Where(f => f.EndsWith(".gif")))
{
    string from = Path.Combine(run, rel), to = Path.Combine(target, rel);
    if (File.Exists(to) && !force && (Same(from, to) || Alike(to, from))) continue;
    Copy(from, to);
    changed.Add(Regex.Match(rel, @"^(.*-\d\d)-").Groups[1].Value);
}
foreach (string rel in files.Where(f => !f.EndsWith(".gif")))
{
    string from = Path.Combine(run, rel), to = Path.Combine(target, rel);
    if (File.Exists(to) && Same(from, to)) continue;
    if (File.Exists(to) && !force)
    {
        if (rel.EndsWith(".mp4") || rel.EndsWith(".png")) { if (!changed.Contains(rel[..rel.LastIndexOf('.')])) continue; }
        else if (Undated(from) == Undated(to)) continue;
    }
    Copy(from, to);
    if (rel.EndsWith(".md")) File.WriteAllText(to, Public(File.ReadAllText(to)));
}

// ---- the website gif and the words beside it ----
string asset = Path.Combine(repo, (string)config["website"]!["gif"]!);
if (force || !File.Exists(asset) || !Alike(asset, fresh)) { Copy(fresh, asset); }
var gif = File.ReadAllBytes(asset);
string caption = $"{config["website"]!["caption"]} ({Seconds(asset)} s, {Mb(gif.Length)})";
string alt = (string)config["website"]!["alt"]!;
string gifPath = Regex.Escape((string)config["website"]!["gif"]!);
Rewrite(Path.Combine(repo, "index.html"), $@"(src=""{gifPath}"" alt="")[^""]*", m => m.Groups[1].Value + alt);
Rewrite(Path.Combine(repo, "index.html"), $@"(<p class=""note"">)[^\n]*?(</p>\s*<p><img src=""{gifPath}"")", m => m.Groups[1].Value + caption + m.Groups[2].Value);

// ---- the sizes and times, under their own markers in the index the runner writes ----
var media = Directory.GetFiles(Path.Combine(target, os, "media")).Where(f => !Regex.IsMatch(Path.GetFileName(f), "-cost\\.")).ToList();
long Sum(string kind) => media.Where(f => f.EndsWith(kind)).Sum(f => new FileInfo(f).Length);
double run_s = JsonNode.Parse(File.ReadAllText(published))!.AsObject().Sum(h => h.Value!.AsObject().Sum(s => (double)s.Value!["seconds"]!));
string block = $"<!-- publish:start -->\n## Recordings\n\n{os}: {media.Count(f => f.EndsWith(".gif"))} GIFs ({Mb(Sum(".gif"))}) and {media.Count(f => f.EndsWith(".mp4"))} MP4s ({Mb(Sum(".mp4"))}). " +
    $"The scenarios took {(int)run_s / 60} min {(int)run_s % 60} s, all harnesses together.\n<!-- publish:end -->";
string index = Path.Combine(target, "README.md"), text = Lf(index);
string next = Regex.IsMatch(text, "<!-- publish:start -->") ? Regex.Replace(text, @"<!-- publish:start -->[\s\S]*?<!-- publish:end -->", block) : text.TrimEnd('\n') + "\n\n" + block + "\n";
Write(index, next);

Console.WriteLine(written.Count == 0 ? "nothing new: the published recordings and pages stay as they are"
    : $"{written.Count} file(s) written. Look at the recordings and `git diff` before you commit.");
return 0;

// ------------------------------------------------------------------------------------------------------------------------------------
int Setup()
{
    Directory.CreateDirectory(work);
    Download("https://raw.githubusercontent.com/Arshu/ArshuLauncher/main/csharp/Tools/ArshuLauncher/runArshuLauncher.cs", Path.Combine(work, "runArshuLauncher.cs"));
    string name = "arshu-launcher-verify";
    {
        string from = Path.Combine(repo, "skills", name), to = Path.Combine(work, "skills", name);
        if (Directory.Exists(to)) Directory.Delete(to, true);
        CopyTree(from, to);
    }
    string seed = Path.Combine(work, "Verification");
    if (Directory.Exists(seed)) Directory.Delete(seed, true);
    CopyTree(Path.Combine(repo, "Verification"), seed);
    Console.WriteLine($"ready: {work}\nThere: start the launcher on this skill, then press Record Walkthrough and Record Verification.\n" +
        $"  dotnet run runArshuLauncher.cs -- --harness claude --skill arshu-launcher-verify --newterminal");
    return 0;
}
static void CopyTree(string from, string to)
{
    foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
    {
        string t = Path.Combine(to, Path.GetRelativePath(from, f));
        Directory.CreateDirectory(Path.GetDirectoryName(t)!);
        File.Copy(f, t, true);
    }
}
static void Download(string url, string to)
{
    using var http = new HttpClient();
    File.WriteAllBytes(to, http.GetByteArrayAsync(url).GetAwaiter().GetResult());
}

int Stop(string why) { Console.Error.WriteLine("nothing was changed: " + why); return 1; }
static string Lf(string path) => File.ReadAllText(path).Replace("\r\n", "\n");
// the cost recordings are git-ignored (they show the account's AI cost): a page must not link to them
static string Public(string text) => Regex.Replace(text, @"\[mp4\]\(media/launcher-\w+-cost\.mp4\) / \[png\]\(media/launcher-\w+-cost\.png\)", "not published: it shows the account's AI cost");
static string Undated(string path) => Regex.Replace(Regex.Replace(Public(Lf(path)), @"<!-- publish:start -->[\s\S]*?<!-- publish:end -->|\d{4}-\d\d-\d\d", ""), @"\n+$", "");
static bool Same(string a, string b) => File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
static string Mb(long bytes) => bytes >= 1_000_000 ? (bytes / 1e6).ToString("0.0", CultureInfo.InvariantCulture) + " MB" : (bytes / 1000) + " KB";

void Copy(string from, string to)
{
    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
    File.Copy(from, to, true);
    written.Add(to);
}
// written only when the text differs; a file that has Windows line endings keeps them
void Write(string path, string text)
{
    if (Lf(path) == text) return;
    File.WriteAllText(path, File.ReadAllText(path).Contains("\r\n") ? text.Replace("\n", "\r\n") : text);
    written.Add(path);
}
void Rewrite(string path, string pattern, MatchEvaluator into)
{
    string text = Lf(path);
    if (!Regex.IsMatch(text, pattern)) Console.WriteLine($"warning: {Path.GetFileName(path)} has no place matching {pattern}");
    Write(path, Regex.Replace(text, pattern, into));
}

static byte[] Output(string file, params string[] arguments)
{
    var info = new ProcessStartInfo(file) { RedirectStandardOutput = true };
    foreach (string a in arguments) info.ArgumentList.Add(a);
    using var p = Process.Start(info)!;
    var bytes = new MemoryStream();
    p.StandardOutput.BaseStream.CopyTo(bytes);
    p.WaitForExit();
    if (p.ExitCode != 0) throw new InvalidOperationException($"{file} failed on {arguments[^1]}");
    return bytes.ToArray();
}

static string Seconds(string path) => Math.Round(double.Parse(Encoding.ASCII.GetString(Output("ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path)).Trim(), CultureInfo.InvariantCulture))
    .ToString(CultureInfo.InvariantCulture);

// gif compare: the rule of runPublish.json
bool Alike(string a, string b)
{
    static (int, int) Size(string p) { var d = File.ReadAllBytes(p); return (d[6] | d[7] << 8, d[8] | d[9] << 8); }
    if (Size(a) != Size(b)) return false;
    const int frame = 96 * 54;
    byte[] Frames(string p) => Output("ffmpeg", "-v", "error", "-i", p, "-vf", "scale=96:54:flags=area,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-");
    byte[] x = Frames(a), y = Frames(b);
    int nx = x.Length / frame, ny = y.Length / frame, k = Math.Min(samples, Math.Min(nx, ny));
    if (k < 1) return false;
    double sum = 0;
    for (int i = 0; i < k; i++)
    {
        int ix = k == 1 ? 0 : i * (nx - 1) / (k - 1), iy = k == 1 ? 0 : i * (ny - 1) / (k - 1);
        long d = 0;
        for (int j = 0; j < frame; j++) d += Math.Abs(x[ix * frame + j] - y[iy * frame + j]);
        sum += (double)d / frame;
    }
    return sum / k < threshold;
}
