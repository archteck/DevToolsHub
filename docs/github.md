# GitHub

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

What is on GitHub, in all your repositories at once. It uses [GitHub CLI](https://cli.github.com) (`gh`) and the login it already has: install it, run `gh auth login` once, and the app says so when one of the two is missing. The app never sees your token.

- [Pull requests](#pull-requests)
- [Repository check-up](#repository-check-up)
- [Upgrade all repositories](#upgrade-all-repositories)
- [Who uses a package](#who-uses-a-package)

In the tables of these tools, click the title of a column to order by it, again for the other way round, and a third time for the usual order. The arrow says which one it is, and the app remembers it.

## Pull requests

The open pull requests of all your repositories and of your organizations, to approve and merge many at a time: the ones of Dependabot, everyone else's, the ones waiting for your review, and your own.

![The Dependabot pull requests of more than a hundred repositories, ready to be merged](images/pull-requests.png)

**Dependabot updates** needs no reading, as long as the only commit is the one that Dependabot made and GitHub signed. One that somebody redid is read as any other. Each line is a repository, with the packages its pull request brings and their versions, the major ones first; the same single update in several repositories is one line. The patch and minor updates come picked, and the major ones, the ones with checks that failed or are still running, and the ones with conflicts don't. The box over the list picks everything that can be merged, and **Pick** has other choices.

**Approve or merge** shows the list and asks first:

- **Approve, as your code review** goes before the merge of each one, so it counts where a repository asks for a review. Leave **Merge** out to only approve, and merge later.
- **Squash and merge**, a merge commit or rebase. A repository that doesn't allow the one you picked gets one that it does. From one environment into another, such as `qa` into `main`, it is always a merge commit where the repository allows it: after a squash, the next time would be a conflict.
- **Then delete the branch on GitHub**, or keep it. It comes unticked. Branches such as `develop`, `qa`, `prod/pt` or `release/2.0`, the protected ones, the ones that any pull request ever went into and the ones that were merged before always stay, and so do your local ones.

They go one at a time, with a second between changes as GitHub asks, so a hundred take some minutes. One that fails doesn't stop the others, and each line says what happened. One that needs a review by someone else too stays approved and says that it is waiting. Nothing goes around the rules of a repository, even when you are its administrator, and nothing is merged when new commits arrived after you saw it, or when it goes into another branch than the one you saw. A repository can be set to delete every branch that is merged: there, a pull request that comes from an environment isn't merged unless a rule protects the branch, because GitHub would delete it.

**Checks** are whatever your build server tells GitHub: click ✓ or ✗ to open the build. A repository without checks works the same, and says *no checks*. After a merge, the tool shows the builds of the branches that got something, the ones that failed first; *can't tell* means that nothing reports to GitHub there.

**Everyone's, except Dependabot's** has what anybody opened in your repositories and your organizations, with a reviewer or without, drafts too. Type a name in the filter to see only the ones of that person. For an owner that isn't yours, it only looks in the repositories of your workspace folder.

The second and third lists over the table show only one owner, or only one state: ready to merge, needing a review, with checks that failed or are running, or that can't be merged now. What a filter hides is never approved or merged, even if it was picked.

**Other pull requests** show their files by folder, with how many were read in each, and what changed in them. Click a folder to close it, or use the left and right arrows. Each file has to be opened before the pull request can be picked, and again when new commits arrive.

The exception are the .NET upgrades made with this app: they can be picked without opening them, all at once with **Pick**. The app knows them by a line in their commit, and only when that is the only commit, in a branch of the repository itself, and it changes nothing but project files, pipelines and Dockerfiles. One where somebody fixed code by hand has to be read. Anyone who can write to the repository can write that line, so the question says who opened them, and how many change a pipeline or a Dockerfile.

## Repository check-up

What needs a look in all your repositories and the ones of your organizations, in four lists. Archived repositories and forks aren't read. It only reads, except for the branches you choose to delete.

![The packages with known vulnerabilities in every repository, and the pull requests that solve them](images/repository-checkup.png)

**Security alerts** are the open Dependabot alerts, one line per package, the worst first. Each says which version solves it in all of its repositories, and whether Dependabot already opened a pull request that gets there: **Show the pull requests** takes you to them in [Pull requests](#pull-requests), to approve and merge. For a NuGet package, **Who uses it** finds it in every branch, with [Who uses a package](#who-uses-a-package). GitHub only shows alerts to those who can write to a repository, and only where they are turned on. The other repositories are counted in a note over the list, because no alerts there doesn't mean that there is nothing.

**Failing builds** are the main branches whose last commit has a check that failed, with every check and the page where it ran. Whatever your build server tells GitHub counts. A repository where nothing reports isn't failing: it is under *No checks*.

**Without Dependabot** are the repositories without a `dependabot.yml`. For one that is in your workspace folder, **Create** opens the [Dependabot](repositories.md#dependabot) tool there, which finds what it uses and writes the file. The commit and the push are yours.

**Merged branches** are the branches still on GitHub after their pull request was merged, by squash too. Order them by repository, date of the merge or state, or show only one state. None comes picked. One that only went into `qa`, for example, says *only in qa*, because it may still have to go to `main`: the box over the list leaves those out, and you can pick them one by one. Pick the ones to delete, and **Delete branches** shows the list and asks first. These always stay, and only the last two show on the list:

- the main branch, and others that live long, such as `develop`, `qa`, `prd` or `release/2.0`;
- the ones that were merged more than once;
- the protected ones, and the ones that a rule of the repository doesn't let anyone delete;
- the ones that an open pull request goes into or comes from;
- the ones that any pull request ever went into, open or not: that is looked at just before deleting, and the result says so;
- the ones with commits that came after the merge.

A new branch with the name of one that was merged and deleted isn't on the list: it is another branch, and its work may still be ahead.

Each branch is looked at again just before it is deleted, and GitHub only deletes it if it is still at the commit that was seen. Your local branches stay, and GitHub can restore a deleted one from the page of its pull request.

## Upgrade all repositories

Moves the repositories of an organization, or your own, to a newer .NET, with a pull request for each branch: `main`, `qa`, `prod` and whatever others you have.

![An upgrade that stopped at a branch whose build has an error, with what to do about it](images/mass-upgrade.png)

Choose the owner, the .NET to go to, a prefix for the new branches and a work folder, and press **Find repositories**. It reads the project files on GitHub, without cloning anything, and lists the repositories with a branch behind. Branches of environments come picked, and you can pick others. The list over the table also shows what was left out and why: no permission to push, a branch with that name already there, .NET Framework, or a version that couldn't be read. Archived repositories and forks aren't read. **On GitHub** opens the page of a repository, to look at it first.

The .NET versions are the supported ones and any newer one you have the SDK of. To start, the SDK of the one you choose has to be installed.

**Upgrade** shows what will be done and asks first. Then, one branch at a time, the ones of test environments before production:

1. it clones the repository into a folder of its own inside the work folder, so the clones you work on aren't touched, and makes the new branch: `ABC-123/main` for `main`;
2. it changes what [.NET upgrade](upgrade.md) changes: the target framework, `global.json`, the packages that belong to .NET, `dotnet-ef`, the pipelines and the Dockerfiles. Other packages stay, for [Dependabot](repositories.md#dependabot) or for you;
3. it builds in Release and runs the tests;
4. when that passes, it sends the branch to GitHub and opens the pull request into the branch it came from, without a reviewer. Its text says what changed, how it was checked and what to look at before the merge.

Every branch gets the same package versions, so that taking `qa` to `prod` later isn't a conflict.

**When a branch fails**, everything stops there and nothing of it is on GitHub. **To fix** has the errors, **Output** what the command wrote and **Changes** what was changed so far. You can:

- correct it in its folder, in your editor, and **Try again**. You don't need to commit, but you can: what you change goes in the pull request either way, also when you did the whole upgrade by hand;
- use the correction you made in another branch of the same repository;
- ask **Did it fail before?**, which builds the branch without the upgrade;
- start the branch over, or leave the branch or the repository out;
- stop, and go on another day: it goes on from there, also after closing the app.

At the start you can choose to go on with the others instead and look at the failed ones at the end, and to stop after the first repository, to see how its pull requests look before doing the rest.

It never merges, never overwrites anything with a push and never changes a branch that exists. When a branch gets new commits meanwhile, it starts from them and tests again. The folder of a branch is deleted once its pull request is open, unless it has something of yours that isn't in it: a change, a commit, a stash or a file that git ignores. It can't tell an ignored file that you add while it builds from what the build makes. What you change in a folder is never thrown away without asking: if the app was closed while it was writing there, it asks you to start over.

GitHub doesn't let the author of a pull request approve it. Someone else does, in [Pull requests](#pull-requests), which picks these all at once when they only have what the app changed.

A repository without tests says *no tests*, in the list and in its pull request: there, only the build says that it works. A build runs what the projects say, so only upgrade repositories you trust.

## Who uses a package

Which of your repositories and the ones of your organizations have a NuGet package, at which version and in which branches: for when a version turns out to have a security flaw, or before moving everyone to a new one. It only reads, and clones nothing.

![The repositories with a package, the ones older than the fix first](images/who-uses-package.png)

Write the name, or choose it from the ones it found. There is a line for each repository and version, with the branches that have that version. Below are the files that say it, at the line, to open on GitHub. Put the version that has the fix in **Solved in version**, and the older ones come first, in red. When each line of the package has its own fix, write them all, as in `8.0.5, 9.0.3`: then `9.0.1` isn't solved. From a security alert in [Repository check-up](#repository-check-up), **Who uses it** opens this with both already filled in.

It reads the main branch and the ones of environments, such as `qa`, `prod` or `prod/pt`: project files, `Directory.Packages.props` and other props and targets, `packages.config` and `packages.lock.json`. The first time takes a minute or more, and then every search is immediate. **Refresh** only reads the branches with new commits.

It says when it can't tell, and never takes that as clean:

- **A package that another one brings** is only known for sure with a `packages.lock.json`. For the repositories without one, the app can [estimate it](#packages-inside-other-packages). While it hasn't, or when it couldn't, they are counted in a note over the list, and **Show them** lists them.
- **A version that isn't one**, such as `3.*` or a property that isn't in the files, says *can't tell* unless a lock file has the version that was taken, or everything it can be is solved.
- **A file or a branch that couldn't be read** says *not read*.

A version under a condition counts whatever the condition is, so a line can be of a version that only some builds use. Archived repositories and forks aren't read, and neither are other branches.

### Packages inside other packages

Many security flaws are in packages that no project names, because another one brings them. **Estimate what comes inside other packages** asks your NuGet feeds what each package needs, and works out what a restore would take: the version that the project, or a project it uses, names; for the others, the lowest one that is enough for everyone; the central ones, where they are pinned; and, from .NET 10 on, without what .NET itself already has. It is off until you tick it, and then it stays on. The first time can take a minute, and nothing is downloaded but the description of each package.

What it finds says *probably*, with the packages that bring it, and is never counted together with what the files say. Only a restore is certain: the estimate doesn't see what a build adds or takes out by code. When every feed answered and none of the packages brings it, the repository is left out of *can't tell*.

It asks the feeds of your own `NuGet.Config` and of the repository's, with the logins you already have, as a restore does, so the names of the packages go to those feeds. When one wants a login first, **Sign in** is over the list. A package that no feed knows is named in *can't tell*.
