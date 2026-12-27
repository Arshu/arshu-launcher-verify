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
- claude: not published: it shows the account's AI cost
- codex: not published: it shows the account's AI cost
- pi: not published: it shows the account's AI cost
- claudeapp: not published: it shows the account's AI cost
- codexapp: not published: it shows the account's AI cost

Recording: generated 2026-12-21 by runToolsLocal from CI/Scenarios.json (scenario C1): one film of the run, cut between the marks of the steps; only an agent whose every step passed is written.

## Automated check
runToolsLocal `--group cost --scenario C1`: the bar's text read in the page, the right padding 14 px.
