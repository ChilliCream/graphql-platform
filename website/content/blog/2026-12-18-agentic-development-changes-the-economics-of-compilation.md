---
date: "2026-12-18"
title: "Agentic development changes the economics of compilation"
description: "With dozens of coding agents building the same .NET solution in parallel, the question is no longer how fast we can compile, but how much compilation we can avoid. This is why we built ChilliCream.Build.Cache."
tags: ["dotnet", "msbuild", "build-cache", "ai", "agents"]
category: "AI"
author: Pascal Senn
authorUrl: https://github.com/pascalsenn
authorImageUrl: https://avatars.githubusercontent.com/u/14233220?v=4
featuredImage: "header.png"
---

<!-- cspell:words worktree worktrees reportfileaccesses -->

As we've been scaling up agentic development at ChilliCream, we've noticed something interesting on our own development machines. With more and more coding agents working in parallel, our CPUs were pretty much constantly at 100%.

What really got our attention was how long it was taking the agents to get their test results back. Tests that normally ran in a matter of seconds were suddenly taking much longer. While one agent was running its tests, several others were already compiling their next set of changes.

We've spent quite a bit of time over the years optimizing our development loop. But we've always looked at it from the perspective of a developer working on a codebase. Now, a single developer can have a dozen development loops running on the same machine.

And although these agents are working on different things, they're compiling much of the same code over and over again.

This changes how we think about build performance. It's no longer just about how quickly we can compile a solution. It's also about how much of that compilation we can avoid in the first place.

<BuildCacheVisual
  name="dev-loop"
  caption="A developer alone leaves the CPU mostly idle. With twelve agents on the same machine, it is saturated by builds, and test results take much longer to come back."
/>

# But wait, doesn't MSBuild already cache build outputs?

MSBuild has supported incremental builds for a long time. If we change something in one project, MSBuild can skip the projects whose inputs haven't changed. So why were we seeing so much compilation happening on our machines?

One of the problems we ran into has to do with how the .NET SDK generates assembly versions. By default, the SDK includes the current Git commit hash in the `AssemblyInformationalVersion`.

Our agents commit their changes frequently. Every time they do, the commit hash changes, which in turn changes the generated assembly metadata across the solution. Even if an agent has only changed a single line of code in one project, we can end up recompiling the entire solution.

<BuildCacheVisual
  name="commit-hash"
  caption="One project has a source change. The commit changes the hash in every project's generated assembly metadata, so all of them are recompiled."
/>

Now multiply that by the number of agents working on the codebase. We use Git worktrees to give each agent its own checkout, allowing them to work independently without interfering with each other's changes.

Each worktree has its own build outputs. With dozens of agents continuously making changes, committing code and running tests, we end up compiling large parts of the same codebase over and over again.

And while Git worktrees isolate the agents from one another at the source code level, they all share the same CPU.

<BuildCacheVisual
  name="worktrees"
  caption="Twelve agents each change one project in their own worktree. Every commit triggers a full recompilation of that worktree's solution, and all builds share one CPU."
/>

MSBuild also provides a project cache API, which allows build artifacts to be restored instead of executing a project's build targets. Microsoft's own MSBuildCache implementation uses file access tracking through `/reportfileaccesses`, which is currently limited to Windows x64 `MSBuild.exe`.

For us, cross-platform support was a fundamental requirement. We needed to be able to cache regular `dotnet build` invocations on both macOS and Linux.

# How many copies of the same DLL do we really need?

CPU utilization wasn't the only thing that caught our attention. As we scaled up the number of agents, we suddenly found ourselves dealing with terabytes of build artifacts.

We've always had a good laugh at the `node_modules` memes in the JavaScript community. But once you have dozens of agents working in their own Git worktrees, those seemingly innocent `bin` and `obj` directories start adding up surprisingly quickly.

Every project has its own output directory, with copies of its dependencies. Now multiply that by the number of projects in a solution and then again by the number of agents working on it. What was never really a concern in our day-to-day development workflow suddenly became a very real problem.

