# ClaudeSync Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Claude Code plugin that carries sessions, project memory, prompt history and the project list between two Windows machines through a private git repository.

**Architecture:** One .NET console app does all the work; the plugin's hooks and skills only launch it. The data repo is a tool-owned clone: each sync does `fetch` + `reset --hard` to the remote, writes the local differences on top, commits and pushes, so git never merges. Transcripts are stored in a canonical form (project root replaced by `$PROJECT`) as append-only gzip parts.

**Tech Stack:** C#, .NET 10 (`net10.0`), no third-party packages in the app; xUnit in the test project only; git CLI; Windows PowerShell 5.1 for the launcher.

**Spec:** `docs/superpowers/specs/2026-12-14-claude-sync-design.md`

## Global Constraints

- `net10.0`; must build with SDK 10 or newer (this machine has SDK 11.0.101).
- Windows only. Launcher script must run on Windows PowerShell 5.1.
- App state lives under `<claude>/claude-sync/` (`config.json`, `state.json`, `repo/`, `bin/`, `log.txt`); `<claude>` is `CLAUDE_CONFIG_DIR` if set, else `%USERPROFILE%\.claude`.
- Read only from `<claude>/projects/<dir>/{*.jsonl, <session-id>/**, memory/**}` and `<claude>/history.jsonl`. Never `.credentials.json`, never `.claude.json`, never the desktop app's index.
- Message text is never edited; only the top-level `cwd` and `sessionId` values of a record.
- Nothing is deleted on any machine as a result of sync.
- Hooks must never fail the Claude session: exit code 0 always, errors go to `log.txt`.
- The data repo must be private; ClaudeSync itself (public) holds code only. Tests and docs contain no real transcripts, user names or e-mail addresses.

## Review Focus

