using Foam;
using ProjectTracker;

var store = new ProjectStore();
var executor = new StepExecutor(store);
var lookup = await executor.ExecuteAsync(Projects.GetById(1));
Console.WriteLine($"Before: {lookup.Value.Name}");

foreach (var id in new[] { 1, 2, 3 })
{
    var text = await executor.ExecuteAsync(new RenameProject(id, "Launch")) switch
    {
        Project renamed => $"Renamed to {renamed.Name}",
        AccessDenied denied => $"Project {denied.Id} is read-only",
        ProjectNotFound missing => $"Project {missing.Id} is missing"
    };
    Console.WriteLine(text);
}

var title = await executor.ExecuteAsync(new ProjectTitle(1));
Console.WriteLine(title.IsOk ? title.Value : "Unknown");
var preview = await executor.ExecuteAsync(new FindOrPreview(3));
Console.WriteLine(preview.IsOk ? preview.Value.Name : "Unknown");
Console.WriteLine($"Plan: {RenameProject.Plan.Root.NodeType}");
