import type { LineState } from "./CodeLine";
import { CodePane } from "./CodePane";
import { callerLines } from "./snippets";
import type { Run } from "./useRun";

/** Marks the line of the caller that runs, and dims the cases it does not use. */
function callerStates({
  example: { caller },
  outcome,
  calling,
  finished,
}: Run): ReadonlyMap<number, LineState> {
  if (calling) {
    return new Map([
      [0, "running"],
      [1, "running"],
    ]);
  }
  const states = new Map<number, LineState>();
  if (!finished) {
    return states;
  }
  const used = outcome.ok
    ? 0
    : caller.arms.findIndex(({ type }) => type === outcome.result);
  callerLines(caller).forEach(({ arm }, line) => {
    if (arm === used) {
      states.set(line, outcome.ok ? "succeeded" : "failed");
    } else if (arm !== undefined) {
      states.set(line, "skipped");
    }
  });
  return states;
}

interface CallerCodeProps {
  readonly run: Run;
}

/** The code that runs the example and handles its result. */
export function CallerCode({ run }: CallerCodeProps) {
  return (
    <CodePane
      name="Your code"
      lines={callerLines(run.example.caller)}
      states={callerStates(run)}
    />
  );
}
