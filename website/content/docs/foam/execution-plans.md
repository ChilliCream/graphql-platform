---
title: "Execution Plans"
description: "Execution plans are a planned Foam feature that would show the steps of an operation before it runs and let a test replace one of them."
---

<FeatureStatus status="planned" />

An **execution plan** is a planned feature in Foam that would list the steps an operation can run. You would read the plan without running the operation, and a test could replace a single step in it. Some of this already exists in the code, but it is not part of the supported API and can change.

# Read a plan or replace a step

An execution plan for `RenameProject` would show which step can return each expected error and which checks a step requires. The operation has three steps: `GetProjectById` loads a project, `CanWrite` checks whether you may edit it, and `Rename` saves the new name.

Both `GetProjectById` and `Rename` use `ProjectStore`, the class that finds and saves projects, so replacing it in a test means that both the lookup and the write use the replacement. With an execution plan, a test could replace only `Rename` with a step such as `FakeRename`, which saves nothing, while keeping the real lookup and permission check.

Here is what an execution plan for `RenameProject` could look like, with two views: "Read it" and "Replace a step".

<FoamPlan />

The plan would list the steps that can run, not the ones that actually run for a particular project. If `CanWrite` denies access, for example, `Rename` does not run.

# What you can inspect today

To find missing service registrations, you can let Foam [check registrations at startup](./running-steps.md#check-services-at-startup).

To see which expected errors can reach the caller, look at `RenameProject.Result`, the type that Foam generates for the `RenameProject` operation. A result holds a `Project`, a `ProjectNotFound` or an `AccessDenied`. Unlike a plan, the type does not tell you which step returns which error.
