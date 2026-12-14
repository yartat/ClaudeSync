---
description: Connect this machine to the private git repository that holds synced sessions
disable-model-invocation: true
argument-hint: "<private repo url> <machine name>"
---

Run this command and relay its output to the user:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "${CLAUDE_PLUGIN_ROOT}/scripts/run.ps1" setup $ARGUMENTS
```

Both arguments are required; ask for any that is missing. Never create the repository yourself.
