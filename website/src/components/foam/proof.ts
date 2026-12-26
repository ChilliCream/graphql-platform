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
const LOAD: Record<Syntax, CodeText> = {
  linq: { text: "        => from project in GetProjectById(Id)" },
  fluent: { text: "        => GetProjectById(Id)" },
};
const CHECK: Record<Syntax, string> = {
  linq: "           where CanWrite(project)",
  fluent: "            .Do(project => CanWrite(project))",
};
const END: CodeText = { text: "}" };

function linq(
  middle: readonly CodeText[],
  argument = "project",
  fails = true,
): readonly CodeText[] {
  const start = "           from renamed in Rename(";
  return [
    ...HEAD,
    LOAD.linq,
    ...middle,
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
  const start = `            .Then(${argument} => Rename(`;
  return [
    ...HEAD,
    LOAD.fluent,
    ...middle,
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
  "'Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.";

export const PROOFS: readonly Proof[] = [
  {
    id: "written",
    label: "As written",
    code: {
      linq: linq([{ text: CHECK.linq }], "project", false),
      fluent: fluent([{ text: CHECK.fluent }], "project", false),
    },
    explanation: "Rename gets the same project that passed CanWrite.",
  },
  {
    id: "removed",
    label: "Remove the check",
    code: {
      linq: linq([{ text: CHECK.linq, change: "removed" }]),
      fluent: fluent([{ text: CHECK.fluent, change: "removed" }]),
    },
    error: REQUIRES_PROJECT,
    explanation: "This path reaches Rename without calling CanWrite.",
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
          { text: CHECK.fluent },
          {
            text: "            .Map(project => project with { Id = 7 })",
            change: "added",
          },
        ],
        "copy",
      ),
    },
    error:
      "'Rename(copy, Name)' requires 'Writable' on input 'Project' with value 'copy'.",
    explanation:
      "CanWrite checked the original. Rename gets an unchecked copy.",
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
        { text: "            .Do(project => CanWrite(project)" },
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
    error: `${REQUIRES_PROJECT} The path 'Ok() at line 10' reaches the call without that fact.`,
    explanation:
      "Treating AccessDenied as success opens a path to Rename even when the check fails.",
  },
];
