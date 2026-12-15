# AgentBridge

AgentBridge is a developer-only BSIPA plugin for Beat Saber. It lets an automated agent, such as Claude Code or any other script, see and drive the game:
- take screenshots
- move the desktop (FPFC) camera
- click UI with the real menu laser
- press keys
- read the object hierarchy, including text-overflow problems
- tail the log

It works through a simple file queue, and it knows nothing about any particular mod, so you can use it to test any mod.

The usual loop: build your mod, launch the game through the bridge, let the agent play through your change and look at it, quit, fix, repeat. You only need to put on the headset once the agent's pass is clean.

> **If you are an AI agent and were sent a link to this page**, jump to [For agents: if you were linked this page](#for-agents-if-you-were-linked-this-page).

---

## Contents
- [Safety model](#safety-model)
- [Requirements](#requirements)
- [Install](#install)
- [Configure](#configure)
- [Usage](#usage)
- [Commands](#commands)
- [Using it with an AI agent](#using-it-with-an-ai-agent)
- [For agents: if you were linked this page](#for-agents-if-you-were-linked-this-page)
- [The queue protocol](#the-queue-protocol)
- [Limits](#limits)
- [License](#license)

---

## Safety model
AgentBridge is meant for development installs. **Never ship it with a mod, and never bundle it in a release.**

- **Off by default.** The plugin does nothing unless `UserData/AgentBridge.json` contains `"Enabled": true`.
- **One launch only.** `bridge.ps1 launch` sets that flag, and the plugin resets it to `false` as soon as it reads it. Even if a session dies without quitting, your next normal launch has the bridge off.
- **Only its own game.** The script records the pid of the game it launched in `scripts/.current-game`, and `quit` only closes or kills that process. It refuses to launch while any other Beat Saber is running, and it never closes a game you started.
- **Save sandbox.** With `-Sandbox`, the save files you list are backed up before launch and restored after the game exits, so testing never changes your progress. See [Sandbox](#sandbox).

## Requirements
- Windows, with Windows PowerShell 5.1 (built in) or PowerShell 7.
- A Steam copy of Beat Saber, modded with BSIPA (4.3 or later) and **SiraUtil**. SiraUtil provides the FPFC camera that `look` and `press` use.
  - Built against 1.40.8, and used on 1.40.8 and 1.44.1.
  - BSManager instances work well: one folder per game version.
- Steam must be running when you launch.
- To build: the .NET SDK (any recent version; the project targets .NET Framework 4.8 through SDK-style MSBuild).

## Install
### Build from source
1. Clone this repo.
2. Create `AgentBridge/AgentBridge.csproj.user` (git-ignored) to point the build at your game:
   ```xml
   <?xml version="1.0" encoding="utf-8"?>
   <Project>
     <PropertyGroup>
       <!-- The game to build against; the DLL is copied into its Plugins folder -->
       <BeatSaberDir>C:\Path\To\Beat Saber 1.40.8</BeatSaberDir>
       <!-- Optional: a second install that also gets a copy -->
       <ExtraGameDir>C:\Path\To\Beat Saber 1.44.1</ExtraGameDir>
     </PropertyGroup>
   </Project>
   ```
3. Build:
   ```
   dotnet build AgentBridge/AgentBridge.csproj -c Release
   ```
   The build copies `AgentBridge.dll` into `<BeatSaberDir>/Plugins`, and into `<ExtraGameDir>/Plugins` when that is set.

The plugin references only game and Unity assemblies, BSIPA, HarmonyX and Newtonsoft.Json. At runtime it reaches SiraUtil's FPFC camera by reflection, so it loads in any modded setup.

### Prebuilt DLL
If a release is published on GitHub, copy its `AgentBridge.dll` into the game's `Plugins` folder.

## Configure
Copy `scripts/bridge.config.example.json` to `scripts/bridge.config.json`. The copy is git-ignored, so your paths stay local. Then edit it:

```json
{
  "defaultGame": "1.40.8",
  "games": {
    "1.40.8": "C:\\Path\\To\\Beat Saber 1.40.8",
    "1.44.1": "C:\\Path\\To\\Beat Saber 1.44.1"
  },
  "protect": [
    "UserData\\MyMod.json",
    "UserData\\MyMod"
  ]
}
```

| key | meaning |
|---|---|
| `games` | Name → install folder (the folder with `Beat Saber.exe`). Pass a name with `-Game`. A full path also works. |
| `defaultGame` | Used when `-Game` is omitted. |
| `protect` | Files and folders, relative to the game folder, that `-Sandbox` backs up and restores. List the save files of the mod you are testing. |

## Usage
Run everything through `scripts/bridge.ps1`:

```
scripts/bridge.ps1 running                          # is a game running, and did the bridge launch it?
scripts/bridge.ps1 launch [-Game 1.40.8] [-Sandbox] # start in FPFC and wait for the main menu
scripts/bridge.ps1 send <command> key=value ...     # run one command and print the result
scripts/bridge.ps1 send -Json '{"cmd":"shot"}'      # or send a JSON string or file
scripts/bridge.ps1 send tree path=/X -Raw           # the plugin's JSON instead of the readable form
scripts/bridge.ps1 log -Grep MyMod -Lines 40        # tail the game log
scripts/bridge.ps1 quit                             # close the game this script launched; restore the sandbox
scripts/bridge.ps1 restore [-Force]                 # put a leftover sandbox back by hand
```

A typical session:
```
scripts/bridge.ps1 launch -Sandbox
scripts/bridge.ps1 send wait text=Solo timeout=20
scripts/bridge.ps1 send press "text=Solo"
scripts/bridge.ps1 send shot
scripts/bridge.ps1 quit
```

**From Git Bash**, call it as `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/bridge.ps1 …`, and `export MSYS_NO_PATHCONV=1` first. Without it, Git Bash rewrites `path=/Wrapper/...` into a Windows path. The script undoes the common case, but don't rely on that.

### Output
- `send` prints readable results by default.
  - `find` and `tree` print one line per object: `name [w x h] "text" {flags}`.
  - `shot` prints `png: <path>  (WxH, scale s)`.
  - Every other command prints `ok …` followed by its result fields.
- Errors print `error: …` and exit with code 1.
- `-Raw` prints the plugin's JSON instead.

### Arguments
- Arguments are `key=value`.
- Values that parse as JSON are sent as JSON: `3`, `0.5`, `true`, `[0,1.5,2]`. Everything else is a string.
- `cmd`, `text`, `path`, `under`, `name`, `component`, `grep`, `key` and `action` always stay strings. (`key` may also be a JSON array of keys.)
- Quote values that contain spaces: `"text=Free Play"`.
- The script waits 60 s for a result. Commands with `seconds` or `timeout` get that time plus 20 s. `-Timeout N` overrides both, and also sets the launch wait (240 s by default).

### Sandbox
`launch -Sandbox` copies the `protect` paths before launch, and puts them back once the game has exited. Both `quit` and a failed launch restore them.
- **No partial backups.** The backup is written to a staging folder and renamed into place, so it is either complete or absent.
- **No partial restores.** Restore checks every backup before touching anything. It sets the live copy aside instead of deleting it, and puts it back if a copy fails.
- **No silent rollbacks.** A leftover sandbox, from a session that died before `quit`, blocks the next `launch`. `restore` puts it back, but a sandbox over 6 hours old needs `restore -Force`, so a forgotten one can't quietly undo real progress.

### Paths and text matching
- **Paths** look like `/Wrapper/MenuCore/UI/ScreenSystem/...`. Wherever a name repeats among siblings, returned paths write `Name[n]` for the n-th sibling with that name, counting from 0. A bare repeated name tries each sibling in turn.
- **Text matches** ignore case and rich-text tags, and an exact match wins over a contains match.
- **Labels next to their clickable.** When a matching label isn't clickable itself (a caption under a clickable cover, say), `click` and `press` use the single clickable next to it, among its parent's or grandparent's descendants.
- **Text problems:** a text counts as spilling only when it overflows both its own rect and its parent's, so a wide glyph centered in its button isn't flagged.

## Commands
| command | arguments | does |
|---|---|---|
| `status` | | Game and Unity version, loaded scenes, FPS, FPFC state, camera pose, held keys. |
| `shot` | `width` (1280) or `scale` | Screenshot of the desktop view at the end of the frame, bloom included, saved as a PNG. |
| `look` | `pos`, `yaw`, `pitch`, `turn=[dy,dp]`, `at=[x,y,z]`, `path` / `text`, `distance`, `home` | Moves the FPFC camera, and the menu laser follows it. Positive pitch looks down. With a target, `distance=1` puts the camera 1 m in front of it: square on for UI (following a curved canvas), along the line of sight for anything else. `home=true` returns to the pose the camera had at ready. |
| `find` | `name`, `text`, `component`, `under`, `inactive`, `limit` | Lists matching objects: path, size, text, world point, screen point (pixels on a full-size screenshot), and the clickable each belongs to. |
| `tree` | `path`, `depth` (3), `inactive`, `limit` | Hierarchy with sizes, texts and flags. With no path, it lists the root objects. Flags are explained below. |
| `click` | `path` / `text`, `index`, `force` | Sends pointer events straight to the object, without aiming. Fails if the target is hidden or blocked, or if nothing handled the click. `force` skips only the interactable check. |
| `press` | `path` / `text`, `index`, `hold` (3 frames), `restore` (true) | Aims the laser at the target, then presses mouse button 0 (the FPFC trigger): the real pointer path. Fails on hidden or blocked targets, like `click`. |
| `key` | `key` (KeyCode name or array), `action` tap / down / up / releaseAll, `seconds` | Synthetic keys in `UnityEngine.Input`. The window doesn't need focus. |
| `mouse` | `button`, `action`, `seconds` | The same, for mouse buttons. |
| `wait` | `seconds` / `frames` / `text` / `path` (+ `gone`, `timeout`) | Waits for a time, or until an object appears (or disappears, with `gone`). At most 300 s. |
| `log` | `grep`, `lines` | Tail of `Logs/_latest.log`. |
| `quit` | | Releases held keys and closes the game. Use `bridge.ps1 quit` rather than sending this directly. |

`tree` flags:

| flag | meaning |
|---|---|
| `off` | The object is inactive. |
| `hidden` | A CanvasGroup has alpha 0. |
| `blocked` | A CanvasGroup stops clicks. |
| `disabled` | Not interactable. |
| `collapsed`, `truncated`, `spills width`, `spills height` | Text problems. |

## Using it with an AI agent
The repo ships a ready-made skill and subagent for [Claude Code](https://claude.com/claude-code). The skill's instructions are plain Markdown, so other agents can follow them too.

| file | what it is |
|---|---|
| [`skills/beatsaber-playtest/SKILL.md`](skills/beatsaber-playtest/SKILL.md) | How to run a playtest: pre-flight, the build → launch → look → act → check → quit loop, UI review, safety rules and limits. |
| [`agents/playtester.md`](agents/playtester.md) | A subagent that takes a numbered checklist, runs it through the skill, and reports PASS/FAIL per step with evidence. It never edits code, and it keeps screenshots out of the main conversation. |

**Claude Code install:**
1. Copy `skills/beatsaber-playtest/` to `~/.claude/skills/`, and `agents/playtester.md` to `~/.claude/agents/`. For a single project, use that project's `.claude/` folder instead.
2. Replace `<repo>` in the skill with the absolute path of your clone.

Then ask, for example: *"Use the playtester agent to check that the new settings tab opens and nothing in it is truncated."*

**Other agents:** point them at `skills/beatsaber-playtest/SKILL.md` and this README. Everything they need is shell commands and reading PNG files.

**Tips for writing a good checklist for the agent:**
- One observable thing per step, such as "the Journal button opens a panel titled Journal".
- Say whether to build first, and which save files must be in `protect`.
- Name any debug keys your mod has in FPFC. Agents can press them with `key`.

## For agents: if you were linked this page
You are looking at AgentBridge, a tool that lets you launch Beat Saber on this Windows machine and see and drive it yourself. Follow these steps in order.

1. **Confirm the goal with the user** before installing, building or launching anything. Launching starts a game on their machine.
2. **Locate or get the repo.** If it isn't cloned yet, clone it, and note its absolute path (`<repo>` below).
3. **Check the plugin.** Each game folder you will use needs `Plugins/AgentBridge.dll` and SiraUtil.
   - If the DLL is missing, build it ([Install](#install)). You'll need the user's game folder for `AgentBridge.csproj.user`.
   - Ask for it. Don't guess paths.
4. **Check the config.** If `<repo>/scripts/bridge.config.json` doesn't exist, create it from `bridge.config.example.json` with the user's game folders ([Configure](#configure)). Add the save files of the mod under test to `protect`.
5. **Install the skill** if your harness supports skills ([Using it with an AI agent](#using-it-with-an-ai-agent)). Otherwise, read [`skills/beatsaber-playtest/SKILL.md`](skills/beatsaber-playtest/SKILL.md) now and follow it as your procedure.
6. **Run the playtest** as the skill describes. If you can spawn subagents, hand the playtest to one, as described in `agents/playtester.md`.
7. **Report back:** what you checked and how (text, flags, screenshots), what failed, and what FPFC can't verify.

Hard rules. These are not optional:
- Run `bridge.ps1 running` first. **Never close a Beat Saber you didn't launch.** If one is running, ask the user to close it.
- **Always launch with `-Sandbox`**, with the mod's save files in `protect`.
- Never run `restore` without asking the user: it rolls their save back.
- **Always finish with `bridge.ps1 quit`**, even after errors.
- Never copy `AgentBridge.dll` into a mod's release or package.
- A screenshot is evidence for your judgment, not proof. Tell the user to do a VR pass for anything about feel.

## The queue protocol
You don't need `bridge.ps1` to drive the plugin. Any client can use the queue directly. It lives in `<game>/UserData/AgentBridge/`.

1. To send a command, write a file to `cmd/<id>.json`. Write it to a temp name first, then rename it, so the plugin never reads half a command. The content is `{"cmd":"find","text":"Play"}`.
2. The plugin runs commands one at a time, in ordinal file-name order, on the main thread. It deletes each command file.
3. The plugin answers in `out/<id>.json`, which it writes to a temp name and renames.
   - Every result has `id`, `cmd`, `ok` and `frame`. A failure also has `error`.
   - `shot` also saves `out/<id>.png`.
4. Once the main menu (and, with `fpfc`, the FPFC camera) is up, the plugin writes `out/ready.json`.

To enable the plugin for one launch, write `{ "Enabled": true }` to `<game>/UserData/AgentBridge.json`. Start the game with the `fpfc` argument.

## Limits
- FPFC only: no headset view, controller motion, haptics or audio.
- Keys reach mods that read the legacy `UnityEngine.Input`, but not mods that read the new Input System directly.
- `look` and `press` need SiraUtil's FPFC camera (`SiraUtil.Tools.FPFC.SimpleCameraController`).
- Draw-order problems (scenery or other menus drawn over a panel) and contrast only show in screenshots.
- Windows and Steam only: the launcher sets the Steam app id and starts `Beat Saber.exe` directly.

## License
[MIT](LICENSE)
