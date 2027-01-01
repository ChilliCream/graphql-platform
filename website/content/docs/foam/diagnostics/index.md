---
title: "Diagnostics"
description: "Every Foam error and warning code, what it means, and a link to the page that shows how to fix it."
---

Each Foam message has a code. Find your code below. Its page shows why you got the message and how to fix it.

# Read a Foam message

Here is a build message:

```text wrap
'Normalize' uses 'System.String' as its value and as an error. A caller cannot tell a value from an error of the same type. Give the error its own type, for example a record. See https://chillicream.com/docs/foam/diagnostics/foam311 or docs/diagnostics/foam311.md in the Foam package.
```

It has these parts, in this order:

1. What is wrong, with the names from your code: `'Normalize' uses 'System.String' as its value and as an error.`
2. Why that is a problem: `A caller cannot tell a value from an error of the same type.`
3. How to fix it: `Give the error its own type, for example a record.`
4. Where to read more.

Some messages also name a fix that does not work. That sentence often starts with `Do not`.

- A build **error** stops the build. Start with the first error. One mistake can also cause C# compiler errors.
- A build **warning** does not stop the build.
- `NoWarn`, `.editorconfig`, `#pragma warning disable` and `[SuppressMessage]` can switch off a Foam warning, but never a Foam error. With `RunAnalyzers=false`, some checks do not run, and the build warns with [FOAM701](./foam701.md).
- A **runtime error** is an exception that Foam throws while your code runs. All codes from `FOAM901` are runtime errors.

# Declarations

Something is wrong with how a `[Step]` record is written.

| Code                    | Meaning                           | Severity |
| ----------------------- | --------------------------------- | -------- |
| [FOAM101](./foam101.md) | Invalid step record declaration   | Error    |
| [FOAM102](./foam102.md) | Invalid Execute member            | Error    |
| [FOAM103](./foam103.md) | Invalid Execute result signature  | Error    |
| [FOAM104](./foam104.md) | Non-positional step input storage | Error    |
| [FOAM105](./foam105.md) | Non-value step input              | Error    |
| [FOAM106](./foam106.md) | Factory parameter name collision  | Error    |
| [FOAM107](./foam107.md) | Reserved step member name         | Error    |
| [FOAM108](./foam108.md) | Reserved step type name           | Error    |

# Composition

Foam cannot read or run the way you put steps together in `Execute`.

| Code                    | Meaning                                      | Severity |
| ----------------------- | -------------------------------------------- | -------- |
| [FOAM201](./foam201.md) | Unrecognized plan construct                  | Error    |
| [FOAM202](./foam202.md) | Ambiguous step call                          | Error    |
| [FOAM203](./foam203.md) | Endless recursion                            | Error    |
| [FOAM204](./foam204.md) | Unmatched step argument                      | Error    |
| [FOAM205](./foam205.md) | Step used as data                            | Error    |
| [FOAM206](./foam206.md) | Unexpected operation binding                 | Error    |
| [FOAM207](./foam207.md) | Direct execution inside composition          | Error    |
| [FOAM208](./foam208.md) | Discarded success value                      | Warning  |
| [FOAM209](./foam209.md) | Execute is not private                       | Error    |
| [FOAM210](./foam210.md) | Unknown step                                 | Error    |
| [FOAM211](./foam211.md) | Statements before composition return         | Error    |
| [FOAM212](./foam212.md) | Helper returning a step                      | Error    |
| [FOAM213](./foam213.md) | Dynamically built step                       | Error    |
| [FOAM214](./foam214.md) | Indirect step value                          | Error    |
| [FOAM215](./foam215.md) | Step object initializer                      | Error    |
| [FOAM216](./foam216.md) | Non-positional step constructor call         | Error    |
| [FOAM217](./foam217.md) | Directive inside composition                 | Error    |
| [FOAM218](./foam218.md) | Composition nesting limit                    | Error    |
| [FOAM219](./foam219.md) | Unsupported query clause                     | Error    |
| [FOAM220](./foam220.md) | Steps that never run                         | Warning  |
| [FOAM221](./foam221.md) | ForEach of the collection                    | Error    |
| [FOAM222](./foam222.md) | Type cannot be named in generated code       | Error    |
| [FOAM224](./foam224.md) | Step contract not used                       | Warning  |
| [FOAM226](./foam226.md) | ParallelForEach without asynchronous work    | Warning  |
| [FOAM227](./foam227.md) | Invalid maxDegreeOfParallelism               | Error    |
| [FOAM229](./foam229.md) | Unsupported IfNull error                     | Error    |
| [FOAM230](./foam230.md) | Branches without a common type               | Error    |
| [FOAM231](./foam231.md) | Private method that cannot be part of a plan | Error    |

