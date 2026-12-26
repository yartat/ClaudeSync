# ClaudeSync

A Claude Code plugin that carries your sessions between Windows computers through a **private** git repository: start a conversation on one machine, continue it on another, even when the project lives in a different folder there.

> Transcripts are stored as plain text (gzip, not encryption). Any password or key you pasted into a conversation ends up in the data repository. Keep it private.

## Requirements

On every machine: Windows, .NET SDK 10 or newer, git with access to your data repository, Claude Code 2.1.285 or newer signed in (`claude auth login`). `gh` is optional; with it, setup refuses a public data repository.

Create an empty **private** repository for the data (for example `ClaudeSync-data`). This repository holds only the plugin code.

## Install

```powershell
claude plugin marketplace add yartat/ClaudeSync
```

```powershell
claude plugin install sync@claudesync
```

Then, in a new session, run `/sync:setup <private repo url> <machine name>`, add any missing projects or old paths with `/sync:link`, and run `/sync:now`. Automatic syncing starts only after that first run, which can take several minutes.

Projects whose session folder is a link (junction or symlink, for example into OneDrive) are not synced: two tools writing the same transcripts fork them over and over. Run `migrate` to turn the links into real folders.

## Commands

| Command | What it does |
|---|---|
| `/sync:setup <url> <machine>` | connects this machine to the data repository |
| `/sync:now` | sends and receives now |
| `scripts/run.ps1 exclude <full session id>` | stops syncing a session on every machine; local copies stay |
| archiving a session in the desktop app | the next sync excludes it the same way; unarchiving does not bring it back (delete its line from `excluded.txt` in the data repository) |
| `/sync:status` | last sync, errors, linked and unlinked projects |
| `/sync:link <folder> [--key name] [--alias old-folder]` | says where a project lives on this machine |
| `/sync:open [id]` | lists sessions from other machines, opens one in the desktop sidebar |

Sessions also arrive for `/resume` from their project folder.

## How it behaves

- Pull happens when a session starts; push happens after a reply, at most every two minutes, in the background.
- Projects are matched by their git remote. A folder without a remote needs `/sync:link --key <name>` on each machine.
- If one session was continued on both machines, both copies are kept: the repository's one keeps the id, yours becomes a new session marked with the machine name.
- A session that is open, or was written in the last two minutes, is never overwritten.
- Nothing deleted on one machine is deleted on another.

Synced: transcripts, their subagent and tool-result files, memory of each project's root folder, prompt history.
Not synced: project code, settings, plugins, MCP servers, sign-in files. Files over 50 MB inside a session folder are skipped.

## Coming from linked folders

If your project folders under `%USERPROFILE%\.claude\projects` are junctions into OneDrive, turn them back into real folders after `/sync:setup`. Close other Claude sessions first. The first command only lists; the second does it. Link targets are read, never changed.

```powershell
dotnet "$env:USERPROFILE\.claude\claude-sync\bin\ClaudeSync.dll" migrate
```

```powershell
dotnet "$env:USERPROFILE\.claude\claude-sync\bin\ClaudeSync.dll" migrate --apply
```

If a session carries the folder another machine used, add it with `--alias` so both copies are recognised as one.

## Troubleshooting

`%USERPROFILE%\.claude\claude-sync\log.txt` has the errors, `build.log` the last build.

## Development

```powershell
dotnet test ClaudeSync.slnx
```

Design and plan: `docs/superpowers/`.
