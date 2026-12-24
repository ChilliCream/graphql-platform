import type { Example, ExampleEvent, Outcome, StepEvent } from "./examples";

/** A position in the run of an example. */
export interface Moment {
  /** How many events have happened. */
  readonly cursor: number;
  readonly text: string;
  /** The steps that start here, or that will not run. */
  readonly steps: readonly number[];
}

/** Events this close to each other are one moment, in milliseconds. */
const TOGETHER = 40;

const STARTS: readonly StepEvent["state"][] = [
  "running",
  "skipped",
  "canceled",
];

function sentence(names: readonly string[], event: StepEvent): string {
  const subject = names.join(" and ");
  const many = names.length > 1;
  switch (event.state) {
    case "running":
      return `${subject} ${many ? "run" : "runs"}.`;
    case "done":
      return `${subject} returns ${event.value}.`;
    case "failed":
      return `${subject} fails with ${event.note}.`;
    case "skipped":
      return `${subject} ${many ? "do" : "does"} not run.`;
    case "canceled":
      return `${subject} is canceled.`;
    case "idle":
      return `${subject} ${event.note}.`;
  }
}

function describe({ steps }: Example, events: readonly ExampleEvent[]): string {
  const sentences: string[] = [];
  for (let i = 0; i < events.length; i++) {
    const event = events[i];
    if ("frame" in event) {
      sentences.push(event.text);
      continue;
    }
    const names = [steps[event.step]];
    // Steps that start or stop together share a sentence.
    while (STARTS.includes(event.state) && i + 1 < events.length) {
      const next = events[i + 1];
      if ("frame" in next || next.state !== event.state) {
        break;
      }
      names.push(steps[next.step]);
      i++;
    }
    sentences.push(sentence(names, event));
  }
  return sentences.join(" ");
}

/** The run of an example, from the call to the result. */
export function momentsOf(
  example: Example,
  { events, texts }: Outcome,
): readonly Moment[] {
  const moments: Moment[] = [
    {
      cursor: 0,
      text: `Your code runs ${example.file.replace(".cs", "")}.`,
      steps: [],
    },
  ];
  for (let from = 0; from < events.length;) {
    const later = events.findIndex(({ at }) => at - events[from].at > TOGETHER);
    const cursor = later < 0 ? events.length : later;
    const now = events.slice(from, cursor);
    moments.push({
      cursor,
      text: describe(example, now),
      steps: now.flatMap((event) =>
        "step" in event && STARTS.includes(event.state) ? [event.step] : [],
      ),
    });
    from = cursor;
  }
  moments.push({ cursor: events.length, text: "Your code gets", steps: [] });
  return texts
    ? moments.map((moment, i) => ({ ...moment, text: texts[i] }))
    : moments;
}
