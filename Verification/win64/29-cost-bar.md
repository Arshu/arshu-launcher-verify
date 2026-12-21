# 29 The cost bar is in the browser and names the group

## What it does
Once the browser is up, the bar reads 'AI cost: Session $x.xx | Group <name> $y.yy' with the text keeping only its own 14 px from the right edge (no panel runs).

## Who gets it
Everyone who starts an Arshu session.

## Cost
The harness's own turns; the browser, the endpoint and the panel cost nothing.

## How to verify
1. Start the session, look at the foot of the browser.

## What must NOT happen
'unavailable', or the text shifted away from the edge with no panel.

## Evidence
- claude: [mp4](media/launcher-claude-cost.mp4) / [png](media/launcher-claude-cost.png)
- codex: [mp4](media/launcher-codex-cost.mp4) / [png](media/launcher-codex-cost.png)
- pi: [mp4](media/launcher-pi-cost.mp4) / [png](media/launcher-pi-cost.png)
- claudeapp: [mp4](media/launcher-claudeapp-cost.mp4) / [png](media/launcher-claudeapp-cost.png)
- codexapp: [mp4](media/launcher-codexapp-cost.mp4) / [png](media/launcher-codexapp-cost.png)

Recording: generated 2026-12-21 by runToolsLocal from CI/Scenarios.json (scenario C1): one film of the run, cut between the marks of the steps; only an agent whose every step passed is written.

## Automated check
runToolsLocal `--group cost --scenario C1`: the bar's text read in the page, the right padding 14 px.
