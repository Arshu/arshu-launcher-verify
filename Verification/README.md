# Verification

How the tool is verified: one row per scenario, written by `runToolsLocal` from `CI/Scenarios.json` when a scenario ran with a recording. Each platform that ran
keeps its own folder (`win64`, `linux64`, `osxarm64`) with the same table, the scenario pages, the recordings (`media/`) and the seconds each scenario took (`timings.json`).

| # | Task | Document | Media | Result | Date |
|---|------|----------|-------|--------|------|
| 12 | Started without a skill, the launcher puts its terminal (claude, codex or pi starts in it) and the shared browser side by side and the assistant lists what to do (Hacker News, browser, doctor, install, something else). Claude shows an arrow-key menu; codex and pi print a list and wait for typed input. | [12 win64](win64/12-launcher-without-skill.md) | [media](#media-12) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 13 | Choosing `joint-launcher-doctor` in the menu runs the launcher's doctor and explains each problem with its fix; nothing is changed. | [13 win64](win64/13-menu-doctor.md) | [media](#media-13) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 14 | Choosing `joint-launcher-install` checks what the session still needs (terminal, browser, Node.js, Playwright) and asks before installing anything. | [14 win64](win64/14-menu-install.md) | [media](#media-14) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 15 | Choosing `joint-browser` attaches Playwright to the shared browser; "open news.ycombinator.com" then opens Hacker News in the shared window. | [15 win64](win64/15-menu-joint-browser.md) | [media](#media-15) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 16 | Started from inside a harness (claude, codex or pi typed in a plain terminal, then asked to run the launcher), the launcher puts the harness's terminal on the left and the shared browser on the right. | [16 win64](win64/16-launcher-in-harness.md) | [media](#media-16) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 17 | `--skill joint-browser --skillargs "open news.ycombinator.com"` starts the harness on that skill with that request; no menu, and Hacker News opens in the shared window. | [17 win64](win64/17-skill-and-args.md) | [media](#media-17) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 18 | `--position bottom:top --ratio 1:2` places the terminal and the browser with the terminal at the bottom and the browser above it, in the ratio 1:2. | [18 win64](win64/18-position-bottom-top.md) | [media](#media-18) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 19 | `--position top:bottom --ratio 1:4` places the terminal and the browser with the terminal at the top and the browser below it, in the ratio 1:4. | [19 win64](win64/19-position-top-bottom.md) | [media](#media-19) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 20 | `--group "Sprint 42"` tracks the launch in that session group; the cost bar names the group. | [20 win64](win64/20-group.md) | [media](#media-20) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 21 | `--help` prints the usage and starts nothing. | [21 win64](win64/21-usage.md) | [media](#media-21) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 22 | `--group "bad/name"` is refused with the rule for group names; nothing starts. | [22 win64](win64/22-bad-group.md) | [media](#media-22) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 23 | `--bogus` is refused by name and the usage follows; nothing starts. | [23 win64](win64/23-unknown-argument.md) | [media](#media-23) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 24 | `--skill` with no name is refused and the usage follows; nothing starts. | [24 win64](win64/24-skill-no-value.md) | [media](#media-24) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 25 | `--doctor --harness <harness>` checks that harness and the rest, and opens no window. | [25 win64](win64/25-doctor-harness.md) | [media](#media-25) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 26 | Inside a harness, `--harness <other>` starts that other harness in a terminal of its own, placed beside the shared browser; the harness the person is in stays where it is. | [26 win64](win64/26-harness-inside-harness.md) | [media](#media-26) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |
| 27 | Inside a harness, `--skill` (and `--skillargs`, `--group`) has nothing to start or record: the launcher says so and opens nothing. | [27 win64](win64/27-skill-inside-harness.md) | [media](#media-27) | win64: recorded (claude, codex, pi); asserted by runToolsLocal | win64: 2026-12-16 |

## Media

<!-- media:start -->

### Media 12

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-01-types.gif) / [opens](win64/media/launcher-claude-01-opens.gif) / [choices](win64/media/launcher-claude-01-choices.gif) / [mp4](win64/media/launcher-claude-01.mp4) / [png](win64/media/launcher-claude-01.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-01-types.gif) / [opens](win64/media/launcher-codex-01-opens.gif) / [choices](win64/media/launcher-codex-01-choices.gif) / [mp4](win64/media/launcher-codex-01.mp4) / [png](win64/media/launcher-codex-01.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-01-types.gif) / [opens](win64/media/launcher-pi-01-opens.gif) / [choices](win64/media/launcher-pi-01-choices.gif) / [mp4](win64/media/launcher-pi-01.mp4) / [png](win64/media/launcher-pi-01.png) |

### Media 13

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-02-types.gif) / [opens](win64/media/launcher-claude-02-opens.gif) / [menu](win64/media/launcher-claude-02-menu.gif) / [doctor](win64/media/launcher-claude-02-doctor.gif) / [mp4](win64/media/launcher-claude-02.mp4) / [png](win64/media/launcher-claude-02.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-02-types.gif) / [opens](win64/media/launcher-codex-02-opens.gif) / [menu](win64/media/launcher-codex-02-menu.gif) / [doctor](win64/media/launcher-codex-02-doctor.gif) / [mp4](win64/media/launcher-codex-02.mp4) / [png](win64/media/launcher-codex-02.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-02-types.gif) / [opens](win64/media/launcher-pi-02-opens.gif) / [menu](win64/media/launcher-pi-02-menu.gif) / [doctor](win64/media/launcher-pi-02-doctor.gif) / [mp4](win64/media/launcher-pi-02.mp4) / [png](win64/media/launcher-pi-02.png) |

