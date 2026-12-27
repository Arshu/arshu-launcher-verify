#:property PublishAot=false
// Arshu Launcher, launcher verify: downloads the launcher's source file into ~/AIWork and starts it on the arshu-launcher-verify
// skill (the launcher downloads the skill itself), with a terminal and a shared browser side by side.
//   dotnet run runArshuLauncherVerify.cs -- [claude|codex|pi] [--setup-only]
// (or runArshuLauncherVerify .bat / .sh / .command). VERIFY_HARNESS names the assistant too, VERIFY_DIR another folder than ~/AIWork.
// Needs your assistant installed and signed in, .NET 10+, Chrome or Edge, and Node.js 20+. Nothing else is installed.
using System.Diagnostics;

const string Launcher = "https://raw.githubusercontent.com/Arshu/ArshuLauncher/main";

bool setupOnly = args.Contains("--setup-only");
string harness = args.FirstOrDefault(a => !a.StartsWith("--")) ?? Environment.GetEnvironmentVariable("VERIFY_HARNESS") ?? "claude";
string dir = Environment.GetEnvironmentVariable("VERIFY_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AIWork");
Directory.CreateDirectory(dir);

using (var web = new HttpClient())
{
    try { File.WriteAllBytes(Path.Combine(dir, "runArshuLauncher.cs"), await web.GetByteArrayAsync($"{Launcher}/csharp/Tools/ArshuLauncher/runArshuLauncher.cs")); }
    catch (HttpRequestException e) { Console.Error.WriteLine("the download failed: " + e.Message); return 1; }
}
Console.WriteLine("Folder: " + dir);
if (setupOnly) return 0;

var run = new ProcessStartInfo("dotnet") { WorkingDirectory = dir };
foreach (string a in new[] { "run", "runArshuLauncher.cs", "--", "--harness", harness, "--skill", "arshu-launcher-verify" }) run.ArgumentList.Add(a);
// Run from inside an assistant session (or any program whose input is no console) the launcher refuses --skill: open a terminal of its own.
if (InsideAssistant()) run.ArgumentList.Add("--newterminal");
using var launched = Process.Start(run)!;
launched.WaitForExit();
return launched.ExitCode;

// The assistant is recognised as the launcher does: Claude Code and pi mark their children, any harness shows in the parent processes.
static bool InsideAssistant()
{
    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDECODE")) || Environment.GetEnvironmentVariable("PI_CODING_AGENT") == "true" || Console.IsInputRedirected) return true;
    bool windows = OperatingSystem.IsWindows();
    string walk = windows
        ? $"$p={Environment.ProcessId}; for($i=0; $p -and $i -lt 32; $i++) {{ $x=Get-CimInstance Win32_Process -Filter \"ProcessId=$p\"; if(-not $x){{break}}; $x.Name; $p=$x.ParentProcessId }}"
        : $"p={Environment.ProcessId}; n=0; while [ \"${{p:-0}}\" -gt 1 ] && [ $n -lt 32 ]; do ps -o comm= -p \"$p\"; p=$(ps -o ppid= -p \"$p\" | tr -d ' '); n=$((n+1)); done";
    var info = new ProcessStartInfo(windows ? "powershell" : "sh") { RedirectStandardOutput = true };
    foreach (string a in windows ? new[] { "-NoProfile", "-Command", walk } : new[] { "-c", walk }) info.ArgumentList.Add(a);
    using var p = Process.Start(info)!;
    var names = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    p.WaitForExit();
    return names.Any(n => Path.GetFileNameWithoutExtension(n) is "claude" or "codex" or "pi");
}
