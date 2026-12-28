# unity-team

An MCP server for Unity 6 that lets several AI agents work on one project at the same time without overwriting each other, and lets them test their work in the running game.

- **Agent team:** a task board with dependencies, roles and handoffs. Its analysis shows what can run in parallel, how many agents are worth starting and where tasks collide.
- **Locks down to scene branches:** two agents can work in the same scene, one on `Main.unity#Level`, the other on `Main.unity#Player`.
- **Eyes:** screenshots of the game and the scene view, plus a four-sided view of single objects.
- **Playtests:** play mode with simulated input, checks on game values, random input ("monkey"), console errors, performance and screenshots. Tasks with `requiresPlaytest` can only be finished after a passing one.
- **Review and undo per task:** every task records the files it changes. See its diff, or take back the whole task, even with the scene open.
- **Safe changes:** edits to scenes and prefabs succeed or fail as a whole. Assets that are still used somewhere are not deleted.
- **Project check:** missing scripts, broken references, pink materials, unassigned fields and more, in scenes and all prefabs.
- **Open-ended:** where no tool fits, agents run C# in the editor or in the running game, without a file in the project. Tested examples cover terrain, animator controllers, NavMesh, lighting, tilemaps, UI, builds and more.
- **Performance:** a playtest can name the scripts that cost the most time and garbage per frame.
- **Dashboard:** progress, agents, tasks, playtest pictures and activity on one small page.

> **Status:** Tested in the real editor of Unity 6.6 (6000.6.12f1) on Windows, with the Input System, uGUI, URP and the Test Framework, also while Unity is in the background. On macOS and Linux, only the server has been tested.

## Installation

You need Unity 6 and Node.js 22.13 or later.

**1. Get the code and build the server**

```sh
git clone https://github.com/joelkintscher/unity-team-mcp
cd unity-team-mcp/server
npm install
npm run build
```

**2. Add the Unity package:** in Unity, open *Window > Package Manager > + > Install package from disk…* and choose `unity-package/package.json`.

`hold`, `mouse` and `monkey` only reach scripts that use the *Input System*, not the old Input Manager (`Input.GetKey`). The package detects which one your project uses (see below). `click_ui` needs uGUI.

**3. Register it in Claude Code:** open *Window > Unity MCP* in Unity, press *Copy command* and run it in a terminal. It looks like this:

```sh
claude mcp add unity-team --env UNITY_PROJECT_PATH=/path/to/unity-project -- \
  node --disable-warning=ExperimentalWarning /path/to/unity-team-mcp/server/dist/index.js
```

Without `UNITY_PROJECT_PATH`, the server looks for the project from the working directory upwards, and then for the one that is open in Unity. That way one entry in the settings of a client such as Codex works for every project, as long as only one is open.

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

### Reviewing and undoing a task

While a task is active, its resources are locked for others, so whatever changes there is its work. `task_changes` lists the files with a diff of the scripts. `task_undo` restores them, reloads open scenes and puts the task back on the board. The undone versions are kept.

It refuses if other tasks build on the task or if someone else changed the same files. A scene is one file on disk: two tasks that worked in different branches of it at the same time cannot be undone separately.

Only files among the task's resources are covered, up to 200 MB per task. This does not replace Git.

## Unity window

*Window > Unity MCP* shows whether agents reach the editor, whether playtests can simulate input, and what each agent is working on. It has a link to the dashboard and starts it if necessary; it then runs until Unity quits.

## Live dashboard

Open it from the Unity window, ask Claude for it (the `dashboard` tool), or start it independently of a session from the Unity project's folder:

```sh
node --disable-warning=ExperimentalWarning /path/to/unity-team-mcp/server/dist/index.js dashboard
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
| Team | `team_join`, `team_status`, `team_note`, `lock`, `dashboard` |
| Tasks | `task_plan`, `task_next`, `task_update`, `task_changes`, `task_undo`, `task_clear` |
| Look | `unity_status`, `unity_console`, `unity_hierarchy`, `unity_inspect`, `unity_find_assets`, `unity_screenshot` |
| Change | `unity_edit` (scenes and prefabs), `unity_edit_assets` (materials, ScriptableObjects, import settings, files), `unity_open_scene`, `unity_compile`, `unity_code`, `unity_examples`, `unity_call` |
| Test | `unity_playtest`, `unity_test` (Unity Test Framework), `unity_check` |

`unity_edit` applies several changes as one unit: if one fails, all changes of the call are undone. In a scene, Ctrl+Z takes back the whole call afterwards.

`unity_code` runs C# statements in the editor. That is how agents do what no tool covers, such as shaping terrain, building an animator controller or baking lighting. It leaves no file in the project and needs no script reload, can `await` slow things such as package requests, and takes back what it recorded with Undo if it throws (unless it used `await`, since you may have changed something meanwhile). Compile errors come with hints, because Unity's API changes between versions. The code can do whatever an editor script can, so let your client ask before it runs if you want to see it first.

`unity_examples` returns code for `unity_code` that the tests run in a real editor. To add a topic, put a file into `server/examples`; its first line is the summary.

`unity_call` runs a static method of the project's own scripts, such as a build script.

## Limitations

- Locks apply to the `unity_*` tools. An agent that edits files with its own tools has to respect them by itself; the server's instructions tell it to.
- All agents share one editor, so compiling and playtests run one after another.
- `click_ui` triggers the click directly and does not check whether something covers the element.
- While Unity waits for the user to answer a dialog, nothing else works. On Windows, every call then says at once what the dialog asks.
- If an open scene changes on disk, `unity_compile` loads it again. If it also has unsaved changes, the call fails, because one version would be lost.
- Game screenshots outside play mode do not show *Screen Space - Overlay* UI.

## Architecture

```
Agent ── stdio ── server (Node.js) ── HTTP on 127.0.0.1 ── unity-package (editor)
                     └── <project>/.unity-mcp/board.db, shared by all servers
```

The package only accepts local connections with a random token per editor session. The `.unity-mcp` folder excludes itself from Git.

### Tests

```sh
cd server && npm test
```

This tests the server. The Unity package is tested in a real editor: open the folder `test-project` in Unity, then run

```sh
npm run test:editor
```

The tests work in `Assets/UnityTeamTest`, which they delete afterwards. To use a copy of your own project instead, open it, save its scenes and set `UNITY_PROJECT_PATH`.
