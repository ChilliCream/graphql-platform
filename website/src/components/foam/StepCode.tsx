import { CodePane } from "./CodePane";
import { toLines } from "./codeLines";
import { useSyntax } from "./syntax";
import type { Run } from "./useRun";

interface StepCodeProps {
  readonly run: Run;
}

/** The code of the example, with the line that runs marked. */
export function StepCode({ run: { example, current } }: StepCodeProps) {
  const { linq, fluent } = example.code;
  const code = example.code[useSyntax()];
  return (
    <CodePane
      name={example.file}
      lines={toLines(code.text)}
      switchable={linq.text !== fluent.text}
      states={
        current
          ? new Map([[code.lines[current.step], current.state]])
          : undefined
      }
    />
  );
}
