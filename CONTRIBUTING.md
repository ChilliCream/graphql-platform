# How to contribute

One of the easiest ways to contribute is to participate in discussions on GitHub issues. You can also contribute by submitting pull requests with code changes.

## General feedback and discussions?

Start a discussion on the [repository issue tracker](https://github.com/ChilliCream/graphql-platform/issues) or [join us on slack](http://slack.chillicream.com/).

## Bugs and feature requests?

Before reporting a new issue, try to find an existing issue if one already exists. If it already exists, upvote (👍) it. Also consider adding a comment with your unique scenarios and requirements related to that issue.

If you can't find one, you can file a new issue by choosing the appropriate template [here](https://github.com/ChilliCream/graphql-platform/issues/new/choose).

## How to submit a pull request

We are always happy to see pull requests from community members both for bug fixes as well as new features.

### Finding an issue to work on

We have marked issues which are good candidates for first-time contributors, in case you are not already set on working on a specific issue.

- ["Good first issue" issues](https://github.com/ChilliCream/graphql-platform/labels/%F0%9F%99%8B%20good%20first%20issue) - we think these are a great for newcomers.
- ["Help wanted" issues](https://github.com/ChilliCream/graphql-platform/labels/%F0%9F%99%8B%20help%20wanted) - these issues are up for grabs.

### Before writing code

Before you spend time writing code, make sure of the following things:

- You have commented on the related issue to let others know you are working on it
- You have laid out your solution on a high level and received approval from the maintainers, if you are tackling a bigger change

After this you can fork our repository to implement your changes. If you are unfamiliar with forking, be sure to read [this guide](https://guides.github.com/activities/forking/) first.

To get started with the codebase, see [How to launch and build the solution](#how-to-launch-and-build-the-solution).

### Before submitting a pull request

Before submitting a pull request containing your changes, make sure that it checks the following requirements:

- You add test coverage following existing patterns within the codebase
- Your code matches the existing syntax conventions within the codebase
- You document any changes to the public API surface ([Learn more](./API-Baselines.md))
- Your pull request is small, focused, and avoids making unrelated changes

If your pull request contains any of the below, it's less likely to be merged.

- Changes that break backward compatibility
- Changes that are only wanted by one person/company
- Changes that add entirely new feature areas without prior agreement
- Changes that are mostly about refactoring existing code or code style

### Submitting a pull request

Follow [this guide](https://docs.github.com/en/github/collaborating-with-issues-and-pull-requests/creating-a-pull-request-from-a-fork) to submit your pull request. Be sure to mark it as draft if it is in an early stage.

### During pull request review

Core contributors will review your pull request and provide feedback.

## How to launch and build the solution

The easiest way to work on the platform is the [devcontainer](./.devcontainer/devcontainer.json). It has the .NET SDKs, Node.js, and all other tools pre-installed, and runs `init.sh` when it is created.

To work outside the devcontainer, you will need the .NET SDK version from [global.json](./global.json) and Node.js. After cloning the repository, run `init.sh` (or `init.ps1` on Windows) from the repository root to restore .NET packages and install the website's npm dependencies.

[src/All.slnx](./src/All.slnx) is the root solution. More focused per-area solution files exist if you want to narrow in on a particular part of the platform. They're great when working with [VS Code](https://code.visualstudio.com/).

The documentation is located in the `website` directory and can be started with `npm run dev` (served on port 3002).

## How to Check the docs

We use [markdownlint](https://github.com/DavidAnson/markdownlint) to check markdown formatting and [CSpell](https://cspell.org) for spelling. We have GitHub actions to check these for PRs, but if you'd like to check locally, you can:

- Install CSpell: `npm install --global cspell`
- Install the markdownlint CLI: `npm install --global markdownlint-cli2`.
- For spellcheck, run the command CI runs, which checks every tracked file except tests:

  ```bash
  git ls-files | cspell lint \
    --config ./cspell.json \
    --file-list stdin \
    --exclude '**/test/**' \
    --exclude '**/tests/**' \
    --exclude '**/*.Tests/**' \
    --exclude '**/__resources__/**' \
    --exclude '**/*.test.*' \
    --exclude '**/*.spec.*' \
    --dot \
    --no-progress
  ```

- For markdown linting, run `markdownlint-cli2 "*.md" "website/src/**/*.md"`

## Code of conduct

See [CODE-OF-CONDUCT.md](./CODE-OF-CONDUCT.md)
