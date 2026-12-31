import { type Caller, CALLERS, COMPOSITION } from "./snippets";
import type { Syntax } from "./syntax";

/** Runnable examples. Each outcome is a timeline, in milliseconds. */

export type StepState =
  "idle" | "running" | "done" | "failed" | "skipped" | "canceled";

export interface StepEvent {
  readonly at: number;
  readonly step: number;
  readonly state: StepState;
  /** Shown below the step, e.g. its error. */
  readonly note?: string;
  /** What the step returned, shown inside its bubble. */
  readonly value?: string;
}

export interface FrameEvent {
  readonly at: number;
  readonly frame: "open" | "closed" | "failed";
  readonly note: string;
  /** The same as a sentence. */
  readonly text: string;
  /** Whether time runs out while the frame is open. */
  readonly deadline?: boolean;
}

export type ExampleEvent = StepEvent | FrameEvent;

export interface Outcome {
  readonly label: string;
  readonly events: readonly ExampleEvent[];
  readonly result: string;
  readonly ok: boolean;
  /** What is said at each moment, instead of the generated sentences. */
  readonly texts?: readonly string[];
}

interface ExampleCode {
  readonly text: string;
  /** For each step, the index of the line that runs it. */
  readonly lines: readonly number[];
}

export interface Example {
  readonly id: string;
  readonly tab: string;
  readonly title: string;
  readonly text: string;
  readonly file: string;
  readonly code: Readonly<Record<Syntax, ExampleCode>>;
  /** The code that runs the step and handles its result. */
  readonly caller: Caller;
  readonly steps: readonly string[];
  /** The steps start together instead of one after the other. */
  readonly parallel?: boolean;
  /** Steps surrounded by an open resource or a deadline. */
  readonly frame?: { readonly from: number; readonly to: number };
  readonly outcomes: readonly Outcome[];
  /** The moment of the first outcome that shows what the example is about. */
  readonly opensAt: number;
}

const RUN = 220;

function succeed(
  step: number,
  at: number,
  value: string,
  lasts = RUN,
): readonly ExampleEvent[] {
  return [
    { at, step, state: "running" },
    { at: at + lasts, step, state: "done", value },
  ];
}

function fail(
  step: number,
  at: number,
  error: string,
  lasts = RUN,
): readonly ExampleEvent[] {
  return [
    { at, step, state: "running" },
    { at: at + lasts, step, state: "failed", note: error },
  ];
}

function skip(at: number, ...steps: number[]): readonly ExampleEvent[] {
  return steps.map((step) => ({ at, step, state: "skipped", note: "skipped" }));
}

function wait(step: number, at: number, ms: number): ExampleEvent {
  return { at, step, state: "idle", note: `waits ${ms} ms` };
}

/** A step around an expression, which starts after `=> `. */
function stepCode(signature: string, type: string, body: string): string {
  const result = `    private IStep<${type}>`;
  const method =
    result.length + " Execute()".length > 45
      ? "\n        Execute()"
      : " Execute()";
  return `[Step]
public sealed partial record ${signature}
{
${result}${method}
        => ${body};
}`;
}

