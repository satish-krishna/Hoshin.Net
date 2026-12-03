# Pass condition 1's commit check: the change branch holds, in order, the documents commit and, per task, a stubs commit, a test: commit and an
# implementation commit, and nothing else. Prints the branch's commits and PASS or FAIL.
# Usage: scripts/check-branch.ps1 -Repo <path> -Change <id> -Tasks <n>
param([Parameter(Mandatory)] [string] $Repo, [Parameter(Mandatory)] [string] $Change, [Parameter(Mandatory)] [int] $Tasks)

$subjects = @(git -C $Repo log --reverse --format=%s "main..change/$Change")
$subjects | ForEach-Object { Write-Host "  $_" }

$expected = @('^docs\(change\): ')
for ($t = 1; $t -le $Tasks; $t++) { $expected += "^chore\(stubs\): T$t ", "^test: T$t ", "^fix: T$t " }

$ok = $subjects.Count -eq $expected.Count
for ($i = 0; $ok -and $i -lt $expected.Count; $i++) { if ($subjects[$i] -notmatch $expected[$i]) { $ok = $false } }
if ($ok) { Write-Host "PASS: $($subjects.Count) commits in the expected order" } else { Write-Host "FAIL: expected $($expected.Count) commits matching $($expected -join ' , ')" }
