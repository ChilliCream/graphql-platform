export const HANDLER = `public async Task<RenameResult> HandleAsync(
    RenameProjectCommand cmd,
    CancellationToken ct)
{
    var project =
        await store.FindAsync(cmd.Id, ct);
    if (project is null)
    {
        return RenameResult.NotFound(cmd.Id);
    }

    if (!project.Writable)
    {
        return RenameResult.AccessDenied(
            project.Id);
    }

    var renamed = project with
    {
        Name = cmd.Name
    };
    await store.SaveAsync(renamed, ct);
    return RenameResult.Success(renamed);
}`;

export const LEAF = `public static partial class Projects
{
    [Step]
    public readonly partial record struct
        GetById(int Id)
    {
        private Result<Project> Execute(
            ProjectStore store)
            => store.Find(Id) is { } project
                ? Ok(project)
                : Error(
                    new ProjectNotFound(Id));
    }
}`;

export const COMPOSITION = {
  linq: `[Step]
public sealed partial record RenameProject(
    int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in
               Projects.GetById(Id)
           where Projects.CanWrite(project)
           from renamed in
               Projects.Write.Rename(
                   project, Name)
           select renamed;
}`,
  fluent: `[Step]
public sealed partial record RenameProject(
    int Id, string Name)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id)
            .Do(project =>
                Projects.CanWrite(project))
            .Then(project =>
                Projects.Write.Rename(
                    project, Name));
}`,
};

export const REUSE = {
  linq: `[Step]
public sealed partial record ArchiveProject(int Id)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from archived in
               Projects.Write.Archive(project)
           select archived;
}`,
  fluent: `[Step]
public sealed partial record ArchiveProject(int Id)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id)
            .Do(project =>
                Projects.CanWrite(project))
            .Then(project =>
                Projects.Write.Archive(project));
}`,
};

/** A case of the result, and what the caller makes of it. */
export interface CallerArm {
  readonly type: string;
  readonly name: string;
  readonly value: string;
}

const LOCKED: CallerArm = {
  type: "AccessDenied",
  name: "error",
  value: '$"Project {error.Id} is read-only"',
};
const MISSING: CallerArm = {
  type: "ProjectNotFound",
  name: "error",
  value: '$"Project {error.Id} is missing"',
};
const BUSY: CallerArm = {
  type: "StoreBusy",
  name: "_",
  value: '"Try again later"',
};

function project(name: string, value: string): CallerArm {
  return { type: "Project", name, value: `$"${value} {${name}.Name}"` };
}

export interface Caller {
  /** The step to run. */
  readonly call: string;
  /** The value comes first, then the errors. */
  readonly arms: readonly CallerArm[];
}

export const CALLERS = {
  rename: {
    call: 'new RenameProject(id, "Launch")',
    arms: [project("renamed", "Renamed to"), LOCKED, MISSING],
  },
  open: {
    call: "new OpenProject(id)",
    arms: [project("project", "Opened")],
  },
  summary: {
    call: "new ProjectSummary(id)",
    arms: [{ type: "string", name: "summary", value: "summary" }, MISSING],
  },
  lease: {
    call: "new OpenLease()",
    arms: [{ type: "Lease", name: "_", value: '"The store is ready"' }, BUSY],
  },
  find: {
    call: "new FindProject(id)",
    arms: [
      project("project", "Found"),
      MISSING,
      { type: "TimedOut", name: "_", value: '"That took too long"' },
    ],
  },
  renameWithLease: {
    call: 'new RenameWithLease(id, "Launch")',
    arms: [
      project("renamed", "Renamed to"),
      LOCKED,
      MISSING,
      BUSY,
      { type: "CommitFailed", name: "_", value: '"Nothing was saved"' },
    ],
  },
  reserve: {
    call: "new ReserveOrder(lines)",
    arms: [
      {
        type: "ImmutableArray<string>",
        name: "skus",
        value: '$"Reserved {skus.Length} items"',
      },
      {
        type: "OutOfStock",
        name: "item",
        value: '$"{item.Sku} is sold out"',
      },
    ],
  },
} satisfies Record<string, Caller>;

/** Longest line of a caller that fits next to the code of its step. */
const MAX_COLUMNS = 45;

function armLines({ type, name, value }: CallerArm): readonly string[] {
  const line = `    ${type} ${name} => ${value},`;
  return line.length > MAX_COLUMNS
    ? [`    ${type} ${name}`, `        => ${value},`]
    : [line];
}

/** The lines of a caller, each with the case it belongs to. */
export function callerLines({
  call,
  arms,
}: Caller): readonly { readonly text: string; readonly arm?: number }[] {
  const cases = arms.flatMap((arm, i) =>
    armLines(arm).map((text) => ({ text, arm: i })),
  );
  const last = cases.length - 1;
  cases[last] = { ...cases[last], text: cases[last].text.slice(0, -1) };
  return [
    { text: "var result = await executor.ExecuteAsync(" },
    { text: `    ${call}, ct);` },
    { text: "" },
    { text: "return result switch" },
    { text: "{" },
    ...cases,
    { text: "};" },
  ];
}

export const PROVES = `public static partial class Projects
{
    private sealed class Writable;

    [Step]
    public sealed partial record CanWrite(
        [Ensures<Writable>] Project Project)
    {
        private IStep<Unit> Execute()
            => IsWritable(Project)
                ? Ok()
                : Error(new AccessDenied(
                    Project.Id));

        private static bool IsWritable(
            [Proves<Writable>] Project p)
            => p.Writable;
    }
}`;

export const REQUIRES = `public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct
            Rename(
                [Requires<Writable>]
                Project Project, string Name)
        {
            private Project Execute(
                ProjectStore store)
            {
                var updated = Project with
                {
                    Name = Name
                };
                store.Save(updated);
                return updated;
            }
        }
    }
}`;

export const EXECUTOR_HOST = `services.AddFoam();

var result = await executor.ExecuteAsync(
    new RenameProject(id, "Launch"), ct);`;

export const MOCHA_HOST = `[Step]
public sealed partial record GetProject(int Id)
    : IQuery<GetProject.Result>
{
    private IStep<Project> Execute()
        => Projects.GetById(Id);
}

var result = await sender.QueryAsync(
    new GetProject(1), ct);`;

export const HOT_CHOCOLATE_HOST = `namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById GetProject(
        [ID<Project>] int id)
        => Projects.GetById(id);
}`;

export const MINIMAL_API_HOST = `app.MapGet("/projects/{id}",
    (int id) => Projects.GetById(id));`;
