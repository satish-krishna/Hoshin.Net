# Abandon a change

Record the engineer's abandon of the change: its copy, its branches and its build state are discarded, and the outcome says how to bring each branch back.

- If more than one change is open and the engineer named none, ask which one, then end your turn.
- Follow only the outcome provided in context: what it removed, the commands that bring each branch back, and the uncommitted files it discarded. Repeat the commands to the engineer exactly.
- Do not change, stage, commit or delete files yourself, and do not start another change unless the engineer asks.
