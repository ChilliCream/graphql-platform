import type { CodeText } from "./codeLines";
import type { Syntax } from "./syntax";

/** The edits a visitor can make to `RenameProject`, and what the compiler says. */
export type ProofVariant = "written" | "removed" | "swapped" | "ignored";

export interface Proof {
  readonly id: ProofVariant;
  readonly label: string;
  readonly code: Readonly<Record<Syntax, readonly CodeText[]>>;
  /** Compiler message, or undefined when the code builds. */
  readonly error?: string;
  readonly explanation: string;
}

const HEAD: readonly CodeText[] = [
  { text: "[Step]" },
  { text: "public sealed partial record RenameProject(" },
  { text: "    int Id, string Name)" },
  { text: "{" },
  { text: "    private IStep<Project> Execute()" },
];
const LOAD: Record<Syntax, readonly CodeText[]> = {
  linq: [
    { text: "        => from project in" },
    { text: "               Projects.GetById(Id)" },
  ],
  fluent: [{ text: "        => Projects.GetById(Id)" }],
};
const CHECK = {
  linq: "           where Projects.CanWrite(project)",
  fluent: [
    "            .Do(project =>",
    "                Projects.CanWrite(project))",
  ],
};
const END: CodeText = { text: "}" };

function linq(
  middle: readonly CodeText[],
  argument = "project",
  fails = true,
): readonly CodeText[] {
  const start = "                   ";
  return [
    ...HEAD,
    ...LOAD.linq,
    ...middle,
    { text: "           from renamed in" },
    { text: "               Projects.Write.Rename(" },
    {
      text: `${start}${argument}, Name)`,
      error: fails
        ? { start: start.length, length: argument.length }
        : undefined,
    },
    { text: "           select renamed;" },
    END,
  ];
}

function fluent(
  middle: readonly CodeText[],
  argument = "project",
  fails = true,
): readonly CodeText[] {
  const start = "                    ";
  return [
    ...HEAD,
    ...LOAD.fluent,
    ...middle,
    { text: `            .Then(${argument} =>` },
    { text: "                Projects.Write.Rename(" },
    {
      text: `${start}${argument}, Name));`,
      error: fails
        ? { start: start.length, length: argument.length }
        : undefined,
    },
    END,
  ];
}

const REQUIRES_PROJECT =
  "'Projects.Write.Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.";

export const PROOFS: readonly Proof[] = [
  {
    id: "written",
    label: "As written",
    code: {
      linq: linq([{ text: CHECK.linq }], "project", false),
      fluent: fluent(
        CHECK.fluent.map((text) => ({ text })),
        "project",
        false,
      ),
    },
    explanation:
      "Projects.Write.Rename gets the same project that passed Projects.CanWrite.",
  },
  {
    id: "removed",
    label: "Remove the check",
    code: {
      linq: linq([{ text: CHECK.linq, change: "removed" }]),
      fluent: fluent(CHECK.fluent.map((text) => ({ text, change: "removed" }))),
    },
    error: REQUIRES_PROJECT,
    explanation:
      "This path reaches Projects.Write.Rename without calling Projects.CanWrite.",
  },
  {
    id: "swapped",
    label: "Swap the project",
    code: {
      linq: linq(
        [
          { text: CHECK.linq },
          {
            text: "           let copy = project with { Id = 7 }",
            change: "added",
          },
        ],
        "copy",
      ),
      fluent: fluent(
        [
          ...CHECK.fluent.map((text) => ({ text })),
          {
            text: "            .Map(project => project with { Id = 7 })",
            change: "added",
          },
        ],
        "copy",
      ),
    },
    error:
      "'Projects.Write.Rename(copy, Name)' requires 'Writable' on input 'Project' with value 'copy'.",
    explanation:
      "Projects.CanWrite checked the original. Projects.Write.Rename gets an unchecked copy.",
  },
  {
    id: "ignored",
    label: "Ignore AccessDenied",
    code: {
      linq: linq([
        { text: CHECK.linq },
        {
          text: "               .OrElse(error => error switch",
          change: "added",
        },
        { text: "               {", change: "added" },
        { text: "                   AccessDenied => Ok(),", change: "added" },
        { text: "                   _ => error", change: "added" },
        { text: "               })", change: "added" },
      ]),
      fluent: fluent([
        { text: CHECK.fluent[0] },
        { text: "                Projects.CanWrite(project)" },
        {
          text: "                .OrElse(error => error switch",
          change: "added",
        },
        { text: "                {", change: "added" },
        { text: "                    AccessDenied => Ok(),", change: "added" },
        { text: "                    _ => error", change: "added" },
        { text: "                }))", change: "added" },
      ]),
    },
    error: `${REQUIRES_PROJECT} The path 'Ok() at line 11' reaches the call without that fact.`,
    explanation:
      "Treating AccessDenied as success opens a path to Projects.Write.Rename even when the check fails.",
  },
];
