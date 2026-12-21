# 25 The doctor for one harness

## What it does
The person asks the doctor about one harness. It lists each prerequisite as `[ok]`, `[missing]` or `[optional]`, names the harness's skills folder, and ends without opening a terminal, a browser or a harness.

## Who gets it
Anyone setting the launcher up or troubleshooting it.

## Cost
None: the launcher stops before it starts anything.

## How to verify
1. Open a terminal in the clone.
2. Run `dotnet run csharp/Tools/ArshuLauncher/runArshuLauncher.cs -- --doctor --harness <claude|codex|pi>`.
3. Expect a list of `[ok]` lines, among them `<harness> on PATH`.

## What must NOT happen
No window opens; nothing is installed.

## Evidence
- claude: [types](media/launcher-claude-13-types.gif) / [output](media/launcher-claude-13-output.gif) / [mp4](media/launcher-claude-13.mp4) / [png](media/launcher-claude-13.png)
- codex: [types](media/launcher-codex-13-types.gif) / [output](media/launcher-codex-13-output.gif) / [mp4](media/launcher-codex-13.mp4) / [png](media/launcher-codex-13.png)
- pi: [types](media/launcher-pi-13-types.gif) / [output](media/launcher-pi-13-output.gif) / [mp4](media/launcher-pi-13.mp4) / [png](media/launcher-pi-13.png)
- claudeapp: [types](media/launcher-claudeapp-13-types.gif) / [output](media/launcher-claudeapp-13-output.gif) / [mp4](media/launcher-claudeapp-13.mp4) / [png](media/launcher-claudeapp-13.png)
- codexapp: [types](media/launcher-codexapp-13-types.gif) / [output](media/launcher-codexapp-13-output.gif) / [mp4](media/launcher-codexapp-13.mp4) / [png](media/launcher-codexapp-13.png)

Recording: generated 2026-12-21 by runToolsLocal from CI/Scenarios.json (scenario T13): one film of the run, cut between the marks of the steps; only an agent whose every step passed is written.

## Automated check
runToolsLocal `--tool launcher --variant published --scenario T13`: the command typed in a plain terminal; the terminal shows the expected text (that nothing starts is read from the screenshot and the film, not asserted).