The interesting thing is that many of these files are byte-for-byte identical. We're essentially filling up our disks with copies of the same assemblies.

<BuildCacheVisual
  name="duplicate-artifacts"
  caption="One assembly ends up in several bin directories of a checkout, and every worktree repeats all of them. The copies are byte-for-byte identical."
/>

# But that was just the beginning …

Everything we've talked about so far was happening on our own development machines. But all those agents are also pushing changes, opening pull requests and triggering CI builds.

Our CI infrastructure was designed around the number of developers we have at ChilliCream. With agents, however, the number of developers is no longer a particularly good indicator of how much build capacity we need. A single developer can now generate the workload of an entire team.

And much of the work we're doing locally is being repeated in CI. Every push that triggers a build can result in the entire solution being compiled again, even if very little has changed. On disposable build agents, we don't even get the benefit of the previous build's outputs unless we explicitly preserve them.

Of course, we could just throw more hardware at the problem. But that doesn't change the fact that we're spending an increasing amount of money compiling code that hasn't changed.

<BuildCacheVisual
  name="ci-fan-out"
  caption="The number of developers stays the same. With agents pushing commits and opening pull requests, the number of CI builds does not, and each build compiles mostly unchanged code."
/>

What started out as a performance problem on our development machines was becoming a question of how we scale our entire build infrastructure for agentic development.

# Enter the build cache

