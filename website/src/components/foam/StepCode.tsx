import type { LineState } from "./CodeLine";
import { CodePane } from "./CodePane";
import { toLines } from "./codeLines";
import { useSyntax } from "./syntax";
import type { Run } from "./useRun";

interface StepCodeProps {
  readonly run: Run;
}

/** The code of the example, with each running step marked. */
export function StepCode({ run: { example, current, steps } }: StepCodeProps) {
  const { linq, fluent } = example.code;
  const code = example.code[useSyntax()];
  const states = new Map<number, LineState>();
  if (current) {
    states.set(code.lines[current.step], current.state);
  }
  if (example.parallel) {
    steps.forEach((step, index) => {
      if (step?.state === "running") {
        states.set(code.lines[index], "running");
      }
    });
  }
  return (
    <CodePane
      name={example.file}
      lines={toLines(code.text)}
      switchable={linq.text !== fluent.text}
      states={states}
    />
  );
}
