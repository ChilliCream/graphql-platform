# Inspect a project preview plan

From `Foam/`, run the inspection example.

```sh
dotnet run --project examples/Inspection -- mermaid
dotnet run --project examples/Inspection -- json
dotnet run --project examples/Inspection -- check
```

The preview plan includes both alternatives, the recovery, and two calls to `Projects.GetById`. The rule checks whether each visible branch can return `ProjectNotFound`. The `True` branch handles the error by returning a placeholder. The `False` branch uses `FindOrPreview` and does another lookup whose failure can reach the caller.

The registration check looks up possible dependencies from both branches. It reports `Registered: ProjectTracker.ProjectStore` because a factory for that key is registered. Both the check and JSON render service types in CLR form. It checks keys without creating services. `Unknown` identifies missing dependency information, even if the tool could already check some keys. To see the steps one request actually took, pass a `CallLog` from [Foam.Testing](../../src/Foam.Testing/README.md) to the runtime.

The JSON includes each site's owner type name and structural address. It also includes source locations, authored edge roles and any recorded contracts. `PlanTools.FindMovedSites` compares structural addresses across two supplied builds of the same plan and reports known locations that moved. The inspection test compares two builds with the same site addresses after inserting a source line.
