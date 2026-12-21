# 28 --newterminal opens a terminal of its own

## What it does
From a plain terminal, with --newterminal the tool opens a second terminal for the harness beside the browser; the plain terminal stays.

## Who gets it
Everyone who starts an Arshu session.

## Cost
The harness's own turns; the browser, the endpoint and the panel cost nothing.

## How to verify
1. Run the tool with --newterminal.

## What must NOT happen
The harness starting in the plain terminal.

## Evidence
- claude: [mp4](media/launcher-claude-16.mp4) / [png](media/launcher-claude-16.png)
- codex: [mp4](media/launcher-codex-16.mp4) / [png](media/launcher-codex-16.png)
- pi: [mp4](media/launcher-pi-16.mp4) / [png](media/launcher-pi-16.png)
- claudeapp: [mp4](media/launcher-claudeapp-16.mp4) / [png](media/launcher-claudeapp-16.png)
- codexapp: [mp4](media/launcher-codexapp-16.mp4) / [png](media/launcher-codexapp-16.png)

Recording: generated 2026-12-21 by runToolsLocal from CI/Scenarios.json (scenario N1): one film of the run, cut between the marks of the steps; only an agent whose every step passed is written.

## Automated check
runToolsLocal `--tool launcher --variant ast --scenario N1`: session file, a new terminal showing the harness's screen, placement of that terminal, both drawn.
