# GitHub

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

What is on GitHub, in all your repositories at once. It uses [GitHub CLI](https://cli.github.com) (`gh`) and the login it already has: install it, run `gh auth login` once, and the app says so when one of the two is missing. The app never sees your token.

- [Pull requests](#pull-requests)
- [Repository check-up](#repository-check-up)

## Pull requests

The open pull requests of all your repositories and of your organizations, to approve and merge many at a time: the ones of Dependabot, everyone else's, the ones waiting for your review, and your own.

![The Dependabot pull requests of more than a hundred repositories, ready to be merged](images/pull-requests.png)

**Dependabot updates** needs no reading. Each line is a repository, with the packages its pull request brings and their versions, the major ones first; the same single update in several repositories is one line. The patch and minor updates come picked, and the major ones, the ones with checks that failed or are still running, and the ones with conflicts don't. The box over the list picks everything that can be merged, and **Pick** has other choices.

**Approve or merge** shows the list and asks first:

- **Approve, as your code review** goes before the merge of each one, so it counts where a repository asks for a review. Leave **Merge** out to only approve, and merge later.
- **Squash and merge**, a merge commit or rebase. A repository that doesn't allow the one you picked gets one that it does.
- **Then delete the branch on GitHub**, or keep it. Branches such as `develop`, `release/2.0` or the one another pull request goes into always stay, and so do your local ones.

They go one at a time, with a second between changes as GitHub asks, so a hundred take some minutes. One that fails doesn't stop the others, and each line says what happened. One that needs a review by someone else too stays approved and says that it is waiting. Nothing goes around the rules of a repository, even when you are its administrator, and nothing is merged when new commits arrived after you saw it.

**Checks** are whatever your build server tells GitHub: click ✓ or ✗ to open the build. A repository without checks works the same, and says *no checks*. After a merge, the tool shows the builds of the branches that got something, the ones that failed first; *can't tell* means that nothing reports to GitHub there.

**Everyone's, except Dependabot's** has what anybody opened in your repositories and your organizations, with a reviewer or without, drafts too. Type a name in the filter to see only the ones of that person. For an owner that isn't yours, it only looks in the repositories of your workspace folder.

**Other pull requests** show their files and what changed in them. Each file has to be opened before the pull request can be picked, and again when new commits arrive.

The exception are the .NET upgrades made with this app: they can be picked without opening them, all at once with **Pick**. The app knows them by a line in their commit, and only when that is the only commit, in a branch of the repository itself, and it changes nothing but project files, pipelines and Dockerfiles. One where somebody fixed code by hand has to be read. Anyone who can write to the repository can write that line, so the question says who opened them, and how many change a pipeline or a Dockerfile.

## Repository check-up

What needs a look in all your repositories and the ones of your organizations, in four lists. Archived repositories and forks aren't read. It only reads, except for the branches you choose to delete.

![The packages with known vulnerabilities in every repository, and the pull requests that solve them](images/repository-checkup.png)

**Security alerts** are the open Dependabot alerts, one line per package, the worst first. Each says which version solves it in all of its repositories, and whether Dependabot already opened a pull request that gets there: **Show the pull requests** takes you to them in [Pull requests](#pull-requests), to approve and merge. GitHub only shows alerts to those who can write to a repository, and only where they are turned on. The other repositories are counted in a note over the list, because no alerts there doesn't mean that there is nothing.

**Failing builds** are the main branches whose last commit has a check that failed, with every check and the page where it ran. Whatever your build server tells GitHub counts. A repository where nothing reports isn't failing: it is under *No checks*.

**Without Dependabot** are the repositories without a `dependabot.yml`. For one that is in your workspace folder, **Create** opens the [Dependabot](repositories.md#dependabot) tool there, which finds what it uses and writes the file. The commit and the push are yours.

**Merged branches** are the branches still on GitHub after their pull request was merged, by squash too. Pick them, or keep them all picked, and **Delete branches** shows the list and asks first. These always stay, and only the last one shows on the list:

- the main branch, and others that live long, such as `develop` or `release/2.0`;
- the protected ones, and the ones that a rule of the repository doesn't let anyone delete;
- the ones that an open pull request goes into or comes from;
- the ones with commits that came after the merge.

Each branch is looked at again just before it is deleted. Your local branches stay, and GitHub can restore a deleted one from the page of its pull request.
