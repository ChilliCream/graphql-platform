import { Card } from "@/src/design-system/Card";
import { SectionHeading } from "@/src/components/SectionHeading";
import { CloudGlyph } from "@/src/icons/CloudGlyph";
import { ShieldGlyph } from "@/src/icons/ShieldGlyph";
import { SupportGlyph } from "@/src/icons/SupportGlyph";
import { textLanguage } from "@/src/i18n/locale";
import strings from "./UnlockBand.strings";

/**
 * As monthly consumption grows, more unlocks. Thresholds are indicative and
 * still being finalized.
 */
const UNLOCKS = [
  strings.unlocks.business,
  strings.unlocks.enterprise,
  strings.unlocks.byoc,
];

/**
 * "Unlock more as you grow": a vertical list of spend thresholds, each unlocking
 * more support or deployment options. Modeled on Railway's pricing progression.
 */
export function UnlockBand() {
  return (
    <section
      aria-labelledby="unlock-heading"
      className="mt-24 scroll-mt-24 sm:mt-28"
      id="unlock"
    >
      <div className="mx-auto max-w-2xl">
        <SectionHeading
          align="center"
          title={strings.title}
          titleId="unlock-heading"
          description={strings.description}
        />
      </div>

      <ul className="mx-auto mt-10 flex max-w-3xl flex-col gap-3">
        {UNLOCKS.map((unlock, index) => (
          <UnlockRow key={unlock.title} unlock={unlock} index={index} />
        ))}
      </ul>
    </section>
  );
}

function UnlockRow({
  unlock,
  index,
}: {
  readonly unlock: (typeof UNLOCKS)[number];
  readonly index: number;
}) {
  const Glyph = UNLOCK_ICONS[index] ?? SupportGlyph;
  return (
    <Card as="li" className="flex items-center gap-4 p-5 sm:gap-5 sm:p-6">
      <span className="border-cc-card-border bg-cc-surface text-cc-accent flex size-11 shrink-0 items-center justify-center rounded-xl border">
        <Glyph className="size-5" />
      </span>
      <div className="min-w-0 flex-1">
        <h3
          className="font-heading text-cc-heading text-base font-semibold"
          {...textLanguage(unlock.title)}
        >
          {unlock.title}
        </h3>
        <p
          className="text-cc-ink-dim mt-1 text-sm text-pretty"
          {...textLanguage(unlock.description)}
        >
          {unlock.description}
        </p>
      </div>
      <span
        className="font-heading text-cc-heading shrink-0 text-lg font-semibold sm:text-xl"
        {...textLanguage(unlock.spend)}
      >
        {unlock.spend}
      </span>
    </Card>
  );
}

const UNLOCK_ICONS = [SupportGlyph, ShieldGlyph, CloudGlyph];