export const EXAMPLES: readonly Example[] = [
  {
    id: "then",
    tab: "Propagate",
    title: "Follow an error to the caller",
    text: "Compare a missing project with a denied edit. Notice where each run stops and which error the caller gets.",
    file: "RenameProject.cs",
    code: {
      linq: { text: COMPOSITION.linq, lines: [6, 7, 9] },
      fluent: { text: COMPOSITION.fluent, lines: [5, 7, 9] },
    },
    caller: CALLERS.rename,
    steps: ["Projects.GetById", "Projects.CanWrite", "Projects.Write.Rename"],
    opensAt: 3,
    outcomes: [
      {
        label: "Access denied",
        events: [
          ...succeed(0, 0, "Roadmap"),
          ...fail(1, 240, "AccessDenied"),
          ...skip(480, 2),
        ],
        result: "AccessDenied",
        ok: false,
        texts: [
          "Your code runs RenameProject for project 2.",
          "Projects.GetById looks for the project.",
          "The project exists. Projects.CanWrite checks if you can change it.",
          "The project is read-only, so Projects.CanWrite returns AccessDenied. Projects.Write.Rename does not run.",
          "The error arrives in your code, with its type:",
        ],
      },
      {
        label: "Succeeds",
        events: [
          ...succeed(0, 0, "Roadmap"),
          ...succeed(1, 240, "Ok"),
          ...succeed(2, 480, "Launch"),
        ],
        result: 'Project "Launch"',
        ok: true,
        texts: [
          "Your code runs RenameProject for project 1.",
          "Projects.GetById looks for the project.",
          "The project exists. Projects.CanWrite checks if you can change it.",
          "You can change it, so Projects.Write.Rename saves the new name.",
          "Projects.Write.Rename returns the renamed project.",
          "Your code gets the result:",
        ],
      },
      {
        label: "Not found",
        events: [...fail(0, 0, "ProjectNotFound"), ...skip(240, 1, 2)],
        result: "ProjectNotFound",
        ok: false,
        texts: [
          "Your code runs RenameProject for project 3.",
          "Projects.GetById looks for the project.",
          "There is no project 3, so Projects.GetById returns ProjectNotFound. The other steps do not run.",
          "The error arrives in your code, with its type:",
        ],
      },
    ],
  },
  {
    id: "orelse",
    tab: "Recover",
    title: "Do something else when a step fails",
    text: "Use OrElse to create a missing project. If the lookup succeeds, there’s nothing to create.",
    file: "OpenProject.cs",
    code: {
      linq: {
        text: stepCode(
          `OpenProject(
    int Id)`,
          "Project",
          `from p in Projects.GetById(Id)
            .OrElse(error => error switch
            {
                ProjectNotFound =>
                    Projects.Write.Create(Id),
                _ => error
            })
           select p`,
        ),
        lines: [5, 9],
      },
      fluent: {
        text: stepCode(
          `OpenProject(
    int Id)`,
          "Project",
          `Projects.GetById(Id)
            .OrElse(error => error switch
            {
                ProjectNotFound =>
                    Projects.Write.Create(Id),
                _ => error
            })`,
        ),
        lines: [5, 9],
      },
    },
    caller: CALLERS.open,
    steps: ["Projects.GetById", "Projects.Write.Create"],
    opensAt: 2,
    outcomes: [
      {
        label: "Missing",
        events: [
          ...fail(0, 0, "ProjectNotFound"),
          ...succeed(1, 260, "Untitled"),
        ],
        result: 'Project "Untitled"',
        ok: true,
      },
      {
        label: "Found",
        events: [...succeed(0, 0, "Roadmap"), ...skip(240, 1)],
        result: 'Project "Roadmap"',
        ok: true,
      },
    ],
  },
  {
    id: "whenall",
    tab: "In parallel",
    title: "Run steps at the same time",
    text: "WhenAll works like Task.WhenAll, but you get every value with its type. If one step fails, the others are asked to cancel.",
    file: "ProjectSummary.cs",
    code: {
      linq: {
        text: stepCode(
          `ProjectSummary(
    int Id)`,
          "string",
          `from both in WhenAll(
               Projects.Fetch(Id),
               Projects.CountMembers(Id))
           let p = both.Item1
           let n = both.Item2
           select
               $"{p.Name}, {n} members"`,
        ),
        lines: [6, 7],
      },
      fluent: {
        text: stepCode(
          `ProjectSummary(
    int Id)`,
          "string",
          `WhenAll(
                Projects.Fetch(Id),
                Projects.CountMembers(Id))
            .Map((p, n) =>
                $"{p.Name}, {n} members")`,
        ),
        lines: [6, 7],
      },
    },
    caller: CALLERS.summary,
    steps: ["Projects.Fetch", "Projects.CountMembers"],
    parallel: true,
    opensAt: 1,
    outcomes: [
      {
        label: "Both succeed",
        events: [
          { at: 0, step: 0, state: "running" },
          { at: 0, step: 1, state: "running" },
          { at: 260, step: 0, state: "done", value: "Launch" },
          { at: 480, step: 1, state: "done", value: "12" },
        ],
        result: '"Launch, 12 members"',
        ok: true,
      },
      {
        label: "One fails",
        events: [
          { at: 0, step: 0, state: "running" },
          { at: 0, step: 1, state: "running" },
          { at: 260, step: 0, state: "failed", note: "ProjectNotFound" },
          { at: 300, step: 1, state: "canceled", note: "canceled" },
        ],
        result: "ProjectNotFound",
        ok: false,
      },
    ],
  },
  {
    id: "retry",
    tab: "Retry",
    title: "Try again",
    text: "Name the error that is worth another try, how often to retry, and how long to wait. Other errors go straight to the caller.",
    file: "OpenLease.cs",
    code: {
      linq: {
        text: stepCode(
          `OpenLease`,
          "Lease",
          `from lease in Leases.Begin()
               .Retry(On<StoreBusy>(
                   Recurs(3) & Exponential(
                   TimeSpan.FromMilliseconds(
                       100))))
           select lease`,
        ),
        lines: [4, 4, 4, 4],
      },
      fluent: {
        text: stepCode(
          `OpenLease`,
          "Lease",
          `Leases.Begin()
            .Retry(On<StoreBusy>(
                Recurs(3) & Exponential(
                TimeSpan.FromMilliseconds(
                    100))))`,
        ),
        lines: [4, 4, 4, 4],
      },
    },
    caller: CALLERS.lease,
    steps: ["Try 1", "Try 2", "Try 3", "Try 4"],
    opensAt: 4,
    outcomes: [
      {
        label: "Third try works",
        events: [
          ...fail(0, 0, "StoreBusy", 100),
          wait(1, 100, 100),
          ...fail(1, 200, "StoreBusy", 100),
          wait(2, 300, 200),
          ...succeed(2, 500, "Lease", 100),
          ...skip(620, 3),
        ],
        result: "Lease",
        ok: true,
      },
      {
        label: "Always busy",
        events: [
          ...fail(0, 0, "StoreBusy", 100),
          wait(1, 100, 100),
          ...fail(1, 200, "StoreBusy", 100),
          wait(2, 300, 200),
          ...fail(2, 500, "StoreBusy", 100),
          wait(3, 600, 400),
          ...fail(3, 1000, "StoreBusy", 100),
        ],
        result: "StoreBusy",
        ok: false,
      },
    ],
  },
  {
    id: "timeout",
    tab: "Timeout",
    title: "Stop waiting",
    text: "Foam requests cancellation when time runs out. Here the step honors its token, so the caller gets TimedOut.",
    file: "FindProject.cs",
    code: {
      linq: {
        text: stepCode(
          `FindProject(
    int Id)`,
          "Project",
          `from p in Projects.Fetch(Id)
               .Timeout(
                   TimeSpan.FromSeconds(2))
           select p`,
        ),
        lines: [5],
      },
      fluent: {
        text: stepCode(
          `FindProject(
    int Id)`,
          "Project",
          `Projects.Fetch(Id)
            .Timeout(
                TimeSpan.FromSeconds(2))`,
        ),
        lines: [5],
      },
    },
    caller: CALLERS.find,
    steps: ["Projects.Fetch"],
    frame: { from: 0, to: 0 },
    opensAt: 2,
    outcomes: [
      {
        label: "Too slow",
        events: [
          { at: 0, step: 0, state: "running" },
          {
            at: 0,
            frame: "open",
            note: "2 seconds",
            text: "It has two seconds.",
            deadline: true,
          },
          {
            at: 700,
            frame: "failed",
            note: "time is up",
            text: "The time is up.",
          },
          { at: 700, step: 0, state: "canceled", note: "canceled" },
        ],
        result: "TimedOut",
        ok: false,
      },
      {
        label: "In time",
        events: [
          { at: 0, step: 0, state: "running" },
          {
            at: 0,
            frame: "open",
            note: "2 seconds",
            text: "It has two seconds.",
            deadline: true,
          },
          { at: 400, step: 0, state: "done", value: "Launch" },
          {
            at: 400,
            frame: "closed",
            note: "in time",
            text: "That was in time.",
          },
        ],
        result: 'Project "Launch"',
        ok: true,
      },
    ],
  },
  {
    id: "using",
    tab: "Using",
    title: "Close what you open",
    text: "This is the using statement for steps. The lease is disposed when the steps are done, also after an error.",
    file: "RenameWithLease.cs",
    code: {
      linq: {
        text: stepCode(
          `RenameWithLease(
    int Id, string Name)`,
          "Project",
          `Using(
            Leases.Begin(),
            lease =>
                from project in
                    new RenameProject(
                        Id, Name)
                from _ in Leases.Commit(lease)
                select project)`,
        ),
        lines: [6, 9, 11],
      },
      fluent: {
        text: stepCode(
          `RenameWithLease(
    int Id, string Name)`,
          "Project",
          `Using(
            Leases.Begin(),
            lease => new RenameProject(
                Id, Name)
                .Do(_ =>
                    Leases.Commit(lease)))`,
        ),
        lines: [6, 7, 10],
      },
    },
    caller: CALLERS.renameWithLease,
    steps: ["Leases.Begin", "RenameProject", "Leases.Commit"],
    frame: { from: 1, to: 2 },
    opensAt: 3,
    outcomes: [
      {
        label: "Succeeds",
        events: [
          ...succeed(0, 0, "Lease"),
          {
            at: 220,
            frame: "open",
            note: "lease open",
            text: "The lease is open.",
          },
          ...succeed(1, 260, "Launch"),
          ...succeed(2, 500, "Ok"),
          {
            at: 800,
            frame: "closed",
            note: "lease disposed",
            text: "Foam disposes the lease.",
          },
        ],
        result: 'Project "Launch"',
        ok: true,
      },
      {
        label: "Rename fails",
        events: [
          ...succeed(0, 0, "Lease"),
          {
            at: 220,
            frame: "open",
            note: "lease open",
            text: "The lease is open.",
          },
          ...fail(1, 260, "AccessDenied"),
          ...skip(500, 2),
          {
            at: 640,
            frame: "closed",
            note: "lease disposed",
            text: "Foam disposes the lease.",
          },
        ],
        result: "AccessDenied",
        ok: false,
      },
      {
        label: "Opening fails",
        events: [...fail(0, 0, "StoreBusy"), ...skip(240, 1, 2)],
        result: "StoreBusy",
        ok: false,
      },
    ],
  },
  {
    id: "foreach",
    tab: "For each",
    title: "Run a step for every item",
    text: "It works like a foreach loop and collects the values. The first error ends the loop.",
    file: "ReserveOrder.cs",
    code: {
      linq: {
        text: stepCode(
          `ReserveOrder(
    ImmutableArray<Line> Lines)`,
          "ImmutableArray<string>",
          `from skus in ForEach(
               Lines, line =>
                   Stock.Write.Reserve(line))
           select skus`,
        ),
        lines: [8, 8, 8],
      },
      fluent: {
        text: stepCode(
          `ReserveOrder(
    ImmutableArray<Line> Lines)`,
          "ImmutableArray<string>",
          `ForEach(
            Lines, line =>
                Stock.Write.Reserve(line))`,
        ),
        lines: [8, 8, 8],
      },
    },
    caller: CALLERS.reserve,
    steps: [
      "Stock.Write.Reserve A",
      "Stock.Write.Reserve B",
      "Stock.Write.Reserve C",
    ],
    opensAt: 3,
    outcomes: [
      {
        label: "B is sold out",
        events: [
          ...succeed(0, 0, "A"),
          ...fail(1, 240, "OutOfStock"),
          ...skip(480, 2),
        ],
        result: "OutOfStock",
        ok: false,
      },
      {
        label: "All in stock",
        events: [
          ...succeed(0, 0, "A"),
          ...succeed(1, 240, "B"),
          ...succeed(2, 480, "C"),
        ],
        result: '["A", "B", "C"]',
        ok: true,
      },
    ],
  },
];

export function findExample(id: string): Example {
  const example = EXAMPLES.find((e) => e.id === id);
  if (!example) {
    throw new Error(
      `Unknown Foam example "${id}". Use one of: ${EXAMPLES.map((e) => e.id).join(", ")}.`,
    );
  }
  return example;
}
