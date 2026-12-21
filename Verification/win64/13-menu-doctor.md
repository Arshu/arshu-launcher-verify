# 13 Menu: the launcher's doctor

## What it does
From the launcher's list of choices the person picks `arshu-launcher-doctor` (claude: the entry is chosen in its menu; codex and pi: its name is typed). The assistant runs the launcher's doctor and reports every check with the fix for each problem. The doctor only reports: nothing is installed, started or changed.

## Who gets it
Everyone; the launcher's own troubleshooting skill.

## Cost
One assistant turn that runs the doctor and writes its report; the doctor itself costs nothing.

## How to verify
1. Make sure `DefaultSkill` is empty in `runArshuLauncher.json` (the launcher writes the last `--skill` you used there).
2. Run `dotnet run csharp/Tools/ArshuLauncher/runArshuLauncher.cs -- --harness <claude|codex|pi>` in a terminal opened in the clone and wait for the list of choices.
3. Choose `arshu-launcher-doctor`.
4. Expect a report of the checks (terminal, browser, Node.js, Playwright, port 9222) with a fix for each problem, and no change to the machine.

## What must NOT happen
Nothing is installed or changed; the assistant does not close or kill a browser.

## Evidence
- claude: [types](media/launcher-claude-02-types.gif) / [opens](media/launcher-claude-02-opens.gif) / [menu](media/launcher-claude-02-menu.gif) / [doctor](media/launcher-claude-02-doctor.gif) / [mp4](media/launcher-claude-02.mp4) / [png](media/launcher-claude-02.png)
- codex: [types](media/launcher-codex-02-types.gif) / [opens](media/launcher-codex-02-opens.gif) / [menu](media/launcher-codex-02-menu.gif) / [doctor](media/launcher-codex-02-doctor.gif) / [mp4](media/launcher-codex-02.mp4) / [png](media/launcher-codex-02.png)
- pi: [types](media/launcher-pi-02-types.gif) / [opens](media/launcher-pi-02-opens.gif) / [menu](media/launcher-pi-02-menu.gif) / [doctor](media/launcher-pi-02-doctor.gif) / [mp4](media/launcher-pi-02.mp4) / [png](media/launcher-pi-02.png)
- claudeapp: [types](media/launcher-claudeapp-02-types.gif) / [opens](media/launcher-claudeapp-02-opens.gif) / [menu](media/launcher-claudeapp-02-menu.gif) / [doctor](media/launcher-claudeapp-02-doctor.gif) / [mp4](media/launcher-claudeapp-02.mp4) / [png](media/launcher-claudeapp-02.png)
- codexapp: [types](media/launcher-codexapp-02-types.gif) / [opens](media/launcher-codexapp-02-opens.gif) / [menu](media/launcher-codexapp-02-menu.gif) / [doctor](media/launcher-codexapp-02-doctor.gif) / [mp4](media/launcher-codexapp-02.mp4) / [png](media/launcher-codexapp-02.png)

Recording: generated 2026-12-21 by runToolsLocal from CI/Scenarios.json (scenario T2): one film of the run, cut between the marks of the steps; only an agent whose every step passed is written.

## Automated check
runToolsLocal `--tool launcher --variant published --scenario T2`: the layout, the session file, the menu entry chosen by its name, the assistant's reply written and quiet for 10 s (its wording is not asserted).