# Outcomes and errors

Something is wrong with a success, an error, or the code that handles an error.

| Code                    | Meaning                                     | Severity |
| ----------------------- | ------------------------------------------- | -------- |
| [FOAM301](./foam301.md) | Unclear leaf outcome                        | Error    |
| [FOAM302](./foam302.md) | Unknown error type                          | Error    |
| [FOAM304](./foam304.md) | Untyped error fallback                      | Warning  |
| [FOAM306](./foam306.md) | Error value used outside a switch           | Error    |
| [FOAM307](./foam307.md) | Step returned from MapError                 | Error    |
| [FOAM308](./foam308.md) | Invalid OrElse result                       | Error    |
| [FOAM309](./foam309.md) | Error handler on a step without errors      | Warning  |
| [FOAM310](./foam310.md) | Incomplete error switch                     | Error    |
| [FOAM311](./foam311.md) | Value type is also an error type            | Error    |
| [FOAM312](./foam312.md) | Validate over steps without errors          | Warning  |
| [FOAM313](./foam313.md) | Retry on an error that the step cannot have | Warning  |

# Conditions

A required check does not run, or Foam cannot prove that it does.

| Code                    | Meaning                                | Severity |
| ----------------------- | -------------------------------------- | -------- |
| [FOAM401](./foam401.md) | Missing input condition                | Error    |
| [FOAM402](./foam402.md) | Unproven postcondition                 | Error    |
| [FOAM403](./foam403.md) | Condition without an establishing step | Error    |
| [FOAM404](./foam404.md) | Unnamed postcondition argument         | Error    |
| [FOAM405](./foam405.md) | Attribute for the other kind of step   | Error    |
| [FOAM406](./foam406.md) | Unknown type parameter name            | Error    |
| [FOAM407](./foam407.md) | Open condition type                    | Error    |
| [FOAM408](./foam408.md) | Proof without a `bool` answer          | Error    |
| [FOAM409](./foam409.md) | Proof ignores the answer               | Warning  |
| [FOAM410](./foam410.md) | Guarded step outside of a composition  | Error    |
| [FOAM411](./foam411.md) | Unchecked result                       | Error    |

# Scopes and resources

Something is wrong with a resource or with a step that wraps steps.

| Code                    | Meaning                               | Severity |
| ----------------------- | ------------------------------------- | -------- |
| [FOAM501](./foam501.md) | Missing enclosing scope               | Error    |
| [FOAM502](./foam502.md) | Missing scoped resource               | Error    |
| [FOAM503](./foam503.md) | Fallible cleanup                      | Error    |
| [FOAM504](./foam504.md) | Missing resource release              | Error    |
| [FOAM505](./foam505.md) | Invalid wrapper signature             | Error    |
| [FOAM506](./foam506.md) | Incorrect wrapper child execution     | Error    |
| [FOAM507](./foam507.md) | Recovery inside open wrapper contract | Error    |
| [FOAM508](./foam508.md) | Omitted wrapper child                 | Error    |
| [FOAM509](./foam509.md) | Unknown provided resource type        | Error    |
| [FOAM510](./foam510.md) | Unsupported Using callback            | Error    |
| [FOAM511](./foam511.md) | Unsupported cancellation handler      | Error    |
| [FOAM512](./foam512.md) | Scoped resource used at the same time | Warning  |

# Mocha

