---
name: update-razorconsole
description: Update the RazorConsole fork (lib/RazorConsole, branch azsb) to the latest upstream main, drop customizations upstream replaced, rebase and fix our upstream PRs and their review comments, bump the submodule in an app PR, and optionally release. Use when asked to "update razorconsole", "rebase the fork", "check the upstream PRs" or similar.
---

# Update the RazorConsole fork

`lib/RazorConsole` is `zidad/RazorConsole`, branch `azsb`: one commit on `RazorConsole/RazorConsole` main. Each line of that commit's message is a customization with its upstream PR (`#N`) or fork issue (`zidad/RazorConsole#N`). Each customization also lives on its own branch off upstream main; azsb is those branches squashed.

## Rules

- Upstream (`RazorConsole/RazorConsole`): pushing to our own open PR branches is part of this task. New upstream issues, PRs or comments need the user's explicit OK; new ones go to the fork (`-R zidad/RazorConsole`)
- Never reply to review comments: fix the code, then hand the user a reply per comment
- Never push to an approved PR (`reviewDecision == APPROVED`): the ruleset drops the approval. Report it instead
- Where upstream fixed the same thing, keep upstream's version and drop ours, with its app workaround
- Self-review every upstream diff against the checklist in memory `feedback-upstream-review-patterns` (no ternaries, typed parameters, no hidden early returns, tests for default and edge cases, no sleeps)
- Sources are CRLF (`* text eol=crlf`): edit with tools that keep `\r\n`

## Steps

1. **State.** In `lib/RazorConsole`: `git fetch --all`. Remove stray worktrees (`git worktree list`; an earlier session left one at `upstream/main` inside the submodule, which makes `upstream/main` ambiguous: use `refs/remotes/upstream/main`).
   - Our PRs: `gh pr list -R RazorConsole/RazorConsole --author zidad --state all`
   - Fork branches: read the azsb commit message; each `zidad/RazorConsole#N` is a fork issue with a branch (`gh pr list -R zidad/RazorConsole`, `gh issue view N -R zidad/RazorConsole`)
   - What upstream merged since our base: `git log --oneline <azsb>~1..refs/remotes/upstream/main`
2. **Rebase each branch on its own**, in scratchpad worktrees (`git worktree add --detach <dir> refs/remotes/origin/<branch>`, then `git rebase refs/remotes/upstream/main`). Resolving per branch is easier than resolving the squashed azsb.
3. **Obsolete?** For each customization, read what upstream changed in the same files. Drop it when upstream covers it (close its fork issue with the upstream commit; ask before closing an upstream PR). Examples: upstream's FramePresenter (#504) merges frame requests in a bounded channel, which replaced our animation-tick skip; upstream's FocusManager sequence guard (#500) replaced our `OrderedObserver`.
4. **Review comments.** For each open upstream PR: issue comments, reviews and line comments (`gh api repos/RazorConsole/RazorConsole/pulls/N/comments`, `.../reviews`, `.../issues/N/comments`). Any comment without a fix: fix it on the branch; list a suggested reply for the user.
5. **Test each branch:** `dotnet test src/RazorConsole.Tests/RazorConsole.Tests.csproj -f net11.0`, and `dotnet format RazorConsole.slnx --verify-no-changes`. Compare failures with a worktree on plain upstream main: known local-only failures are `PtyTerminalTests.StartAsync_AppliesEnvironmentOverrides_AndWorkingDirectory`, `CliEndToEndTests.ACrashedApp_ReportsItsReasonInProcessExited` and `McpEndToEndTests.OnlyProtocolReachesStdout_AndAnAppThatCannotStartIsAnErrorResult`. Local runs cover net11 only; CI also runs net8-10.
6. **Push** each changed branch: `git push origin "${sha}:refs/heads/${branch}" "--force-with-lease=${branch}:${old}"` (upstream PR branches live in the fork; in zsh write `${sha}`, since `$sha:r...` is a modifier).
   **Upstream CI must be green on every open PR** of ours, not only the ones pushed now: `gh pr checks N -R RazorConsole/RazorConsole --watch` for each. Required: Build and test ubuntu, windows and macos, Verify formatting (`Deploy preview` fails on fork PRs; ignore it). A failure: read the job log (`gh api --allow-escape-sequences repos/RazorConsole/RazorConsole/actions/jobs/<id>/logs`); a flake gets one rerun (`gh run rerun <id> --failed`; if refused, report it), anything else is fixed on the branch and pushed again. CI runs net8-11, local runs net11 only, so a net8/9-only failure needs the log. Don't go on to the release while any is red or pending.
7. **Build azsb:** on upstream main, cherry-pick every remaining branch, plus the fork-only build commit (net11 packages, BL0012 off) if upstream still lacks it, then `git reset --soft refs/remotes/upstream/main && git commit` with a message listing the customizations by area and their PR/issue. Run the fork tests, then push `<sha>:refs/heads/azsb` with `--force-with-lease=azsb:<old>`.
8. **App PR** (one open app PR at a time; check `gh pr list`): branch off origin/main, check out the new azsb in the submodule, remove app workarounds for dropped customizations, run `dotnet build ServiceBusConsole.slnx -warnaserror` and `dotnet test --solution ServiceBusConsole.slnx --max-parallel-test-modules 1`, run the real app (`dotnet run --project src/ServiceBusConsole.Azsb`, emulator) and check focus, tables, key handling and animations. Commit `Update RazorConsole to <upstream sha>` with a bullet per change, open a draft PR, wait for CI.
9. **Release** only when the user asked for it in this request: merge the app PR (squash) once its CI and every upstream PR's build (step 6) are green, then `git tag vX.Y.0 origin/main && git push origin vX.Y.0` (minor: bump Y from `git tag --sort=-v:refname | head -1`). Watch `publish.yml` to the GitHub release.
10. **Report:** per upstream PR, what changed, CI state and suggested replies; dropped customizations; app PR and release links. Update memory `project-razorconsole-submodule-branch` with the new state.