### Media 14

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-03-types.gif) / [opens](win64/media/launcher-claude-03-opens.gif) / [menu](win64/media/launcher-claude-03-menu.gif) / [install](win64/media/launcher-claude-03-install.gif) / [mp4](win64/media/launcher-claude-03.mp4) / [png](win64/media/launcher-claude-03.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-03-types.gif) / [opens](win64/media/launcher-codex-03-opens.gif) / [menu](win64/media/launcher-codex-03-menu.gif) / [install](win64/media/launcher-codex-03-install.gif) / [mp4](win64/media/launcher-codex-03.mp4) / [png](win64/media/launcher-codex-03.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-03-types.gif) / [opens](win64/media/launcher-pi-03-opens.gif) / [menu](win64/media/launcher-pi-03-menu.gif) / [install](win64/media/launcher-pi-03-install.gif) / [mp4](win64/media/launcher-pi-03.mp4) / [png](win64/media/launcher-pi-03.png) |

### Media 15

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-04-types.gif) / [opens](win64/media/launcher-claude-04-opens.gif) / [menu](win64/media/launcher-claude-04-menu.gif) / [opens-page](win64/media/launcher-claude-04-opens-page.gif) / [mp4](win64/media/launcher-claude-04.mp4) / [png](win64/media/launcher-claude-04.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-04-types.gif) / [opens](win64/media/launcher-codex-04-opens.gif) / [menu](win64/media/launcher-codex-04-menu.gif) / [opens-page](win64/media/launcher-codex-04-opens-page.gif) / [mp4](win64/media/launcher-codex-04.mp4) / [png](win64/media/launcher-codex-04.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-04-types.gif) / [opens](win64/media/launcher-pi-04-opens.gif) / [menu](win64/media/launcher-pi-04-menu.gif) / [opens-page](win64/media/launcher-pi-04-opens-page.gif) / [mp4](win64/media/launcher-pi-04.mp4) / [png](win64/media/launcher-pi-04.png) |

### Media 16

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-05-types.gif) / [instruction](win64/media/launcher-claude-05-instruction.gif) / [placed](win64/media/launcher-claude-05-placed.gif) / [mp4](win64/media/launcher-claude-05.mp4) / [png](win64/media/launcher-claude-05.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-05-types.gif) / [instruction](win64/media/launcher-codex-05-instruction.gif) / [placed](win64/media/launcher-codex-05-placed.gif) / [mp4](win64/media/launcher-codex-05.mp4) / [png](win64/media/launcher-codex-05.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-05-types.gif) / [instruction](win64/media/launcher-pi-05-instruction.gif) / [placed](win64/media/launcher-pi-05-placed.gif) / [mp4](win64/media/launcher-pi-05.mp4) / [png](win64/media/launcher-pi-05.png) |

### Media 17

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-05-types.gif) / [opens-page](win64/media/launcher-claude-05-opens-page.gif) / [mp4](win64/media/launcher-claude-05.mp4) / [png](win64/media/launcher-claude-05.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-05-types.gif) / [opens-page](win64/media/launcher-codex-05-opens-page.gif) / [mp4](win64/media/launcher-codex-05.mp4) / [png](win64/media/launcher-codex-05.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-05-types.gif) / [opens-page](win64/media/launcher-pi-05-opens-page.gif) / [mp4](win64/media/launcher-pi-05.mp4) / [png](win64/media/launcher-pi-05.png) |

