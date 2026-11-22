import { FaqSection } from "@/src/components/FaqSection";
import strings from "./PricingFaq.strings";

// The questions and their order. The texts come from the string set, so the
// section and the FAQ in the structured data read the same list.
const ITEM_IDS = [
  "free",
  "payg",
  "dedicated",
  "self",
  "access",
  "choosing",
] as const;

export const PRICING_FAQ_ITEMS = ITEM_IDS.map((id) => strings.items[id]);

/**
 * The pricing FAQ, rendered with the shared `FaqSection` disclosure list.
 */
export function PricingFaq() {
  return (
    <FaqSection
      id="faq"
      className="mt-24 scroll-mt-24 sm:mt-28"
      eyebrow={strings.eyebrow}
      heading={strings.heading}
      items={PRICING_FAQ_ITEMS}
    />
  );
}
