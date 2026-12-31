import { PersonGlyph } from "@/src/icons/PersonGlyph";

import { Headline } from "./Headline";
import { Legend } from "./Legend";
import { LegendItem } from "./LegendItem";

const DEVELOPER_COUNT = 10;
const AGENTS_PER_DEVELOPER = 12;

interface BuildsRowProps {
  readonly title: string;
  readonly buildsPerDeveloper: number;
}

function BuildsRow({ title, buildsPerDeveloper }: BuildsRowProps) {
  return (
    <div>
      <p className="text-cc-heading mb-2.5 text-sm font-semibold">{title}</p>
      <div className="grid grid-cols-5 gap-x-3 gap-y-4 sm:grid-cols-10">
        {Array.from({ length: DEVELOPER_COUNT }, (_, developer) => (
          <div key={developer} className="flex flex-col items-center gap-1.5">
            <PersonGlyph className="text-cc-heading size-6 shrink-0" />
            <div className="flex w-full flex-col gap-0.5">
              {Array.from({ length: buildsPerDeveloper }, (_, build) => (
                <span
                  key={build}
                  className="flex h-2 gap-0.5 overflow-hidden rounded-xs"
                >
                  <span className="bg-cc-amber h-full w-1/8" />
                  <span className="bg-cc-ink-dim/45 h-full grow" />
                </span>
              ))}
            </div>
          </div>
        ))}
      </div>
    </div>
  );
}

export function CiFanOutVisual() {
  return (
    <div>
      <Headline>Same team. Far more CI builds.</Headline>
      <BuildsRow title="Before agents" buildsPerDeveloper={1} />
      <div className="border-cc-card-border my-5 border-t" />
      <BuildsRow
        title="With agents"
        buildsPerDeveloper={AGENTS_PER_DEVELOPER}
      />
      <Legend>
        <LegendItem swatchClassName="bg-cc-amber" label="Changed code" />
        <LegendItem
          swatchClassName="bg-cc-ink-dim/45"
          label="Unchanged code, compiled again in every build"
        />
      </Legend>
    </div>
  );
}
