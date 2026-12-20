---
name: update-razorconsole
description: Update RazorConsole (the RazorConsole.Core and RazorConsole.Testing nightly NuGet packages) to the newest nightly, keep our upstream PRs (fix/* branches in the zidad/RazorConsole fork) rebased with their review comments addressed, bump the packages in an app PR, and optionally release. Use when asked to "update razorconsole", "check the upstream PRs" or similar.
---

# Update RazorConsole

The app uses RazorConsole's nightly packages (`1.0.0-alpha.<date>-<time>`), one version for `RazorConsole.Core` and `RazorConsole.Testing` in `Directory.Packages.props`. Our changes to RazorConsole are upstream PRs from `fix/*` branches off upstream main in the `zidad/RazorConsole` fork (`~/code/zidad/RazorConsole`, or a scratchpad clone).

## Rules

- Upstream (`RazorConsole/RazorConsole`): pushing to our own open PR branches is part of this task. New upstream issues, PRs or comments need the user's explicit OK; new ones go to the fork (`-R zidad/RazorConsole`)
- Never reply to review comments: fix the code, then hand the user a reply per comment
- Never push to an approved PR (`reviewDecision == APPROVED`): the ruleset drops the approval. Report it instead
- Where upstream fixed the same thing, keep upstream's version and drop ours, with its app workaround
- Self-review every upstream diff against the checklist in memory `feedback-upstream-review-patterns` (no ternaries, typed parameters, no hidden early returns, tests for default and edge cases, no sleeps)
- Sources are CRLF (`* text eol=crlf`): edit with tools that keep `\r\n`

## Steps

1. **State.** Newest nightly: `curl -s https://api.nuget.org/v3-flatcontainer/razorconsole.core/index.json`; its commit is the nuspec's `<repository commit=...>` (`unzip -p <nupkg> '*.nuspec'`). Our PRs: `gh pr list -R RazorConsole/RazorConsole --author zidad --state all`. What upstream merged since the app's version: `git log --oneline <old commit>..<new commit>` in a clone with `upstream` = RazorConsole/RazorConsole.
2. **Open PRs.** For each: rebase its branch onto upstream main (`git rebase refs/remotes/upstream/main` in a detached worktree), drop it when upstream covers it (ask before closing an upstream PR), read issue comments, reviews and line comments (`gh api repos/RazorConsole/RazorConsole/pulls/N/comments`, `.../reviews`, `.../issues/N/comments`) and fix any without a fix; list a suggested reply for the user.
3. **Test each changed branch:** `dotnet test src/RazorConsole.Tests/RazorConsole.Tests.csproj -f net11.0` and `dotnet format RazorConsole.slnx --verify-no-changes`. Known local-only failures: `PtyTerminalTests.StartAsync_AppliesEnvironmentOverrides_AndWorkingDirectory`, `CliEndToEndTests.ACrashedApp_ReportsItsReasonInProcessExited`, `McpEndToEndTests.OnlyProtocolReachesStdout_AndAnAppThatCannotStartIsAnErrorResult`. CI also runs net8-10.
4. **Push** each changed branch: `git push origin "${sha}:refs/heads/${branch}" "--force-with-lease=${branch}:${old}"` (in zsh write `${sha}`). Watch `gh pr checks N -R RazorConsole/RazorConsole --watch` on every open PR: Build and test ubuntu, windows and macos, Verify formatting (`Deploy preview` fails on fork PRs; ignore it). A flake gets one rerun; anything else is fixed and pushed again.
5. **App PR** (one open app PR at a time; check `gh pr list`): branch off origin/main, set the new nightly for both packages, remove app workarounds for fixes the nightly now has, run `dotnet build ServiceBusConsole.slnx -warnaserror` and `dotnet test --solution ServiceBusConsole.slnx --max-parallel-test-modules 1`, run the real app (azsb on the emulator, or rmqsb on `rabbitmq/compose.yml`) and check focus, tables, key handling and animations. Commit `Update RazorConsole to <upstream sha>` with a bullet per change, open a draft PR, wait for CI.
6. **Release** only when the user asked for it in this request: merge the app PR (squash) once green, then `git tag vX.Y.0 origin/main && git push origin vX.Y.0` (minor: bump Y from `git tag --sort=-v:refname | head -1`). Watch `publish.yml` to the GitHub release.
7. **Report:** per upstream PR, what changed, CI state and suggested replies; dropped workarounds; app PR and release links. Update memory `project-razorconsole-submodule-branch` with the new state.