### Media 18

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-06-types.gif) / [placed](win64/media/launcher-claude-06-placed.gif) / [mp4](win64/media/launcher-claude-06.mp4) / [png](win64/media/launcher-claude-06.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-06-types.gif) / [placed](win64/media/launcher-codex-06-placed.gif) / [mp4](win64/media/launcher-codex-06.mp4) / [png](win64/media/launcher-codex-06.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-06-types.gif) / [placed](win64/media/launcher-pi-06-placed.gif) / [mp4](win64/media/launcher-pi-06.mp4) / [png](win64/media/launcher-pi-06.png) |

### Media 19

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-07-types.gif) / [placed](win64/media/launcher-claude-07-placed.gif) / [mp4](win64/media/launcher-claude-07.mp4) / [png](win64/media/launcher-claude-07.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-07-types.gif) / [placed](win64/media/launcher-codex-07-placed.gif) / [mp4](win64/media/launcher-codex-07.mp4) / [png](win64/media/launcher-codex-07.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-07-types.gif) / [placed](win64/media/launcher-pi-07-placed.gif) / [mp4](win64/media/launcher-pi-07.mp4) / [png](win64/media/launcher-pi-07.png) |

### Media 20

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-08-types.gif) / [group](win64/media/launcher-claude-08-group.gif) / [mp4](win64/media/launcher-claude-08.mp4) / [png](win64/media/launcher-claude-08.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-08-types.gif) / [group](win64/media/launcher-codex-08-group.gif) / [mp4](win64/media/launcher-codex-08.mp4) / [png](win64/media/launcher-codex-08.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-08-types.gif) / [group](win64/media/launcher-pi-08-group.gif) / [mp4](win64/media/launcher-pi-08.mp4) / [png](win64/media/launcher-pi-08.png) |

### Media 21

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-09-types.gif) / [output](win64/media/launcher-claude-09-output.gif) / [mp4](win64/media/launcher-claude-09.mp4) / [png](win64/media/launcher-claude-09.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-09-types.gif) / [output](win64/media/launcher-codex-09-output.gif) / [mp4](win64/media/launcher-codex-09.mp4) / [png](win64/media/launcher-codex-09.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-09-types.gif) / [output](win64/media/launcher-pi-09-output.gif) / [mp4](win64/media/launcher-pi-09.mp4) / [png](win64/media/launcher-pi-09.png) |

### Media 22

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-10-types.gif) / [output](win64/media/launcher-claude-10-output.gif) / [mp4](win64/media/launcher-claude-10.mp4) / [png](win64/media/launcher-claude-10.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-10-types.gif) / [output](win64/media/launcher-codex-10-output.gif) / [mp4](win64/media/launcher-codex-10.mp4) / [png](win64/media/launcher-codex-10.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-10-types.gif) / [output](win64/media/launcher-pi-10-output.gif) / [mp4](win64/media/launcher-pi-10.mp4) / [png](win64/media/launcher-pi-10.png) |

### Media 23

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-11-types.gif) / [output](win64/media/launcher-claude-11-output.gif) / [mp4](win64/media/launcher-claude-11.mp4) / [png](win64/media/launcher-claude-11.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-11-types.gif) / [output](win64/media/launcher-codex-11-output.gif) / [mp4](win64/media/launcher-codex-11.mp4) / [png](win64/media/launcher-codex-11.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-11-types.gif) / [output](win64/media/launcher-pi-11-output.gif) / [mp4](win64/media/launcher-pi-11.mp4) / [png](win64/media/launcher-pi-11.png) |

### Media 24

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-12-types.gif) / [output](win64/media/launcher-claude-12-output.gif) / [mp4](win64/media/launcher-claude-12.mp4) / [png](win64/media/launcher-claude-12.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-12-types.gif) / [output](win64/media/launcher-codex-12-output.gif) / [mp4](win64/media/launcher-codex-12.mp4) / [png](win64/media/launcher-codex-12.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-12-types.gif) / [output](win64/media/launcher-pi-12-output.gif) / [mp4](win64/media/launcher-pi-12.mp4) / [png](win64/media/launcher-pi-12.png) |

