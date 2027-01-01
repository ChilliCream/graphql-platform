---
title: "FOAM231"
metaTitle: "FOAM231: Private method that cannot be part of a plan - Foam"
description: "Why a private Foam composition method can run only as part of its operation's plan."
---

**Private method that cannot be part of a plan.** FOAM231 reports a call or method reference that uses a private composition method outside its plan.

Foam checks the method's requirements and scopes at each call in the plan. A call from a property, an ordinary method, or a stored delegate does not go through those checks.

Call the method in `Execute` or in another private `IStep<T>` method that the plan runs. If another operation needs the same work, declare it as a `[Step]` record and compose that step in both plans.
