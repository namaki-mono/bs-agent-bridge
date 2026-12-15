---
name: beatsaber-playtest
description: Launch Beat Saber in FPFC and see and drive it through the AgentBridge plugin - screenshots you read, camera look and close-ups, real laser clicks on UI, synthetic keys, hierarchy and text-overflow dumps, log tails, and a sandbox that restores the mod's save afterwards. Use to check that a Beat Saber mod change works and looks right in the real game before asking the user to test, to iterate on UI layout or visuals, or to review a mod's UI.
---

# Beat Saber playtest via AgentBridge

AgentBridge is a mod-agnostic, developer-only BSIPA plugin. `scripts/bridge.ps1` in the AgentBridge repo launches the game, sends commands to the plugin through a file queue, and quits. The full command reference is in that repo's README.md. Read it once if you need an argument that isn't listed here.

In this file, `<repo>` means the absolute path of the AgentBridge checkout, for example `C:/src/BSAgentBridge`.

## Delegating
If your harness has subagents, run playtests in one (see `agents/playtester.md` in the repo). Give it a numbered checklist and any setup. It reports PASS/FAIL per step, so screenshots stay out of the main context. Drive the game yourself only for a quick look of one or two commands.

## Pre-flight (once per session)
1. `<repo>/scripts/bridge.config.json` exists. If it doesn't, ask the user for their game folders, then create it from `bridge.config.example.json`.
   - `games` maps a name (usually the game version) to an install folder that contains `Beat Saber.exe`.
   - `defaultGame` is used when `-Game` is omitted.
2. The game's `Plugins` folder contains `AgentBridge.dll`, and SiraUtil is installed. `launch` fails with a clear message if the DLL is missing.
3. The `protect` list in the config names the `UserData` files of the mod under test, so `-Sandbox` restores them afterwards. Add them if they're missing.
4. Steam is running.

## Calling the script
Shell state does not carry over between tool calls, so start each call with the setup lines.

Bash (Git Bash on Windows):
```bash
export MSYS_NO_PATHCONV=1   # otherwise Git Bash rewrites path=/Wrapper/... into a Windows path
B="powershell -NoProfile -ExecutionPolicy Bypass -File <repo>/scripts/bridge.ps1"
$B running
$B launch -Sandbox                 # default game; or -Game <name from config>
$B send wait text=Solo timeout=20  # menu buttons appear a moment after ready
$B send shot                       # prints "png: <path>": open that image to see it
$B quit
```
PowerShell:
```powershell
$B = '<repo>\scripts\bridge.ps1'
& $B launch -Sandbox
& $B send shot
& $B quit
```

- **Arguments** are `key=value`. Values that parse as JSON are sent as JSON (`at=[0,1.5,3]`, `seconds=0.8`, `inactive=true`). Quote values that contain spaces: `"text=Free Play"`. `text`, `path`, `name`, `key` and similar always stay strings.
- **Results** are readable by default: one line per object for `find` and `tree`, `ok …` for everything else. A failure prints `error: …` and exits with code 1. Add `-Raw` to get the JSON.
- **Timeouts:** long `wait`s get a longer script timeout automatically. `-Timeout N` overrides it.

## Safety rules (always)
- Run `$B running` before you build or launch. If it reports a game *not* launched by the bridge, the user is playing. **Never close it**: stop and ask the user. `quit` only ever touches the game the script launched.
- Always launch with `-Sandbox`, so testing never changes the player's save. If you launched without it, say which save data the session changed.
- A leftover sandbox (an earlier session died before `quit`) blocks the next launch. `$B restore` rolls the save back to that session's start, so **ask the user first**.
- Always end with `$B quit`, even after a failure.

## The loop
1. **Close the game before building.** The mod's DLL is locked while the game runs.
2. Build the mod under test. Its normal build should copy the DLL into the game's `Plugins` folder.
3. Launch: `$B launch -Game <name> -Sandbox`. If launch fails, it prints the log tail. Then run `$B send wait text=<a menu text> timeout=20`.
4. Look:
   - `$B send shot` saves a screenshot. Open the PNG path it prints.
   - Close-up: `$B send look path=… distance=0.8` (or `text=…`) puts the camera square on in front of the object, curved canvases included.
   - Back to the player's spot: `$B send look home=true`.
   - Plain aiming: `turn=[dYaw,dPitch]` (positive pitch looks down), `yaw=… pitch=…`, or `at=[x,y,z]`.
5. Act:
   - UI: `$B send press text=Play` aims the laser and clicks, like a player. `$B send click path=…` sends the pointer events directly: use it when aiming is blocked or the target is off-screen.
   - A label next to its clickable (such as a caption under a cover image) works too: the single clickable beside it is used.
   - Both fail on `hidden` (faded-out) or `blocked` targets, rather than report a click that did nothing.
   - Keys: `$B send key key=R` taps, `key=Space seconds=0.8` holds, and `action=down` / `action=up` hold a key across other commands. `$B send mouse button=0` is the FPFC trigger.
   - React to the game: `$B send wait path=<indicator> timeout=20`, then `key`.
6. Check:
   - `$B send find text=…` gives the path, size, world and screen points, and the clickable the object belongs to.
   - `$B send tree path=… depth=6` shows flags in `{…}`: `off`, `hidden`, `blocked`, `disabled`, `collapsed`, `truncated`, `spills width` / `spills height`.
   - `$B log -Grep <ModName> -Lines 40` shows errors and state logs.
7. `$B quit` closes the game, disables the bridge and restores the sandbox. Fix the mod, then repeat. If the change touches version-sensitive APIs, repeat on each game version in the config.

## Reviewing a mod's UI
1. Find the mod's panels: `find` by a visible text, or `find component=FloatingScreen` for world-space panels.
2. For each panel: `look path=<panel> distance=0.8`, then `shot`, then `tree` for its flags.
3. Open every state that looks different: dropdowns, tabs, detail pages, popups.
4. Treat flags as hints, not verdicts. Some problems only show in screenshots: draw order (scenery or other menus drawn over a panel), contrast against the background, overlaps between panels, and things too small to read from the player's spot. Look from `home` as well as up close.

## Tips
- **Text before pixels.** `find`, `tree` flags and `log` are cheap and exact. Take a `shot` only when a step needs a visual judgment, and use `width=960` unless you need detail.
- Screenshots default to 1280 px wide. `find` and `tree` give screen points in full-resolution pixels, so multiply them by the shot's `scale`.
- Inactive objects are left out by default. Pass `inactive=true` to see them, such as a panel that hasn't opened yet.
- Many mods have FPFC debug keys. Check the project's agent notes (CLAUDE.md, AGENTS.md or README) and drive them with `key`.
- Chain related commands in one shell call, and keep each call short.
- If a command times out, the game may be loading or frozen. Check with `$B log -Lines 40`.

## Be honest about the limits
This is FPFC (first-person flying camera on the desktop): there is no headset view, no real controller swings, no haptics and no audio. Keys only reach mods that read the legacy `UnityEngine.Input`. Judging a screenshot is your opinion, not proof. Report what you checked this way, and ask the user for a VR pass on anything that depends on feel.
