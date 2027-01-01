# RepoSync

A Windows (WPF, .NET 10) app for keeping many GitHub repositories up to date in one local folder.
List the repos of a profile, tick the ones you want, and pull the latest. It checks out the branch with the
newest commit. It also shows how each repo compares with its remote, draws its commit graph, packs its libraries
into a local NuGet feed, and opens its solution.

## Requirements

- Windows, with the .NET 10 SDK (`net10.0-windows`)
- `git` on the `PATH`. Git Credential Manager (included with Git for Windows) is used for sign-in.

## Build and run

```
dotnet run --project RepoSync.csproj
```

or open `RepoSync.slnx` in Visual Studio.

## Using it

1. Enter your **GitHub profile** (a username or a profile URL) and click **Load repos**.
   Add a **token** to include private repos. With a token the profile box is only used for the git sign-in.
2. Set the **Local folder**. Each repo is cloned to `<folder>\<repo name>`.
3. Tick repos and click **Pull latest & checkout latest branch**, or use a row's **Update** button.
   Repos that aren't cloned yet are cloned first.
4. **Check for updates** fetches every repo and compares it with its remote.

Re-running **Load repos** merges into the list, so existing rows keep their branch, status and dates.

### Columns

| Column | Meaning |
|---|---|
| Branch / Last commit | What is checked out now, and its first commit-message line. Changes after an update are animated. |
| Update | Updates just that repo. |
| Publish | Packs what is in `bin` (or could be) into the NuGet feed, then brings every publish target up to date. See below. |
| Open | Opens the repo's solution file. If there are several, **▾** lists them. |
| Last updated | Time today, `Yesterday`, a weekday for the past week, otherwise the date. |
| Status | ✔ fine · ↻ out of sync with the remote · ✘ failed · – not cloned · … busy |
| Message | What happened or what is wrong, such as `Updated`, `No changes`, `Behind 2 · newer branch: dev`, or the error text. |

The panel on the right shows the selected repo's commit graph (latest 300 commits, merges included).

### "Latest branch"

The branch with the most recent commit, by committer date, among the `origin/*` branches. `--ff-only` is used for
the pull, so local changes or diverged branches are reported as errors and never overwritten.

### Settings tab

The **Repos** tab has the table and the main buttons (Load repos, Dry run, Select, Check, Update). Everything else is on the **Settings** tab:

- **GitHub:** the profile and the token.
- **Folders:** the local folder the repos are cloned into.
- **Publish targets:** the **NuGet feed** folder comes first (the hub packages are collected into; untick it to stage them in a temporary folder and send them to the other targets only), then a list of the
  other targets Publish brings up to date. GitHub Packages is always listed (tick it on or off);
  **Add folder…** adds another feed folder, for example a shared one. Each target has its own tick box, and folders can be browsed to
  or removed. Settings saved before targets existed are converted automatically.
- **Options:** theme, *Add -local suffix*, *Auto-tag*, *Include libraries not yet in feed*, *Row buttons*, and the side pane options.

### Publish (one button, several targets)

Set a **NuGet feed** folder. The row's **Publish** button does everything in one go:

1. **Collects or packs.** Anything already built into a project's `bin` folder and newer than the feed is moved into the feed
   (no rebuild). Library projects (not `Exe`/`WinExe`, unless packed as a tool) that are ahead of the feed, or have never been
   packed, are built with `dotnet pack -c Release` and the `.nupkg` goes into the feed.
2. **Brings every target up to date** with the newest version of each library: the ticked **Publish targets** (folders get a copy if they lack
   it, **GitHub Packages** gets a push).
   Versions a target already has are skipped.

The button shows how many packages are ahead of the feed, and its tooltip lists them; a moving bar shows while it works.
Tick **Include libraries not yet in feed** to count libraries that have never been packed in that badge. Publish always packs them.

GitHub Packages is the NuGet registry of the profile (`https://nuget.pkg.github.com/<profile>/index.json`). Use a classic token
with `write:packages` (and `read:packages`) in the *Token* box. The token is read by `dotnet` from an environment variable through
a temporary NuGet.config, so it never appears on a command line. Add `<RepositoryUrl>` to the projects to link each package to
its repo. Untick the GitHub Packages target to publish to folders only (no token needed).

