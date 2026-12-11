# Notes: background processes

What each step of the [plan](2026-12-10-background-processes.md) learned that later steps need.

## Step 1: End everything a command started

- **For steps 2 and 3**: `ProcessGroup.Attach(process, endsWithApp)` never fails. Call it right after the start. The group doesn't own the process, so dispose that after the group. `HasRunning` is null without a job, also on Windows if the process had already ended when it was attached. `Kill` can be called again, also with nothing left, but doesn't wait: poll `HasRunning` until it is false. Disposing a group with `endsWithApp` ends everything in it, so keep it as long as anything may run.
- **Decision**: `Kill` ends the process tree first and then the job, on Windows too. The plan only has the job there, but this also reaches what the shell started before it was in the job.
- **The comments on long commands in Git Bash** gave the missed programs as the reason for not sending every command through the input. That is gone. The reasons left are `$REPLY` and `eval:` in syntax errors.
- **In tests**: `SlowPrograms`, which the plan doesn't have, gives commands that run for a minute, also without a parent, and finds them by a number in their command line. It ends what is left when disposed. Looking for them starts PowerShell and takes about half a second. Trying to delete the folder a program runs in doesn't show whether it runs: with `sleep` from Git Bash the folder could be deleted.
- **The tests** are now 1,336 passed and 78 skipped, in about 4.8 minutes. Timeouts of several commands are tested at once, to save time.
