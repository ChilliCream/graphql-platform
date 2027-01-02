---
title: "Execution Plans"
description: "Execution plans are a planned Foam feature that would show the steps of an operation before it runs."
---

<FeatureStatus status="planned" />

An **execution plan** is a planned feature in Foam that would list the steps an operation can run. You would read the plan without running the operation. Some of this already exists in the code, but it is not part of the supported API and can change.

# Read a plan

An execution plan for `RenameProject` would show which step can return each expected error and which checks a step requires. The operation has three steps: `Projects.GetById` loads a project, `Projects.CanWrite` checks whether you may edit it, and `Projects.Write.Rename` saves the new name.

You do not need a plan to replace a single step in a test. Every step already has a [`Replace` method](./testing.md#replace-a-step) for that, so a test can replace only `Projects.Write.Rename` and keep the real lookup and permission check.

Here is what an execution plan for `RenameProject` could look like. The view "Replace a step" shows what `Replace` already does: your function runs in place of `Projects.Write.Rename`.

<FoamPlan />

The plan would list the steps that can run, not the ones that actually run for a particular project. If `Projects.CanWrite` denies access, for example, `Projects.Write.Rename` does not run.

# What you can inspect today

To find missing service registrations, you can let Foam [check registrations at startup](./running-steps.md#check-services-at-startup).

To see which expected errors can reach the caller, look at `RenameProject.Result`, the type that Foam generates for the `RenameProject` operation. A result holds a `Project`, a `ProjectNotFound` or an `AccessDenied`. Unlike a plan, the type does not tell you which step returns which error.
