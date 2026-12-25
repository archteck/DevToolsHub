# GitHub

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

What is on GitHub, in all your repositories at once. It uses [GitHub CLI](https://cli.github.com) (`gh`) and the login it already has: install it, run `gh auth login` once, and the app says so when one of the two is missing. The app never sees your token.

- [Pull requests](#pull-requests)

## Pull requests

The open pull requests of all your repositories and of your organizations, to approve and merge many at a time: the ones of Dependabot, the ones waiting for your review, and your own.

![The Dependabot pull requests of more than a hundred repositories, ready to be merged](images/pull-requests.png)

**Dependabot updates** needs no reading. Each line is a repository, with the packages its pull request brings and their versions, the major ones first; the same single update in several repositories is one line. The patch and minor updates come picked, and the major ones, the ones with checks that failed or are still running, and the ones with conflicts don't. The box over the list picks everything that can be merged, and **Pick** has other choices.

**Approve or merge** shows the list and asks first:

- **Approve, as your code review** goes before the merge of each one, so it counts where a repository asks for a review. Leave **Merge** out to only approve, and merge later.
- **Squash and merge**, a merge commit or rebase. A repository that doesn't allow the one you picked gets one that it does.
- **Then delete the branch on GitHub**, or keep it. Branches such as `develop`, `release/2.0` or the one another pull request goes into always stay, and so do your local ones.

They go one at a time, with a second between changes as GitHub asks, so a hundred take some minutes. One that fails doesn't stop the others, and each line says what happened. One that needs a review by someone else too stays approved and says that it is waiting. Nothing goes around the rules of a repository, even when you are its administrator, and nothing is merged when new commits arrived after you saw it.

**Checks** are whatever your build server tells GitHub: click ✓ or ✗ to open the build. A repository without checks works the same, and says *no checks*. After a merge, the tool shows the builds of the branches that got something, the ones that failed first; *can't tell* means that nothing reports to GitHub there.

**Other pull requests** show their files and what changed in them. Each file has to be opened before the pull request can be picked, and again when new commits arrive.
