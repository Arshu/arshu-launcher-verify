# joint-launcher-verify — Active Testing with Arshu Launcher

<!-- disclaimer:start v=2 ai -->
> [!WARNING]
> **Fully vibe engineered and verified.** This software was written entirely with an AI coding assistant, Claude, and verified in two ways. [Behaviour Verification](https://launcher.arshucs.com/Verification/behaviour-report.html) is the screen recordings made with the [C# Launcher](https://launcher.arshucs.com), listed in the Verification Index, and the tests that apply. [Structure Verification](https://launcher.arshucs.com/Verification/structure-report.html) is the shape, proof and function shape checks against a backing Lean4 implementation. It comes with no warranty (see the [MIT License](https://launcher.arshucs.com/license.html)): use it at your own risk.
>
> **Verification index:** [Verification/README.md](Verification/README.md) lists what was verified and its screen recordings.
>
> **Working today, not perfect.** Verified here means it passed the checks we wrote, on the dates shown. A requirement or a check may be missing or wrong, so the honest claim is that it works as far as we know today; it will improve as issues are found. Read the [verification report](https://launcher.arshucs.com/Verification/verification-report.html).
>
> **Contributing:** code contributions are not accepted; see [Contributing](#contributing).
<!-- disclaimer:end -->

**Run test scenarios with your AI assistant and watch every step live, in real windows on your own desktop.** This is the
Active Testing example skill for [Arshu Launcher](https://github.com/Arshu/ArshuLauncher), which opens a terminal
(Claude Code, Codex or pi) and a shared browser side by side.

**Verification index**: [of the skill itself](Verification/joint-launcher-verify.md), and [of what it verified](Verification/README.md), with a recording of each scenario.

> **This repository is a showcase.** The skill and its scripts are not published here:
> [ask for them by email](mailto:srid68@gmail.com?subject=joint-launcher-verify%20access).

## What the skill is for

A launcher that moves windows, starts assistants and drives a browser cannot be checked by unit tests alone: the result is
what you see on the desktop. This skill types each scenario into real terminals, measures the end state (the session file,
the DevTools port, the window positions, what each window shows) and keeps the recording as proof. You choose, the
assistant runs and reports, and neither of you has to take a pass on trust.

## See it run

### 1. Open the test page

The assistant starts a small local server and opens its page in the shared browser. The page builds the runner's command line from the runner's own option list, so it cannot offer an option the runner does not take.

![1. Open the test page](media/tutorial/00-open-test-page.gif)

### 2. Choose what to test

Tick the harnesses (claude, codex, pi), then test groups or single scenarios. **Advanced** has retry failed, stop after failures, slow motion and no video. The command line under the list changes with every tick.

![2. Choose what to test](media/tutorial/01-choose-tests.gif)

### 3. Press Run

You press Run, not the assistant. A page of its own opens for the run.

![3. Press Run](media/tutorial/02-press-run.gif)

### 4. Watch it run

Each scenario opens real terminals and a browser on your desktop. The run page fills in as the steps arrive. Keep your hands off the mouse and keyboard while it runs.

![4. Watch it run](media/tutorial/03-watch-the-run.gif)

### 5. Read the results

PASS, FAIL and NOT RUN per scenario, the time taken, screenshots and the live steps. NOT RUN (a harness missing or not signed in) is never counted as a pass.

![5. Read the results](media/tutorial/04-results.gif)

### 6. Replay the recording

The run page plays the recording of the desktop.

![6. Replay the recording](media/tutorial/05-scenario-recording.gif)

### 7. Report and Verification index

Each run writes a report, and scenarios that pass with a recording go into the Verification index.

![7. Report and Verification index](media/tutorial/06-report-and-index.gif)

### 8. Run again

The runs table keeps each run, with **Re-run** for its failed and unfinished scenarios and **Delete** for its record.

![8. Run again](media/tutorial/07-runs-table.gif)

## What a run checks

18 scenarios, each run once per ticked harness.

| Scenario | Group | What it verifies | Index row |
|---|---|---|---|
| H1 | harness | Launcher started from inside a harness | [16](Verification/win64/16-launcher-in-harness.md) |
| T1 | terminal | Launcher without a skill | [12](Verification/win64/12-launcher-without-skill.md) |
| T2 | terminal | Menu: the launcher's doctor | [13](Verification/win64/13-menu-doctor.md) |
| T3 | terminal | Menu: the launcher's install | [14](Verification/win64/14-menu-install.md) |
| T4 | terminal | Menu: the joint browser | [15](Verification/win64/15-menu-joint-browser.md) |
| T5 | terminal | A skill and its arguments on the command line | [17](Verification/win64/17-skill-and-args.md) |
| T6 | terminal | Layout: terminal below, browser above | [18](Verification/win64/18-position-bottom-top.md) |
| T7 | terminal | Layout: terminal above, browser below | [19](Verification/win64/19-position-top-bottom.md) |
| T8 | terminal | A session group: the cost bar names it | [20](Verification/win64/20-group.md) |
| T9 | terminal | Usage: --help | [21](Verification/win64/21-usage.md) |
| T10 | terminal | A bad session group name is refused | [22](Verification/win64/22-bad-group.md) |
| T11 | terminal | An unknown option is refused | [23](Verification/win64/23-unknown-argument.md) |
| T12 | terminal | --skill without a name is refused | [24](Verification/win64/24-skill-no-value.md) |
| T13 | terminal | The doctor for one harness | [25](Verification/win64/25-doctor-harness.md) |
| H2 | harness | Another harness named inside a harness | [26](Verification/win64/26-harness-inside-harness.md) |
| H3 | desktop | A skill named inside a harness is refused | [27](Verification/win64/27-skill-inside-harness.md) |
| C1 | cost | The cost bar is in the browser and names the group | [](Verification/win64/) |
| N1 | desktop | --newterminal opens a terminal of its own | [](Verification/win64/) |

## Latest result

2026-12-16, **Windows 11**, claude, codex and pi, every group: 54 runs, 53 passed and 1 failed (H1 on codex: the launcher's
session file did not appear within 90 s). H1 on codex was run again on its own and passed, 16 of 16 steps. The index has
rows 12-27; C1 and N1 are in the run report and have no index row yet.

Arshu Launcher's own [verification index](https://github.com/Arshu/ArshuLauncher/blob/main/Verification/README.md) covers
Windows 11, macOS and Ubuntu Linux.

## What the skill does not do

It tests the published Launcher on this machine only, one run at a time. It does not test other tools or other machines,
never changes the launcher or the runner to make a scenario pass, and publishes nothing by itself.

## Get the skill

[Email to ask for access](mailto:srid68@gmail.com?subject=joint-launcher-verify%20access): say which platform you run on and
what you would like to test. It needs Arshu Launcher, .NET 10, Node.js 20+ and at least one of Claude Code, Codex or pi,
signed in.

## The other two examples

- **Active Browsing** — [joint-hackernews](https://github.com/Arshu/joint-hackernews): browse a site together; the page gets
  new options as you read.
- **Active Learning** — [local-ai-learning](https://github.com/Arshu/LocalAI): a hands-on lesson the assistant
  teaches and checks on your own machine.

<!-- contributing:start v=1 ai -->
## Contributing

This is a free and open source project under the [MIT License](LICENSE). You are free to use, share and change it, even in a paid service.

**Code contributions are not accepted.** Only the maintainer changes this repository.

If you want to change something:

1. **Fork** the repository and make the change in your fork.
2. Open an issue in this repository with a link to your fork, so others can find it. You can also use an issue to suggest a feature or report a problem.

Your fork may be used as a reference when the maintainer works on the issue (you will be credited in the release notes), but it will not be merged as it is. Contributions written by an LLM without your own review are not welcome.

Issues for bug fixes and fine-tuning are handled when time is available, so please be patient.
<!-- contributing:end -->

## License

This README and the recordings are under the [MIT License](LICENSE) © 2026 Sridharan Srinivasan. The skill is shared on request.
