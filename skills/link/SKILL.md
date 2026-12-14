---
description: Link a synced project to a folder on this machine
disable-model-invocation: true
argument-hint: "<folder> [--key name] [--alias old-folder]"
---

Run this command and relay its output to the user:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "${CLAUDE_PLUGIN_ROOT}/scripts/run.ps1" link $ARGUMENTS
```

--alias names a folder the same project had on another machine, for sessions copied by hand.
