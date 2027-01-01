# Workflow contract

How new work is added to this repo. It binds Claude and anyone else who commits here. RepoSync's Update follows
`reposync.workflow.json` (same folder), which holds the same rules in machine-readable form.

- **One trunk: `master`.** Only reviewed, merged work lives there. Never commit or force-push to it directly.
- **One branch per feature**, named for what it does (`tree-rows-open`): lowercase words joined by `-`, never named after the branch it starts from.
  Base it on the trunk, or on the unmerged branch it depends on.
- **A fix to the work an open pull request is about** goes on that pull request's branch. Anything else is a new feature and a new branch.
- **Each feature gets a pull request** into its base. Merge in dependency order, then delete the branch.
- **Follow:** RepoSync's Update checks out the newest branch not yet merged into the trunk (new work waiting for review), or the trunk when there is none.

If a rule cannot be followed, say so in the pull request instead of working round it.
