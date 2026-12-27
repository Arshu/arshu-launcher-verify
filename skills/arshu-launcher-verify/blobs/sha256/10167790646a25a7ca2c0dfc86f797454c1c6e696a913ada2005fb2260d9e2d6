---
name: arshu-launcher-verify
description: Verify the Launcher's scenarios on this machine from a page in the arshu session's shared browser - pick the harness and the groups or scenarios, press Run, and watch a page of its own for the run with live steps, the scenario table, the recordings and the report, plus the Verification index. Local only: this machine, one run at a time. Packs Node.js JavaScript (the test page) and C# .cs scripts (the runner) that run on this PC. Use for "verify the launcher", "arshu launcher verify", "/arshu-launcher-verify".
---

# arshu-launcher-verify

**First output.** Before anything else, print one line, so the user can tell which browser this terminal belongs to:
`Arshu session browser: CDP 127.0.0.1:<port>`, the port taken from `cdp` in the session's file,
`<working folder>/.arshu/arshu-launcher/session.json` (a web session: `.arshu/arshu-launcher-web/session.json`; a
launcher started with `--folder`: under that folder; no such file: `Arshu session browser: no session file`).
Skip it when this conversation already shows that line.

The user watches the shared browser (DevTools on 127.0.0.1:9222). This skill starts a small local server, `verifytest.mjs`, and
opens its page there. The page builds the `CI/runVerifyLauncher.cs` command line from the runner's own option list
(`--list-options`), so it cannot offer an option the runner does not take. Pressing **Run** starts the run and opens a **run page**.

The scenarios open real terminals and a browser on the user's desktop: the user keeps their hands off the mouse and keyboard while
one runs. **Never press Run for the user** and never start a run they did not ask for.

## Start

1. From the folder of your Arshu Launcher (it holds `runArshuLauncher.cs`; a downloaded or mailed skill copies its runner into that folder's `CI/` at this start) or the repository root (the folder with `CI/runVerifyLauncher.cs`), start the server **in the background** (`run_in_background: true`):
   `node skills/arshu-launcher-verify/verifytest.mjs` - it prints one line `arshu-launcher-verify: http://127.0.0.1:<port>/`. Read that line once; do not poll the output.
2. Open that address in the shared browser with the `arshu-browser` skill: `node <arshu-browser skill folder>/browser.mjs open <address>` (a tab of its own, or the page's tab reloaded; never `goto`, which would take the session's first page; do not click Run).
3. The page shows: **Machines** (this PC, ticked and fixed), **Tool** (the Launcher, fixed) and **Variant** (Published, fixed), the **Harness**
   (claude, codex, pi, and the desktop apps claudeapp and codexapp: tick the ones installed and signed in), the **Launch path** (the folder this page runs in, fixed), **Advanced**
   (retry failed, stop after failures, slow motion, no video), the **Test groups** (harness, terminal, cost, desktop; tick a group
   or single scenarios), the command line it will run, and **Run**.
4. The user chooses and presses **Run**. A run page opens in a new tab.

One run at a time: a second Run while one is going is refused with the reason.

## Recording

The **Recording** section above **Run** has three buttons, each pressed twice:

- **Record Walkthrough** tours the page in a new tab and records it to `ArshuCaptures/lv-walkthrough/` (`record.mjs`, needs `ffmpeg`). It never
  presses Run, costs no tokens, and the user can keep using the desktop.
- **Record Verification** runs every test group for the ticked harnesses, then shortens what stands still in the recordings. It takes over the
  desktop and costs tokens: **the user presses it, or asks you to, after saying their hands are off.**
- **Clear Recordings** deletes the walkthrough clips and the clips kept with finished runs; the Verification folder stays.

## The runs table and the run page

- **Runs** lists the runs of this page. Each row opens its run page and has **Re-run** (a finished run with something left: its failed and
  unfinished scenarios, with the same arguments) and **Delete** (two clicks; only the run's record here). **Clear all** (two clicks)
  deletes the finished runs' records. The **Verification** folder is never touched by Delete or Clear all.
- The **run page** shows the scenario table updating as steps arrive, the results table with the screenshots of each scenario, the
  recording, the live steps, the report link (`ToolsLocalReport.md`) and the last lines of the output.
- At the bottom of the page the **Verification** links open the index the runner wrote (`Verification/README.md`, rendered as a page) and
  each platform's rows, scenario pages, GIFs and screenshots.

## Read the result with the user

- Tell the user the counts exactly as the run page and report say: PASS, FAIL and NOT RUN. NOT RUN (no desktop, harness missing, an ssh
  login) is **not** a pass; say so and say why.
- For a FAIL, give the step that failed and its detail from the run page or the report.
- Never edit the Launcher or the runner here to make a scenario pass. A failure goes to the maintainer with the report file.

## Not in this skill

Other tools (Session, Editor), the AST variants, other machines, parallel lanes, collecting results from a box, and publishing results.
The runner refuses `--tool`, `--variant`, `--stage` and `--publish`.

## Without the page

`dotnet run CI/runVerifyLauncher.cs -- --groups` lists the groups and scenarios; `--group harness --harness claude` runs one group in the
terminal (the same runner, the same Verification folder).
