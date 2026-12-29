# arshu-launcher-verify — Active Testing with Arshu Launcher

<!-- disclaimer:start v=2 ai -->
> [!WARNING]
> **Fully vibe engineered and verified.** Written entirely with an AI coding assistant (Claude) and checked by [behaviour](https://launcher.arshucs.com/Verification/behaviour-report.html) and [structure](https://launcher.arshucs.com/Verification/structure-report.html) verification. No warranty ([0BSD](https://launcher.arshucs.com/license.html)): use at your own risk.
>
> **Verification index:** [Verification/README.md](Verification/README.md) lists what was verified; its screen recordings are being re-made.
>
> **Working today, not perfect.** Verified means it passed our checks on the dates shown; a check may be missing or wrong. [Verification report](https://launcher.arshucs.com/Verification/verification-report.html).
<!-- disclaimer:end -->

**Run test scenarios with your AI assistant and watch every step in real windows.** The Active Testing example for [Arshu Launcher](https://github.com/Arshu/ArshuLauncher).

**Website**: [launcherverify.arshucs.com](https://launcherverify.arshucs.com/), with what the skill does and how to get it.

**Verification index**: [of the skill itself](Verification/arshu-launcher-verify.md), and [of what it verified](Verification/README.md); the recordings are being re-made.

> **This repository is a showcase.** The skill and its scripts are shared on request: see [Get the skill](#get-the-skill).

## What the skill is for

Unit tests cannot check a launcher that moves windows and drives a browser. This skill runs each scenario in real terminals, measures the end state (session file, DevTools port, window positions) and keeps a recording.

## See it run

![A recording of the desktop: a terminal and the shared browser are placed side by side and the assistant starts](assets/verify-page.gif)

*The terminal moves aside, the assistant starts and the shared browser opens beside it.*

### 1. Open the test page

The assistant starts a local server and opens its page, which offers only the options the runner takes.


### 2. Choose what to test

Tick the harnesses (claude, codex, pi), then test groups or single scenarios. **Advanced** has retry failed, stop after failures, slow motion and no video. The command line under the list changes with every tick.


### 3. Press Run

You press Run, not the assistant. A page of its own opens for the run.


### 4. Watch it run

Each scenario opens real terminals and a browser on your desktop. The run page fills in as the steps arrive. Keep your hands off the mouse and keyboard while it runs.


### 5. Read the results

PASS, FAIL or NOT RUN per scenario, with time, screenshots and steps. NOT RUN (assistant missing or signed out) is never a pass.


### 6. Replay the recording

The run page plays the recording of the desktop.


### 7. Report and Verification index

Each run writes a report, and scenarios that pass with a recording go into the Verification index.


### 8. Run again

The runs table keeps each run, with **Re-run** for its failed and unfinished scenarios and **Delete** for its record.


## What a run checks

18 scenarios, each run once per ticked harness.

| Scenario | Group | What it verifies |
|---|---|---|
| H1 | harness | Launcher started from inside a harness |
| T1 | terminal | Launcher without a skill |
| T2 | terminal | Menu: the launcher's doctor |
| T3 | terminal | Menu: the launcher's install |
| T4 | terminal | Menu: the Arshu browser |
| T5 | terminal | A skill and its arguments on the command line |
| T6 | terminal | Layout: terminal below, browser above |
| T7 | terminal | Layout: terminal above, browser below |
| T8 | terminal | A session group: the cost bar names it |
| T9 | terminal | Usage: --help |
| T10 | terminal | A bad session group name is refused |
| T11 | terminal | An unknown option is refused |
| T12 | terminal | --skill without a name is refused |
| T13 | terminal | The doctor for one harness |
| H2 | harness | Another harness named inside a harness |
| H3 | desktop | A skill named inside a harness is refused |
| C1 | cost | The cost bar is in the browser and names the group |
| N1 | desktop | --newterminal opens a terminal of its own |

## Latest result

Run on Windows on 20 and 21 December 2026 in Claude Code, Claude Desktop, Codex, Codex Desktop and pi; see the [verification index](Verification/README.md). A scenario lists an assistant only when every step passed.

## What the skill does not do

It tests only the published Launcher on your machine, never changes the launcher or runner to pass a scenario, and publishes nothing.

## Get the skill

[Email to ask for access](mailto:srid68@gmail.com?subject=arshu-launcher-verify%20access): say which platform you run on and
what you would like to test. It needs Arshu Launcher, .NET 10, Node.js 20+ and at least one of Claude Code, Codex or pi,
signed in.

## The other examples

- **Active Browsing**: [arshu-hackernews](https://github.com/Arshu/arshu-hackernews)
- **Active Learning**: [Local AI Learning](https://github.com/Arshu/arshu-local-ai) and [Edge AI Learning](https://github.com/Arshu/arshu-edge-ai)

<!-- contributing:start v=1 ai -->
## Contributing

Free and open source under the [0BSD License](LICENSE).

**Code contributions are not accepted.** To suggest a change, fork the repository and open an issue with a link to your fork; report problems and ideas there too. A fork may be used as a reference (you are credited in the release notes) but is not merged. Unreviewed LLM-written contributions are not welcome. Issues are handled when time is available.
<!-- contributing:end -->

## License

This README and the recordings are under the [0BSD License](LICENSE) © 2026 Sridharan Srinivasan. The skill is shared on request.
