---
title: "Visual Guide"
description: "Animated examples of how Foam runs steps, handles errors, tries again, sets time limits and closes resources."
layout: wide
---

The visual guide shows how Foam runs the steps of an operation, with the code for each animation. Every bubble is a step. It turns red when the step returns an error and stays faint when the step does not run.

Choose how the run ends, then press **Next** to follow it. The line that is running is marked in the code. You can also click a bubble to jump to its step.

<FoamWalkthrough name="then">

# Stop at the first error

Steps run one after the other, and the first error ends the operation. `Projects.GetById` loads a project, `Projects.CanWrite` checks whether you can change it, and `Projects.Write.Rename` saves the new name. If the check fails, nothing is saved.

[Composition](./composition/index.md) shows how to put steps together and lists all functions.

</FoamWalkthrough>

<FoamWalkthrough name="orelse">

# Handle an error

`OrElse` lets an operation continue after a step returns an error. If `Projects.GetById` finds no project, `Projects.Write.Create` creates one. The line `_ => error` passes every other error on to your code.

See [`OrElse`](./errors/handling-errors.md#orelse) for how to choose the errors you handle.

</FoamWalkthrough>

<FoamWalkthrough name="foreach">

# Loop over items

`ForEach` runs a step for every item, one after the other, and collects the values. `Orders.Write.Reserve` reserves stock for one line of an order. If B is sold out, C is never reserved. The reservation for A stays, because Foam does not undo it.

See [`ForEach`](./composition/for-each.md) for more examples.

</FoamWalkthrough>

<FoamWalkthrough name="whenall">

# Run steps together

`WhenAll` lets steps wait at the same time. `Projects.Fetch` and `Projects.CountMembers` each call another service, and neither needs the result of the other. If one fails, Foam asks the other to cancel.

See [`WhenAll`](./composition/when-all.md) for what to watch out for.

</FoamWalkthrough>

<FoamWalkthrough name="retry">

# Try again

`Retry` runs a step again after an error you name. Here that is `StoreBusy`, which often goes away after a short wait. Each bubble is one try of `Transactions.Begin`: up to four, with waits of 100, 200 and 400 milliseconds in between.

See [`Retry`](./errors/retry.md) and [Schedules](./errors/retry.md#schedules) for other ways to wait.

</FoamWalkthrough>

<FoamWalkthrough name="timeout">

# Set a time limit

`Timeout` asks a step to cancel when its time is up. `Projects.Fetch` has two seconds, and your code gets `TimedOut` if it stops because of that. A step that ignores its cancellation token runs to the end, and your code gets the late result.

See [`Timeout`](./errors/timeout.md) for how to pass the token on.

</FoamWalkthrough>

<FoamWalkthrough name="using">

# Close a resource

`Using` opens a resource, runs steps with it and disposes it afterwards, like the `using` statement in C#. The frame shows how long the lease is open. If `RenameProject` fails, `Transactions.Commit` does not run, but the lease is still disposed.

See [`Using`](./resources/index.md#using) for the steps that open and commit.

</FoamWalkthrough>