A `-local` version label (UIKit's default for a local build) is dropped when packing: `2.0.0-local` is packed as the release
`2.0.0` (the plain version is passed to `dotnet pack`), and a `-local` package built into `bin` is not collected. Other labels
such as `-beta` are kept. Tick **Add -local suffix** to pack local builds instead: `2.0.0` is packed as `2.0.0-local`
(and `-local` packages built into `bin` are collected). It is off by default.

The **Details** pane lists the branches on GitHub (as last fetched) compared with the default branch: how many commits each has that the default
lacks, how far behind it is, and its last commit. A branch that is not merged has a **Merge into master** button, which merges it with a merge
commit and pushes (asking first; *Dry run* only says what it would do). The **Merge…** button still lets you type a branch name. In the commit
graph the branch and tag names come first on each row (coloured badges: green = checked out, blue = local branch, hollow = remote branch, amber = tag), so each name sits
beside the commit its branch points to.

### Does a package match the code?

Commits have no versions, so for each library the Details pane finds the commit its version belongs to, in this order: a tag for the version (`v1.2.0`,
`1.2.0`, or one naming the package such as `Lib-v1.2.0` or `Lib/1.2.0`; Auto-tag creates `v<version>` when a version changes), the commit it was packed from
(Publish records it when it packs a clean working tree), or the commit that put the version in the project file. It then counts the commits since that touched the project's folder and says either
*Matches the code* or *Code has changed: N commits to Lib/ since 1.2.0 …, bump the version, then Publish*. Commits elsewhere in the repo are
ignored (changes to other projects it depends on are not detected). In the commit graph, a commit a package was packed from is marked
`⇪ Lib 1.2.0 → GitHub, feed`.

### Details are kept

What the Details pane shows for a repo (branches, projects, packages and the GitHub Packages versions) is saved to
`%APPDATA%\RepoSync\details.json`. Selecting a repo shows its last known details at once, even after a restart, marked *saved Mon 12:03*; the repo
is then read again in the background. While that happens the old content stays (slightly faded, with a thin progress bar) and is replaced in one go,
marked *read 12:05*. Refreshing the repo you are already looking at never blanks it.

### Log, history and Cancel

Updates, publishes and rebuilds are written to a log, `%APPDATA%\RepoSync\log.txt` (**Settings → Open activity log**); the oldest half is
dropped when it passes 512 KB. The Details pane shows when Publish last added or pushed something for a repo, and, under each package, which version went to which target and when (remembered between runs). With the feed switched off that history is what stops an unchanged package being rebuilt and sent again. While a publish, pack or
rebuild runs, **Cancel** appears next to *Load repos*: it stops the running `dotnet` command (anything already moved into the feed stays there).

### Merge and tag

Right-click a repo: **Merge a branch into the default branch…** asks which branch, then (after you confirm) merges
`origin/<branch>` into the default branch (`origin/HEAD`, else master/main) with a merge commit and pushes it.
**Tag the checked-out commit…** suggests the next version (the latest `v*` tag with the minor raised, e.g. `v1.4.0`), asks
you to confirm, then creates an annotated tag and pushes it. Both refuse if there are uncommitted changes. A merge conflict
is aborted and nothing changes (conflicts are never resolved for you); a tag that exists is never moved. A dry run only
says what would happen. If a repo's CI publishes on a version tag, pushing the tag starts the release.

**Auto-tag** (checkbox): after an update or a merge, any commit on the default branch where the project `<Version>` changed
(in a `.csproj` or `Directory.Build.props`) is tagged `v<version>` and the tag is pushed. Only commits after the latest `v*`
tag are considered (with no tag yet, just the latest change), so an old repo is not given dozens of tags, and at most 10 are
made per run. It does nothing unless the default branch is checked out. The right-click item *Tag version changes now* runs it
on demand, even with the box off.

### Dry run

Tick **Dry run** and Update only checks the remote, while Publish only says what it would do.

### Right-click menu

On the table: check the selected repos against the remote, rescan their packages, or copy their full status text.

### Vertical mode

When the window is taller than it is wide the layout switches itself: text wraps, buttons and headers become symbols, the
font shrinks. **Show graph** hides the commit graph, and **Graph at bottom when vertical** moves it under the table
(it takes the space the table doesn't need).

### Details pane and apps

The side pane shows **Graph**, **Details** or **Both**. Details lists, for the selected repo, each library package (project, bin, NuGet feed and
GitHub Packages versions, and what to do next), every project and why Publish treats it as a library or not, and has the action buttons.

Each app (Exe/WinExe project) has three buttons:

- **Rebuild**: `dotnet build -c Release --no-incremental`.
- **Restart**: close the app if it is running (asking before forcing it) and start it again.
- **Upgrade**: pull, close, rebuild, start (only if it was running). With *Auto-tag* on, the pull also tags a version change.

RepoSync can upgrade itself: it builds to a temporary folder, quits, and a hidden helper copies the build over the old files and starts it again.
This applies when the running RepoSync is the Release build of the repo you upgrade. RepoSync asks before it upgrades or restarts itself.

## Theme

The **Theme** box at the top chooses System, Light or Dark. It uses WPF's built-in Fluent theme and is remembered.
Dark is the default. The theme, the grid and row-button colours and styles, and the cell animations come from the
[UIKit](https://github.com/roly-289/UIKit) packages (`AppTheme`, `ThemePalette`, `GridTheme`, `GridAnimations`).

## Settings

Saved to `%APPDATA%\RepoSync\settings.json`: profile, folders, the repo list with each row's state, and the time of
the last save. The token is encrypted with Windows DPAPI for your user account, so it can't be read on another
machine or account.

### Token permissions

The token is used to list repos. A fine-grained token needs **Metadata: Read-only**, with the right *Resource
owner* (an organisation for org repos) and access to the repos you want. Cloning and pulling use your git login.

### Which account does git use?

The profile name is passed to git as `credential.https://github.com.username`, so Git Credential Manager doesn't
ask which of several signed-in GitHub accounts to use.

## Projects

| Folder | |
|---|---|
| `RepoSync.Demo/` | The WPF app: window and XAML bindings. `MainWindow*.cs` holds only what needs WPF: theme, layout and vertical mode, the graph control, password boxes, dialogs and animations (it implements `IViewServices`). |
| `RepoSync.Tests/` | Unit tests (see below). |
| `RepoSync.Core/` | No UI. `ViewModels/`: `MainViewModel` (settings, the repo list, every command and operation: load, check, update, pack, publish, open), `IViewServices` (what it asks of the window), `RelayCommand`. `Models/`: `RepoItem` (one table row) and `Settings`. `Services/`: `GitService` (runs git, sync, remote check), `GitHubClient` (repo listing), `CommitGraph` (builds the BranchKit tree). |
| `NuGetCollector.Core/` | Scans for packages and projects and packs them. Shared by RepoSync and NuGetCollector. |
| `NuGetCollector/` | A standalone app. It moves newer `.nupkg` files from a solutions folder into a feed, and can pack projects that are ahead of the feed. |

The commit graph uses the [BranchKit](https://github.com/roly-289/undokit) NuGet package. Theming, grid styles, animations and
token encryption (`Secrets`) use the [UIKit](https://github.com/roly-289/UIKit) packages (`UIKit.Controls` and `UIKit.Core`
1.2.x). Pack UIKit into your NuGet feed (or publish it) before building RepoSync.

## Tests and CI

`dotnet test RepoSync.Tests/RepoSync.Tests.csproj` runs the unit tests: status and message logic, settings (tokens
encrypted), git sync and remote check against throw-away local repositories (needs `git`), and the pack, collect and
publish planning on fake `.nupkg` files. `.github/workflows/build.yml` builds and tests on every push; it needs a repository
secret `PACKAGES_TOKEN` (a classic token with `read:packages`) to restore the private packages.

## Versioning

The version is `<Version>` in `RepoSync.csproj`. It is shown in the window title.

## Workflow contract

Right-click repos → **Create workflow contract** writes `reposync.workflow.json`, `WORKFLOW.md` and a pointer in `CLAUDE.md` into the repo's solution folder (existing files are never overwritten; commit them yourself). They say that the repo has one trunk, that every feature gets its own branch and pull request, and what Update should check out. With a contract, **Update ignores the Branch setting**: it checks out the newest remote branch that is not yet merged into the trunk (new work waiting for review), or the trunk when there is none, and it keeps the local trunk fast-forwarded without switching to it. Check and Details warn about commits made directly on the trunk and branch names that break the contract's pattern.

A repo without a contract file still gets one: RepoSync builds it in memory (the trunk is read from the remote; what Update follows comes from Settings → Update → Branch: newest by date, newest unmerged, current or trunk), keeps it in `%APPDATA%\RepoSync\contracts.json`, and uses it exactly like a file. Details says so and offers **Create workflow contract** to write it into the repo. A file in the repo always wins over the kept copy.