A step cannot be used as a Mocha message.

| Code                    | Meaning                       | Severity |
| ----------------------- | ----------------------------- | -------- |
| [FOAM601](./foam601.md) | Incompatible message response | Error    |
| [FOAM602](./foam602.md) | Multiple message interfaces   | Error    |
| [FOAM603](./foam603.md) | Message entry precondition    | Error    |

# Methods that return a step

Foam cannot run a step returned by a method, resolver or endpoint, or ASP.NET Core cannot bind a Foam endpoint parameter.

| Code                    | Meaning                                           | Severity |
| ----------------------- | ------------------------------------------------- | -------- |
| [FOAM604](./foam604.md) | Method that calls itself                          | Error    |
| [FOAM605](./foam605.md) | Step not run by the endpoint                      | Error    |
| [FOAM606](./foam606.md) | Resolver without a value                          | Error    |
| [FOAM607](./foam607.md) | Resolver that hides its step                      | Error    |
| [FOAM608](./foam608.md) | Resolver type that Foam cannot use                | Warning  |
| [FOAM609](./foam609.md) | Endpoint parameter not supported under Native AOT | Warning  |

# Build settings

A setting of your project keeps Foam from generating or checking your steps.

| Code                    | Meaning                | Severity |
| ----------------------- | ---------------------- | -------- |
| [FOAM701](./foam701.md) | Analyzers switched off | Warning  |
| [FOAM702](./foam702.md) | Unsupported C# version | Error    |

# Runtime errors

Foam throws these while your code runs. The message starts with the code in square brackets.

| Code                    | Meaning                        | Severity |
| ----------------------- | ------------------------------ | -------- |
| [FOAM901](./foam901.md) | Uninitialized outcome          | Error    |
| [FOAM902](./foam902.md) | Value read on failure          | Error    |
| [FOAM903](./foam903.md) | Failure read on success        | Error    |
| [FOAM904](./foam904.md) | Missing service                | Error    |
| [FOAM905](./foam905.md) | Missing scoped resource        | Error    |
| [FOAM906](./foam906.md) | Declared cleanup failure       | Error    |
| [FOAM907](./foam907.md) | Null scoped resource           | Error    |
| [FOAM912](./foam912.md) | Non-disposable resource        | Error    |
| [FOAM917](./foam917.md) | Cleanup and body faults        | Error    |
| [FOAM923](./foam923.md) | Cleanup canceled after success | Error    |
| [FOAM924](./foam924.md) | Invalid OrElse result          | Error    |
| [FOAM925](./foam925.md) | Invalid MapError result        | Error    |
| [FOAM927](./foam927.md) | Recursion too deep             | Error    |
| [FOAM928](./foam928.md) | Missing services at startup    | Error    |
| [FOAM929](./foam929.md) | Unavailable startup check      | Error    |
| [FOAM931](./foam931.md) | Missing HTTP error response    | Error    |

# Execution plan errors

These are runtime errors too. You only see them when you write or change an [execution plan](../execution-plans.md) yourself, which is still planned.

| Code                    | Meaning                          | Severity |
| ----------------------- | -------------------------------- | -------- |
| [FOAM909](./foam909.md) | Missing Ok expression            | Error    |
| [FOAM910](./foam910.md) | Missing callee plan              | Error    |
| [FOAM913](./foam913.md) | Invalid node collection          | Error    |
| [FOAM914](./foam914.md) | Incompatible visitor result type | Error    |
| [FOAM915](./foam915.md) | Incompatible visitor node type   | Error    |
| [FOAM916](./foam916.md) | Replacement target not in plan   | Error    |
| [FOAM918](./foam918.md) | Composition call required        | Error    |
| [FOAM919](./foam919.md) | Unbound variable read            | Error    |
| [FOAM920](./foam920.md) | Plan has unbound variable reads  | Error    |
| [FOAM921](./foam921.md) | Direct variable replacement      | Error    |
| [FOAM922](./foam922.md) | Unverified plan services         | Error    |
| [FOAM930](./foam930.md) | Missing step entry               | Error    |