### Media 25

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-13-types.gif) / [output](win64/media/launcher-claude-13-output.gif) / [mp4](win64/media/launcher-claude-13.mp4) / [png](win64/media/launcher-claude-13.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-13-types.gif) / [output](win64/media/launcher-codex-13-output.gif) / [mp4](win64/media/launcher-codex-13.mp4) / [png](win64/media/launcher-codex-13.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-13-types.gif) / [output](win64/media/launcher-pi-13-output.gif) / [mp4](win64/media/launcher-pi-13.mp4) / [png](win64/media/launcher-pi-13.png) |

### Media 26

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-14-types.gif) / [instruction](win64/media/launcher-claude-14-instruction.gif) / [placed](win64/media/launcher-claude-14-placed.gif) / [mp4](win64/media/launcher-claude-14.mp4) / [png](win64/media/launcher-claude-14.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-14-types.gif) / [instruction](win64/media/launcher-codex-14-instruction.gif) / [placed](win64/media/launcher-codex-14-placed.gif) / [mp4](win64/media/launcher-codex-14.mp4) / [png](win64/media/launcher-codex-14.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-14-types.gif) / [instruction](win64/media/launcher-pi-14-instruction.gif) / [placed](win64/media/launcher-pi-14-placed.gif) / [mp4](win64/media/launcher-pi-14.mp4) / [png](win64/media/launcher-pi-14.png) |

### Media 27

| OS | Harness | Links |
|----|---------|-------|
| **win64** | `claude` | [types](win64/media/launcher-claude-15-types.gif) / [instruction](win64/media/launcher-claude-15-instruction.gif) / [refused](win64/media/launcher-claude-15-refused.gif) / [mp4](win64/media/launcher-claude-15.mp4) / [png](win64/media/launcher-claude-15.png) |
| **win64** | `codex` | [types](win64/media/launcher-codex-15-types.gif) / [instruction](win64/media/launcher-codex-15-instruction.gif) / [refused](win64/media/launcher-codex-15-refused.gif) / [mp4](win64/media/launcher-codex-15.mp4) / [png](win64/media/launcher-codex-15.png) |
| **win64** | `pi` | [types](win64/media/launcher-pi-15-types.gif) / [instruction](win64/media/launcher-pi-15-instruction.gif) / [refused](win64/media/launcher-pi-15-refused.gif) / [mp4](win64/media/launcher-pi-15.mp4) / [png](win64/media/launcher-pi-15.png) |

<!-- media:end -->

## Timings

Seconds each scenario took (the sum of its steps), per platform and harness; written by runToolsLocal after every run.

<!-- timings:start -->

| Scenario | win64 claude | win64 codex | win64 pi |
|---|---|---|---|
| HN | 365.8 s | 82.9 s FAIL | 420.7 s |
| HNA | 137.1 s | 54.4 s FAIL | 115.3 s |
| HNC | 44.4 s | 102.8 s FAIL | 35.6 s |
| H1 | 26.5 s | 32.5 s | 26.2 s |
| H2 | 30.1 s | 46.1 s | 26.0 s |
| H3 | 21.1 s | 25.5 s | 13.3 s |
| T1 | 32.0 s | 54.6 s | 25.5 s |
| T2 | 36.6 s | 64.7 s | 31.7 s |
| T3 | 34.1 s | 67.3 s | 32.4 s |
| T4 | 60.1 s | 93.8 s | 48.4 s |
| T5 | 29.5 s | 61.4 s | 22.1 s |
| T6 | 30.1 s | 46.5 s | 30.3 s |
| T7 | 24.9 s | 48.3 s | 24.2 s |
| T8 | 33.9 s | 65.2 s | 21.3 s |
| T9 | 7.0 s | 6.9 s | 7.0 s |
| T10 | 6.7 s | 6.6 s | 6.5 s |
| T11 | 6.2 s | 6.3 s | 6.2 s |
| T12 | 6.1 s | 6.3 s | 6.3 s |
| T13 | 7.5 s | 7.6 s | 7.6 s |
| C1 | 36.8 s | 51.6 s | 31.7 s |
| N1 | 26.7 s | 22.2 s | 22.6 s |
| **total** | 16.7 min (21 of 21) | 15.9 min (21 of 21) | 16.0 min (21 of 21) |
| measured | 2026-12-16 I9PC | 2026-12-16 I9PC | 2026-12-16 I9PC |

<!-- timings:end -->
