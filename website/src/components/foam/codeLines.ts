import type { Syntax } from "./syntax";

export interface CodeText {
  readonly text: string;
  readonly change?: "added" | "removed";
  /** Part of the line the compiler underlines. */
  readonly error?: { readonly start: number; readonly length: number };
}

export function toLines(code: string): readonly CodeText[] {
  return code.split("\n").map((text) => ({ text }));
}

/** Columns in front of the query, and in front of its other lines. */
const QUERY_START = "        => ".length;
const QUERY_INDENT: Record<Syntax, number> = { linq: QUERY_START, fluent: 8 };

/** The part of a composition that names the steps, without the record around it. */
export function queryOf(
  lines: readonly CodeText[],
  syntax: Syntax,
): readonly CodeText[] {
  const start = lines.findIndex(({ text }) => text.startsWith("        => "));
  return lines.slice(start, -1).map((line, i) => {
    const indent = i === 0 ? QUERY_START : QUERY_INDENT[syntax];
    const { text, error } = line;
    return {
      ...line,
      text: text.slice(indent),
      error: error && { ...error, start: error.start - indent },
    };
  });
}
