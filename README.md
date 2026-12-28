# unity-mcp

An MCP server for Unity 6 that lets several AI agents work on one project at the same time without overwriting each other, and lets them test their work in the running game.

- **Agent team:** a task board with dependencies, roles and handoffs. Its analysis shows what can run in parallel, how many agents are worth starting and where tasks collide.
- **Locks down to scene branches:** two agents can work in the same scene, one on `Main.unity#Level`, the other on `Main.unity#Player`.
- **Eyes:** screenshots of the game and the scene view, plus a four-sided view of single objects.
- **Playtests:** play mode with simulated input, checks on game values, random input ("monkey"), console errors, frame rate and screenshots.
- **Live dashboard:** agents, tasks, locks, playtest pictures and activity in the browser.
- **Playtest gate:** tasks with `requiresPlaytest` can only be finished after a passing playtest.

> **Status:** The server has automated tests, including several processes in parallel, but against a simulated editor. The Unity package has only been compiled against Unity 2021 assemblies and has not yet run in a real Unity 6 editor.

## Installation

You need Unity 6 and Node.js 22.13 or later.

**1. Build the server**

```sh
cd server
npm install
npm run build
```

**2. Add the Unity package:** in Unity, open *Window > Package Manager > + > Install package from disk…* and choose `unity-package/package.json`.

`hold`, `mouse` and `monkey` only reach scripts that use the *Input System*, not the old Input Manager (`Input.GetKey`). The package detects which one your project uses (see below). `click_ui` needs uGUI.

**3. Register it in Claude Code:** open *Window > Unity MCP* in Unity, press *Copy command* and run it in a terminal. It looks like this:

```sh
claude mcp add unity-team --env UNITY_PROJECT_PATH=/path/to/unity-project -- \
  node --disable-warning=ExperimentalWarning /path/to/unity-mcp/server/dist/index.js
```

Without `UNITY_PROJECT_PATH`, the server looks for the project from the working directory upwards.

## Working as a team

The `team` prompt (`/mcp__unity-team__team` in Claude Code) takes a goal, plans the tasks, starts subagents and leads them to a final test. Several Claude sessions work just as well, because the board lives in the Unity project.

There are no built-in agents. Names and roles are free text, and the lead picks them to fit the goal. A task with a role is only picked up automatically by agents with the same role.

Each agent calls `team_join` once, then repeats `task_next` → work → `task_update`.

What can be locked:

| Resource | Meaning |
| --- | --- |
| `Assets/Scripts/Player` | a folder and everything in it |
| `Assets/Scenes/Main.unity` | a whole scene |
| `Assets/Scenes/Main.unity#Level/Enemies` | one branch of a scene |
| `editor` | the editor itself; locked automatically during a playtest |

If an agent makes no call for 20 minutes, its tasks and locks are released (change this with `UNITY_MCP_LEASE_MINUTES`).

## Unity window

*Window > Unity MCP* shows whether agents reach the editor, whether playtests can simulate input, and what each agent is working on. It also opens the dashboard and, if necessary, starts it until Unity quits.

## Live dashboard

Open it from the Unity window, ask Claude for it (the `dashboard` tool), or start it independently of a session from the Unity project's folder:

```sh
node --disable-warning=ExperimentalWarning /path/to/unity-mcp/server/dist/index.js dashboard
```

The address is usually `http://127.0.0.1:7420/`. Each project has one dashboard. If a Claude session starts it, it ends with that session. It is read-only and can only be reached from your own computer.

## Input system detection

Under `input`, `unity_status` reports the *Active Input Handling* setting, whether the package is installed and which scripts still read the old system. `playtestInput` sums it up:

| Value | Meaning |
| --- | --- |
| `ready` | Simulated input arrives. |
| `limited` | The listed scripts do not notice it. Playtests run, and their report contains a warning. |
| `unavailable` | The package or the setting is missing. Steps with input are refused with instructions. |

It searches the scripts under `Assets`, except `Editor` folders and packages.

## Example playtest

```json
{
  "scene": "Assets/Scenes/Main.unity",
  "steps": [
    { "do": "click_ui", "object": "Canvas/StartButton" },
    { "do": "wait_until", "object": "Player", "is": "exists" },
    { "do": "hold", "keys": ["d"], "seconds": 1.5 },
    { "do": "assert", "object": "Player", "component": "Transform", "member": "position.x", "is": ">", "value": 2 },
    { "do": "screenshot", "label": "After walking" },
    { "do": "monkey", "keys": ["w", "a", "s", "d", "space"], "seconds": 10, "seed": 7 }
  ]
}
```

## Tools

| Area | Tools |
| --- | --- |
| Team | `team_join`, `team_status`, `team_note`, `task_plan`, `task_next`, `task_update`, `task_clear`, `lock`, `dashboard` |
| Look | `unity_status`, `unity_console`, `unity_hierarchy`, `unity_inspect`, `unity_screenshot` |
| Change | `unity_edit`, `unity_open_scene`, `unity_compile` |
| Test | `unity_playtest` |

`unity_edit` applies several changes as one unit: if one fails, all scene changes of the call are undone. Afterwards, Ctrl+Z undoes them.

## Limitations

- Locks apply to the `unity_*` tools. An agent that edits files with its own tools has to respect them by itself; the server's instructions tell it to.
- All agents share one editor, so compiling and playtests run one after another.
- `click_ui` triggers the click directly and does not check whether something covers the element.
- Game screenshots outside play mode do not show *Screen Space - Overlay* UI.

## Architecture

```
Agent ── stdio ── server (Node.js) ── HTTP on 127.0.0.1 ── unity-package (editor)
                     └── <project>/.unity-mcp/board.db, shared by all servers
```

The package only accepts local connections with a random token per editor session. The `.unity-mcp` folder excludes itself from Git.

Tests: `cd server && npm test`
