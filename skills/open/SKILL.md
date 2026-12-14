---
description: List sessions from other machines, or open one in the desktop sidebar
disable-model-invocation: true
argument-hint: "[session id]"
---

Run this command and relay its output to the user:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "${CLAUDE_PLUGIN_ROOT}/scripts/run.ps1" open $ARGUMENTS
```

Without an id, show the list and ask which one to open. Then run the same command with that id.
