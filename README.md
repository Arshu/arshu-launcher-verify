# arshu-launcher-verify — Active Testing with Arshu Launcher

<!-- disclaimer:start v=2 ai -->
> [!WARNING]
> **Fully vibe engineered and verified.** This software was written entirely with an AI coding assistant, Claude, and verified in two ways. [Behaviour Verification](https://launcher.arshucs.com/Verification/behaviour-report.html) is the screen recordings made with the [C# Launcher](https://launcher.arshucs.com), listed in the Verification Index, and the tests that apply. [Structure Verification](https://launcher.arshucs.com/Verification/structure-report.html) is the shape, proof and function shape checks against a backing Lean4 implementation. It comes with no warranty (see the [0BSD License](https://launcher.arshucs.com/license.html)): use it at your own risk.
>
> **Verification index:** [Verification/README.md](Verification/README.md) lists what was verified; its screen recordings are being re-made.
>
> **Working today, not perfect.** Verified here means it passed the checks we wrote, on the dates shown. A requirement or a check may be missing or wrong, so the honest claim is that it works as far as we know today; it will improve as issues are found. Read the [verification report](https://launcher.arshucs.com/Verification/verification-report.html).
>
> **Contributing:** code contributions are not accepted; see [Contributing](#contributing).
<!-- disclaimer:end -->

**Run test scenarios with your AI assistant and watch every step live, in real windows on your own desktop.** This is the
Active Testing example skill for [Arshu Launcher](https://github.com/Arshu/ArshuLauncher), which opens a terminal
(Claude Code, Codex or pi, or the Claude or Codex desktop app) and a shared browser side by side.

**Website**: [launcherverify.arshucs.com](https://launcherverify.arshucs.com/), with what the skill does and how to get it.

**Verification index**: [of the skill itself](Verification/arshu-launcher-verify.md), and [of what it verified](Verification/README.md); the recordings are being re-made.

> **The skill is a free download** and is in this repository: see [Get the skill](#get-the-skill).

## What the skill is for

A launcher that moves windows, starts assistants and drives a browser cannot be checked by unit tests alone: the result is
what you see on the desktop. This skill types each scenario into real terminals, measures the end state (the session file,
the DevTools port, the window positions, what each window shows) and keeps the recording as proof. You choose, the
assistant runs and reports, and neither of you has to take a pass on trust.

## See it run

![Asking the assistant to open the verify page, which it fills in with the cost group and stops before Run](assets/verify-page.gif)

*The assistant opens the verify page in the shared browser and ticks the cost group. The command line is filled in and **Run** is left for you to press. The run itself is not shown yet.*

### 1. Open the test page

The assistant starts a small local server and opens its page in the shared browser. The page builds the runner's command line from the runner's own option list, so it cannot offer an option the runner does not take.


### 2. Choose what to test

Tick the harnesses (claude, codex, pi), then test groups or single scenarios. **Advanced** has retry failed, stop after failures, slow motion and no video. The command line under the list changes with every tick.


### 3. Press Run

You press Run, not the assistant. A page of its own opens for the run.


### 4. Watch it run

Each scenario opens real terminals and a browser on your desktop. The run page fills in as the steps arrive. Keep your hands off the mouse and keyboard while it runs.


### 5. Read the results

PASS, FAIL and NOT RUN per scenario, the time taken, screenshots and the live steps. NOT RUN (a harness missing or not signed in) is never counted as a pass.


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

The scenarios were run again on 20 and 21 December 2026, on Windows, in Claude Code, Claude Desktop, Codex, Codex Desktop and pi.
Their pages and recordings are in the [verification index](Verification/README.md): a scenario lists an assistant only when every
step passed. Some scenarios do not apply to the two desktop apps.

Arshu Launcher's own [verification index](https://github.com/Arshu/ArshuLauncher/blob/main/Verification/README.md) covers
the launcher's own reports.

## What the skill does not do

It tests the published Launcher on this machine only, one run at a time. It does not test other tools or other machines,
never changes the launcher or the runner to make a scenario pass, and publishes nothing by itself.

## Get the skill

It needs Windows, .NET 10, Node.js 20+ and Claude Code, Codex or pi, signed in. In an empty folder, in PowerShell:

```
irm https://raw.githubusercontent.com/Arshu/arshu-launcher-verify/main/runArshuLauncherVerify.cs -OutFile runArshuLauncherVerify.cs; dotnet run runArshuLauncherVerify.cs
```

It puts everything in `AIWork` in your user folder (pass `codex` or `pi` to use that assistant). From a clone, double-click
`runArshuLauncherVerify.bat`. To run the two steps yourself instead:

```
iwr https://raw.githubusercontent.com/Arshu/ArshuLauncher/main/csharp/Tools/ArshuLauncher/runArshuLauncher.cs -OutFile runArshuLauncher.cs
dotnet run runArshuLauncher.cs -- --harness claude --skill arshu-launcher-verify --newterminal
```

The launcher downloads the skill from `skills/arshu-launcher-verify/` here and checks every file. The scenarios open real terminals and a
browser on your desktop and use your assistant's tokens: keep your hands off the mouse and keyboard while one runs. The files in `skills/`
are generated; issues are welcome, edits to them are not taken.

## The other two examples

- **Active Browsing** — [arshu-hackernews](https://github.com/Arshu/arshu-hackernews): browse a site together; the page gets
  new options as you read.
- **Active Learning** — [local-ai-learning](https://github.com/Arshu/LocalAI): a hands-on lesson the assistant
  teaches and checks on your own machine.

<!-- contributing:start v=1 ai -->
## Contributing

This is a free and open source project under the [0BSD License](LICENSE). You are free to use, share and change it, even in a paid service.

**Code contributions are not accepted.** Only the maintainer changes this repository.

If you want to change something:

1. **Fork** the repository and make the change in your fork.
2. Open an issue in this repository with a link to your fork, so others can find it. You can also use an issue to suggest a feature or report a problem.

Your fork may be used as a reference when the maintainer works on the issue (you will be credited in the release notes), but it will not be merged as it is. Contributions written by an LLM without your own review are not welcome.

Issues for bug fixes and fine-tuning are handled when time is available, so please be patient.
<!-- contributing:end -->

## License

The skill, this README and the recordings are under the [0BSD License](LICENSE) © 2026 Sridharan Srinivasan.
