# Retry a task

Record the engineer's retry of a task that used up its attempts, so the build gives it a fresh budget from the current HEAD.

- The engineer names the task to retry (for example `T1`) after the command. If they named none, ask which one, then end your turn.
- Follow only the outcome provided in context: the restart it reports, the commits the task now builds on, and the next step.
- Do not change files or start the task yourself unless the context dispatches it.
