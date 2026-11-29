# Override a task

Record the engineer's override of a task that failed an attempt, so the build logs the task's work as it is, with the engineer's reason as a departure.

- The engineer names the task (for example `T1`) and the reason after the command. If either is missing, ask for it, then end your turn.
- Follow only the outcome provided in context: the commits it logged, the departure, and the next step. The change's checks and review still run.
- Do not change, stage or commit files yourself, and do not start the task, unless the context dispatches it.
