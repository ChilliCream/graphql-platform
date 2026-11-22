import type { ComponentType } from "react";

import { CheckListItem } from "@/src/components/CheckListItem";
import { HighlightCard } from "@/src/components/HighlightCard";
import { OutlineButton, SolidButton } from "@/src/design-system/Button";
import { textLanguage } from "@/src/i18n/locale";

interface OfferingProps {
  readonly title: string;
  /** Short, mono-cased caption shown under the title. */
  readonly description?: string;
  /** Optional illustration centered at the top of the card. */
  readonly Icon?: ComponentType<{ readonly className?: string }>;
  /** Headline price, e.g. "$400", "Free", "Custom". */
  readonly price?: string;
  /** Note shown next to the price, e.g. "per month". */
  readonly priceNote?: string;
  readonly perks: readonly string[];
  readonly callToAction?: { readonly title: string; readonly link: string };
  /** Highlights the card with the accent ring and "Most Popular" badge. */
  readonly popular?: boolean;
  /** Overrides the popular badge label (defaults to "Most Popular"). */
  readonly popularLabel?: string;
  readonly headingLevel?: "h2" | "h3";
}

/**
 * The `lang` attribute of the element that renders the price. A number with
 * its currency sign alone ("$20") has no language, so it is set like the
 * prices next to it.
 */
function priceLanguage(price: string): { lang?: string } {
  return /\p{L}/u.test(price) ? textLanguage(price) : {};
}

export function Offering({
  title,
  description,
  Icon,
  price,
  priceNote,
  perks,
  callToAction,
  popular = false,
  popularLabel,
  headingLevel: Heading = "h3",
}: OfferingProps) {
  const CallToActionButton = popular ? SolidButton : OutlineButton;

  // Each section below is one subgrid row. When rendered inside an `OfferingGrid`
  // the card inherits the grid's row tracks (`grid-template-rows: subgrid`), so a
  // section (notably the variable-height description) lines up across every card
  // in the same row, keeping the price, divider, and perks aligned. The row count
  // must match the number of section cells rendered.
  const rowCount = 2 + (Icon ? 1 : 0) + (description ? 1 : 0) + (price ? 1 : 0);

  return (
    <HighlightCard
      subgrid
      rowCount={rowCount}
      gap="gap-0"
      padding="p-6 sm:p-7"
      highlight={popular}
      badgeLabel={popularLabel}
    >
      {Icon && (
        <div className="flex flex-col items-center text-center">
          <Icon className="text-cc-ink h-28 w-auto" />
          <Dots className="w-full" />
        </div>
      )}

      <Heading
        className="font-heading text-cc-heading text-xl font-semibold"
        {...textLanguage(title)}
      >
        {title}
      </Heading>
      {description && (
        <p
          className="text-cc-ink-dim mt-1 font-mono text-xs"
          {...textLanguage(description)}
        >
          {description}
        </p>
      )}

      {price && (
        <div className="mt-5">
          <p
            className="font-heading text-cc-heading text-h4 font-semibold"
            {...priceLanguage(price)}
          >
            {price}
          </p>
          {priceNote && (
            <p
              className="text-cc-ink-dim mt-1 font-mono text-xs"
              {...textLanguage(priceNote)}
            >
              {priceNote}
            </p>
          )}
        </div>
      )}

      <div className="flex h-full flex-col">
        <Dots />
        <ul className="flex flex-1 flex-col gap-3">
          {perks.map((perk) => (
            <CheckListItem key={perk} {...textLanguage(perk)}>
              {perk}
            </CheckListItem>
          ))}
        </ul>

        {callToAction && (
          <CallToActionButton
            href={callToAction.link}
            className="mt-7 w-full"
            {...textLanguage(callToAction.title)}
          >
            {callToAction.title}
          </CallToActionButton>
        )}
      </div>
    </HighlightCard>
  );
}

function Dots({ className = "" }: { readonly className?: string }) {
  return (
    <div
      aria-hidden="true"
      className={`border-cc-ink-faint my-5 border-t border-dashed ${className}`}
    />
  );
}