1. The same session already exists on both machines with another machine's paths inside (copied through OneDrive): it must be recognised as identical, not forked. (Task 3 aliases, Task 4 test)
2. A transcript still being written: a half-written last line is never synced. (Task 4)
3. A transcript rewritten rather than appended (compaction, relocation): one fork at most, the next sync changes nothing. (Task 4)
4. No network or rejected push: the session continues, local files stay intact, the next sync catches up. (Task 6)
5. Project paths with spaces, Cyrillic, or a lower-case drive letter (`c:\` vs `C:\`): same project, exact round trip. (Task 2)

## File Structure

```
.claude-plugin/plugin.json        plugin "sync", version
.claude-plugin/marketplace.json   the repo is its own marketplace (source "./")
hooks/hooks.json                  SessionStart, Stop
skills/{setup,now,status,link,open}/SKILL.md    /sync:setup, /sync:now, ...
scripts/run.ps1                   build if stale, then run the dll
src/ClaudeSync/                   Program.cs, Paths.cs, Records.cs, Projects.cs,
                                  Sessions.cs, Extras.cs, Git.cs, SyncEngine.cs, Commands.cs
tests/ClaudeSync.Tests/           one test file per source file
ClaudeSync.slnx
```

---

### Task 1: Plugin skeleton and the three unknowns

**Files:** Create: `.claude-plugin/plugin.json`, `.claude-plugin/marketplace.json`, `hooks/hooks.json`, `scripts/run.ps1`, `src/ClaudeSync/{ClaudeSync.csproj,Program.cs}`, `tests/ClaudeSync.Tests/ClaudeSync.Tests.csproj`, `ClaudeSync.slnx`

**Interfaces:** Produces: `run.ps1 <verb> [args...]` runs `<claude>/claude-sync/bin/ClaudeSync.dll <verb> [args...]`; `run.ps1 -Detached <verb>` starts it hidden and returns at once, passing stdin's `session_id` as `--current <id>`.

- [ ] **Step 1:** Create the solution (`dotnet new console -f net10.0`, `dotnet new xunit -f net10.0`, `dotnet new sln`, reference app from tests). `Program.cs` for now appends its arguments and the time to `<claude>/claude-sync/log.txt`; with verb `sleep` it waits 60 s and logs again.
- [ ] **Step 2:** `plugin.json`: `{"name":"sync","version":"0.1.0","description":"Sync Claude Code sessions between machines through a private git repo"}`. `marketplace.json`: name `claudesync`, one plugin `sync` with `"source":"./"`.
- [ ] **Step 3:** `run.ps1`: if `bin\ClaudeSync.dll` is missing or `bin\version.txt` differs from `plugin.json` version, run `dotnet publish <root>\src\ClaudeSync -c Release -o <bin>` and write `version.txt`; then `dotnet <dll> <args>`. Catch everything, always `exit 0`.
- [ ] **Step 4:** `hooks.json`: `SessionStart` (timeout 120) and `Stop` (timeout 60), each `{"type":"command","command":"powershell.exe","args":["-NoProfile","-ExecutionPolicy","Bypass","-File","${CLAUDE_PLUGIN_ROOT}/scripts/run.ps1", ...]}` with `hook start` and `-Detached sleep` for the probe.
- [ ] **Step 5:** Run `claude plugin validate .` — expected: no errors.
- [ ] **Step 6 (probe, with the user):** install from the local folder (`claude plugin marketplace add D:\Work\My\Projects\Development\ClaudeSync`, `claude plugin install sync@claudesync`), open a session in the desktop app, send one message, close the session at once. Expected in `log.txt`: a `hook start` line, and both `sleep` lines 60 s apart (the detached process survived).
- [ ] **Step 7 (probe):** from a process with no terminal (the session's Bash/PowerShell tool), run `Start-Process claude -ArgumentList '--desktop','--resume','<id of a throwaway CLI session>' -WorkingDirectory <its project>`. Expected: the session appears in the sidebar. Record both probe results at the bottom of the spec. If either fails, stop and report before Task 2.
- [ ] **Step 8:** Commit `feat: plugin skeleton and launcher`.

### Task 2: Paths and record rewriting

**Files:** Create: `src/ClaudeSync/{Paths.cs,Records.cs}`, `tests/ClaudeSync.Tests/{PathsTests.cs,RecordsTests.cs}`

**Interfaces:** Produces:
- `record ClaudePaths(string Root)` with `static ClaudePaths Detect()`, `Projects`, `History`, `SyncDir`.
- `static string Paths.ProjectDirName(string cwd)` — every non-ASCII-alphanumeric char becomes `-`.
- `static string? Paths.ToCanonical(string cwd, IReadOnlyList<string> roots)` — `$PROJECT` or `$PROJECT/sub/dir`; `null` if outside all roots. Ignores case, matches whole segments, longest root wins.
- `static string? Paths.ToLocal(string canonical, string root)`
- `static byte[] Records.Rewrite(ReadOnlySpan<byte> line, Func<string,string?>? cwd = null, Func<string,string?>? sessionId = null)` — replaces only the bytes of those top-level string values; `null` from a func keeps the value. Use `Utf8JsonReader` token offsets and splice; encode new values with `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`. A line that is not a JSON object is returned unchanged.

- [ ] **Step 1: Failing tests**

```csharp
Assert.Equal("D--Work-My-Projects-MediaToolkit-NET", Paths.ProjectDirName(@"D:\Work\My\Projects\MediaToolkit.NET"));
Assert.Equal("$PROJECT/src", Paths.ToCanonical(@"c:\Work\Мій проект\src", [@"C:\Work\Мій проект"]));
Assert.Null(Paths.ToCanonical(@"C:\Work\app2", [@"C:\Work\app"]));
Assert.Equal(@"D:\x y\src", Paths.ToLocal("$PROJECT/src", @"D:\x y"));
// round trip is byte-exact; a nested "cwd" and the message text are untouched
var line = """{"type":"user","message":{"cwd":"C:\\a","content":"C:\\a <b> ї"},"cwd":"C:\\a\\Мій","sessionId":"s1"}"""u8.ToArray();
var canon = Records.Rewrite(line, c => Paths.ToCanonical(c, [@"C:\a"]));
Assert.Contains("\"cwd\":\"$PROJECT/Мій\"", Encoding.UTF8.GetString(canon));
Assert.Equal(line, Records.Rewrite(canon, c => Paths.ToLocal(c, @"C:\a")));
```

- [ ] **Step 2:** `dotnet test` — expected FAIL (types missing).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `dotnet test` — PASS.
- [ ] **Step 5:** Commit `feat: path canonicalisation and record rewriting`.

### Task 3: Configuration and project identity

**Files:** Create: `src/ClaudeSync/Projects.cs`, `tests/ClaudeSync.Tests/ProjectsTests.cs`

**Interfaces:** Produces:
- `record ProjectLink(string Root, List<string> Aliases)` — `Roots` = `Root` + `Aliases`.
- `record Config(string RepoUrl, string Machine, Dictionary<string,ProjectLink> Projects)` with `Load(ClaudePaths)`, `Save(ClaudePaths)` (System.Text.Json).
- `record LocalProject(string Key, string Dir, string Cwd)` — `Dir` is the folder under `projects`.
- `static string Projects.KeyFromRemote(string url)`
- `static List<LocalProject> Projects.Discover(ClaudePaths, Config, Func<string,string?> remoteOf)` — for each folder under `projects` (skip names matching `scratch-workspaces|AppData-Local-Temp|claude-worktrees`), take the first `cwd` found in its newest `.jsonl`; match a configured root/alias first, else `remoteOf(cwd)`; folders with neither are not returned.

- [ ] **Step 1: Failing tests** — `KeyFromRemote` gives `github.com__owner__repo` for `git@github.com:Owner/Repo.git`, `https://github.com/owner/repo` and `ssh://git@github.com/owner/repo.git`; `Discover` over a temp tree finds a project by alias although its `cwd` does not exist on disk, and omits a `scratch-workspaces` folder; `Config` round-trips.
- [ ] **Step 2:** `dotnet test` — FAIL.
- [ ] **Step 3:** Implement. A non-git project gets a key only through `link` (slug of the name the user gives).
- [ ] **Step 4:** `dotnet test` — PASS.
- [ ] **Step 5:** Commit `feat: config and project identity`.

### Task 4: Session sync

**Files:** Create: `src/ClaudeSync/Sessions.cs`, `tests/ClaudeSync.Tests/SessionsTests.cs`

**Interfaces:** Consumes: `Records.Rewrite`, `Paths`, `ProjectLink`. Produces:
- `enum SessionResult { Same, Pushed, Pulled, Forked, Skipped }`
- `static SessionResult Sessions.Sync(string? localFile, string repoSessionDir, ProjectLink link, string localProjectsDir, string machine, bool busy)`

Rules: L = complete (`\n`-terminated) local lines, canonicalised with `link.Roots`; R = concatenation of `NNNN.jsonl.gz` parts in name order.
- L == R → `Same`.
- R is a prefix of L → write L minus R as the next part → `Pushed`.
- L is a prefix of R, or no local file → write `ToLocal(R, link.Root)` via temp file + rename into `localProjectsDir/ProjectDirName(cwd of the first record that has one)` → `Pulled`.
- otherwise → copy the local lines to a new GUID session id (rewrite `sessionId`), append `{"type":"custom-title","customTitle":"<last title or first 8 of old id> (<machine>)","sessionId":"<new>"}`, copy the `<id>/` folder, then pull R into the old id → `Forked`. `SyncEngine` pushes the new id as an ordinary local session, on this pass or the next.
- `busy` (current session, or written less than 2 minutes ago): may return `Pushed` or `Same`; anything that would overwrite returns `Skipped`.
- A project dir name over 200 chars → `Skipped` with a log line.

- [ ] **Step 1: Failing tests**, two temp "machines" A (`C:\a\app`) and B (`D:\b\app`) sharing one repo dir:
  - `PushThenPullOnOtherMachineRewritesCwd` → B's file is in `projects/D--b-app`, its `cwd` is `D:\b\app`.
  - `AppendAddsOnlyOnePart` → second push creates `0002.jsonl.gz` holding only the new lines.
  - `PartialLastLineIsNotSynced`.
  - `CopiedSessionWithForeignPathsIsSame` — B has A's file byte for byte, `C:\a\app` in `Aliases` → `Same`.
  - `DivergedForksOnceAndSettles` → `Forked`; old id equals A's content, new file holds B's lines with title ending `(B)`; a second pass over both ids returns `Pushed` for the new one once, then `Same` for both.
  - `BusyFileIsNeverOverwritten`.
- [ ] **Step 2:** `dotnet test` — FAIL.
- [ ] **Step 3:** Implement. Compare as lists of byte lines; no hashing needed.
- [ ] **Step 4:** `dotnet test` — PASS.
- [ ] **Step 5:** Commit `feat: append-only session sync with forking`.

### Task 5: Session files, memory, history

**Files:** Create: `src/ClaudeSync/Extras.cs`, `tests/ClaudeSync.Tests/ExtrasTests.cs`

**Interfaces:** Produces:
- `static void Extras.SyncFiles(string localSessionDir, string repoFilesDir)` — both ways: copy when missing or the other side is longer; skip files over 50 MB and log them.
- `static void Extras.SyncMemory(string localDir, string repoDir, Dictionary<string,string> baseHashes, string keyPrefix, string machine, Func<string,DateTimeOffset> repoTime)` — local equals base → take repo; repo equals base → take local; both changed → newer wins, loser saved as `<name>.<machine>.md`. `baseHashes` (SHA-256) is updated; persisted in `state.json`.
- `static void Extras.SyncHistory(string historyFile, string repoHistoryDir, string machine, Config config)` — write own entries of linked projects to `history/<machine>.jsonl` with `project` canonical and an added `projectKey`; append other machines' entries to the local file when `timestamp`+`sessionId`+`display` is new, with `project` localised and `projectKey` removed.

- [ ] **Step 1: Failing tests** — file copied both ways and never deleted; memory: each of the three cases, plus "deleted locally comes back"; history: entry from A appears once on B with B's path after two syncs; an entry of an unlinked project never reaches the repo; a `.credentials.json` placed in the fake `<claude>` never appears in the repo.
- [ ] **Step 2:** `dotnet test` — FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** `dotnet test` — PASS.
- [ ] **Step 5:** Commit `feat: sync session files, memory and history`.

### Task 6: Git and the sync pass

**Files:** Create: `src/ClaudeSync/{Git.cs,SyncEngine.cs}`, `tests/ClaudeSync.Tests/SyncEngineTests.cs`

**Interfaces:** Produces:
- `record Git(string Dir)` with `(int Code, string Out) Run(params string[] args)`.
- `record SyncReport(int Pushed, int Pulled, int Forked, List<string> Unlinked, string? Error)`
- `static SyncReport SyncEngine.Run(ClaudePaths, string? currentSessionId)`

Order: take `sync.lock` (`FileShare.None`; if held, return) → `git fetch` → `reset --hard origin/<branch>` and `clean -fd` (skip while the remote is empty) → for every key in the config or in `projects.json`: sessions, files, memory → history → update `projects.json` → `add -A`, commit `sync <machine>`, `push`; on rejection repeat from `fetch`, at most 3 times. Keys in the repo with no local link go to `Unlinked`. If `fetch` fails, stop with `Error` before touching local files.

- [ ] **Step 1: Failing tests** (two `ClaudePaths` in temp dirs, one `git init --bare` remote):
  - `SessionTravelsAToBAndBack` — A sync, B sync, append on B, B sync, A sync → A has B's lines with A's paths, no line lost.
  - `ConcurrentPushRetries` — a commit lands on the remote between fetch and push → both sessions end up in the repo.
  - `OfflineLeavesLocalUntouched` — remote path removed → `Error` set, local files byte-identical.
  - `UnlinkedProjectIsReported`.
- [ ] **Step 2:** `dotnet test` — FAIL.
- [ ] **Step 3:** Implement. Set `core.autocrlf=false` in the clone.
- [ ] **Step 4:** `dotnet test` — PASS.
- [ ] **Step 5:** Commit `feat: git-backed sync pass`.

### Task 7: Commands, hooks and the background worker

**Files:** Create: `src/ClaudeSync/Commands.cs`, `tests/ClaudeSync.Tests/CommandsTests.cs`, `skills/{setup,now,status,link,open}/SKILL.md`; Modify: `Program.cs`, `hooks/hooks.json`

**Interfaces:** Verbs: `setup <repoUrl> <machine>`, `sync [--current <id>]`, `status`, `link <path> [--key <key>] [--alias <oldRoot>]`, `open [<sessionId>]`, `migrate [--apply]`, `hook start`, `worker [--current <id>]`.

- `setup`: refuse if `gh repo view <url> --json visibility` says `PUBLIC` (warn if it cannot be checked); clone to `claude-sync/repo`; save config; link discovered projects.
- `hook start`: read `session_id` from stdin, run a sync; print one line only when something arrived, is unlinked or failed (it enters Claude's context). Not configured → silent.
- `worker` (from `Stop`, detached): touch `pending`; if another worker holds `worker.lock`, exit; else loop — wait until 2 minutes since the last sync, sync, repeat while `pending` is newer than that sync's start. This guarantees the last turn is pushed.
- `status`: last sync and error, unlinked keys, sessions pulled since the last `open`.
- `open`: without id, list recent pulled sessions (id, title, project); with id, `Process.Start` `claude --desktop --resume <id>` with `UseShellExecute=true` in the session's project folder (the way Task 1 proved).

- [ ] **Step 1: Failing tests** — `WorkerSyncsTrailingTurn` (inject clock and sync func: a `pending` touched during a sync causes exactly one more); `SetupRefusesPublicRepo`; `HookStartIsSilentWhenNotConfigured`; `OpenBuildsCommandInProjectFolder`.
- [ ] **Step 2:** `dotnet test` — FAIL.
- [ ] **Step 3:** Implement; switch `Stop` to `-Detached worker`; each `SKILL.md` (with `disable-model-invocation: true`) says which `run.ps1` verb to run and to relay its output.
- [ ] **Step 4:** `dotnet test` and `claude plugin validate .` — PASS.
- [ ] **Step 5:** Commit `feat: commands, hooks and background worker`.

### Task 8: Migration off the junctions, README, two-machine check

**Files:** Modify: `Commands.cs`, `README.md`; Test: `tests/ClaudeSync.Tests/MigrateTests.cs`

**Interfaces:** `migrate` lists directory junctions under `projects`; `--apply` replaces each with a real folder: copy target to `<name>.migrating`, verify file count and sizes, delete the link only (non-recursive `Directory.Delete`), rename. A junction with a missing target is reported and left alone. Targets are never modified.

- [ ] **Step 1: Failing test** — `MigrateReplacesJunctionAndKeepsTarget` (create with `cmd /c mklink /J` from the test), `BrokenJunctionIsLeft`.
- [ ] **Step 2:** `dotnet test` — FAIL.
- [ ] **Step 3:** Implement; README: prerequisites (.NET 10 SDK, git, `claude auth login`, a private data repo), install commands, the five skills, what is and is not synced, the plain-text warning.
- [ ] **Step 4:** `dotnet test` — PASS.
- [ ] **Step 5 (with the user):** run `migrate`, review the list, `migrate --apply`; set up both machines; carry one real session A → B (open in sidebar, add a message) → A.
- [ ] **Step 6:** Commit `feat: junction migration and docs`.
