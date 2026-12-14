---
description: Send and receive Claude Code sessions now
disable-model-invocation: true
---

Run this command and relay its output to the user:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "${CLAUDE_PLUGIN_ROOT}/scripts/run.ps1" sync
```

The first run can take several minutes: use a long timeout or run it in the background.