This is why we built [ChilliCream.Build.Cache](https://www.nuget.org/packages/ChilliCream.Build.Cache), an extension to MSBuild that allows us to persist and reuse build artifacts. You can find the source [on GitHub](https://github.com/ChilliCream/build-cache).

There were three things we wanted to achieve with this: reduce the amount of compilation happening on our machines, reduce the disk space consumed by build artifacts, and bring the benefits of incremental builds to our CI infrastructure.

The cache integrates through MSBuild's project cache API. From the agent's perspective, nothing changes about the development loop. It still runs `dotnet build` and `dotnet test` as it always has.

## Compiling only what has changed

One of the foundations of our build cache is MSBuild's graph build mode. Instead of discovering project dependencies as the build progresses, MSBuild constructs the entire project dependency graph upfront.

Having this graph allows us to compute a cache key for each project based on its evaluated build inputs, the content hashes of its input files and the keys of its dependencies.

When something changes in a project, that change propagates through the graph, invalidating the projects that depend on it without affecting unrelated parts of the solution, provided their other build inputs remain unchanged.

If we've already built a project with the same inputs, we can restore its artifacts from the cache and skip compilation altogether.

<BuildCacheVisual
  name="dependency-graph"
  caption="A change invalidates the modified library and the projects that transitively depend on it. Every other project keeps its cache key and is restored from the cache."
/>

Unlike incremental builds, we're no longer limited to the outputs of the most recent build. If an agent tries a different implementation and later decides to revert it, we can restore the artifacts from the earlier build.

There is one important detail when it comes to Git worktrees. While linked worktrees share the same cache store, compiled artifacts can contain absolute paths. We therefore scope project cache entries to the checkout path.

A new worktree starts with a cold cache. As the agent works through its task, however, subsequent builds can benefit from the artifacts it has already produced.

## Storing the same file only once

The second part of the solution is content-addressable storage. Rather than storing artifacts based on which project or build they belong to, we store them based on their content hash.

This means that if hundreds of projects across dozens of worktrees produce or reference the same DLL, we only need to store its cached content once.

But we can take this a step further. Instead of copying these assemblies back into every project's `bin` directory, we use hard links to a shared writable copy on the same filesystem.

The files are still where MSBuild and our test runners expect them to be, but they no longer occupy disk space for every individual copy.

<BuildCacheVisual
  name="hard-links"
  caption="Without the cache, every bin directory holds its own physical copy of an assembly. With it, every path is a hard link to one shared writable copy."
/>

Hard links do require some care. Modifying a linked file in place modifies it for every path that references that file. Build tasks that modify these outputs should therefore replace the files rather than write into them.

We keep the original cached artifacts separate from the writable copies, and intermediate files in `obj` get independent copies.

## Bringing incremental builds to CI

Things get particularly interesting when we bring this into our CI infrastructure.

Traditionally, when we spin up a new build agent, we start with a clean checkout and have to compile the solution from scratch. Whatever work the previous build agent did is lost when that agent goes away.

By introducing shared, persistent volumes into our CI infrastructure, we can retain the build cache independently of the lifetime of our build agents.

A build agent can now start with a clean checkout and still benefit from artifacts produced by previous builds. We just need to make sure that we use consistent checkout paths and compatible build inputs.

Instead of paying the cost of a full compilation every time we spin up a build agent, we can restore the projects that haven't changed and compile the ones that have.

We effectively get many of the benefits of incremental builds without having to keep the entire build environment around.

<BuildCacheVisual
  name="ci-cache"
  caption="Build agents come and go, the cache volume stays. The first agent compiles everything and populates the cache. Later agents start from a clean checkout and compile only what changed."
/>

When sharing a build cache between CI jobs, we also need to make sure that only trusted builds are allowed to write to it.

# How much compilation can we actually avoid?

To get an idea, we looked at our own repository. The GraphQL platform solution contains 378 projects.

When an agent changes a file in `HotChocolate.Fusion.Execution`, the library that executes the query plans of the Fusion gateway, it invalidates 32 projects: the library itself and the 31 projects that depend on it. The other 346 projects keep their cache keys and are restored from the cache.

<BuildCacheVisual
  name="repository"
  caption="The 378 projects of the GraphQL platform repository. A change in HotChocolate.Fusion.Execution compiles the library and the 31 projects that depend on it."
/>

Populating the cache isn't free, of course. The first build compiles everything, and subsequent builds need to reuse those artifacts for the initial investment to pay off.

# Give it a try

Getting started with the build cache doesn't require changing how you build your projects. You'll need a Git repository with a single project or solution at its root.

First, install the [ChilliCream.Build.Cache CLI](https://www.nuget.org/packages/ChilliCream.Build.Cache.Tool):

```shell
dotnet tool install --global ChilliCream.Build.Cache.Tool
```

Then install the MSBuild integration and enable caching in your repository:

```shell
dotnet build-cache install
dotnet build-cache enable
```

The install command sets up the MSBuild imports for your user, and the enable command configures graph builds for the repository if needed.

Now try building your solution, cleaning it and building it again:

```shell
dotnet build
dotnet clean
dotnet build
```

You should see cache hits in the build summary the second time around.

If you're interested in understanding why a particular project missed the cache, you can enable the cache explanation:

```shell
dotnet build -p:ChilliCreamBuildCacheExplain=true
```

Try changing one of your libraries and look at which project keys change.

Since the cache determines project inputs through evaluation and file hashing rather than tracking file accesses at build time, custom build tasks that read undeclared inputs require particular care. Make sure to verify the restored outputs before relying on caching in those scenarios.

And if you want to disable the cache for your checkout:

```shell
dotnet build-cache disable
```

If you run into a problem or have an idea, open an issue in the [build-cache repository](https://github.com/ChilliCream/build-cache).

# Rethinking the development loop

When we started looking at this problem, it would have been quite easy to conclude that we simply needed more powerful development machines, more disk space and more build agents.

But what we really needed to look at was how much of the work happening on these machines was actually necessary.

For us, the interesting metric going forward is how long it takes an agent to get feedback. We want to measure that across multiple concurrent development loops, including the initial builds, the subsequent cache hits and the time it takes for tests to complete.

A machine running at 100% CPU utilization isn't necessarily a bad thing. What matters is how much useful work we're getting out of it.

As we continue to scale agentic development, we'll have to revisit quite a few assumptions that have shaped our development infrastructure over the years. Build caching is one of the first places where we've had to do that.
