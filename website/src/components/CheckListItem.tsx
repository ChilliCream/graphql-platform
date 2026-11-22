import type { ReactNode } from "react";

import { CheckIcon } from "@/src/components/CheckIcon";
import { languageAttribute } from "@/src/i18n/locale";

interface CheckListItemProps {
  readonly children: ReactNode;
  /** Tints the check icon. Defaults to the brand accent (`text-cc-accent`). */
  readonly iconClassName?: string;
  /** Extra classes for the row, e.g. layout overrides supplied by the caller. */
  readonly className?: string;
  /** Language of the content when it is not the one of the content around it. */
  readonly lang?: string;
}

/**
 * A single checklist row: an accent check mark beside arbitrary content. The
 * row primitive `CheckList`'s plain variant renders, and the shape `Offering`,
 * `PerkCard`, `ContactBand`, and `TierGrid` reimplement inline for their perk
 * and fact lists.
 */
export function CheckListItem({
  children,
  iconClassName = "text-cc-accent",
  className = "",
  lang,
}: CheckListItemProps) {
  return (
    <li className={`flex items-start gap-3 ${className}`.trim()}>
      <span className={`mt-1 flex-none ${iconClassName}`}>
        <CheckIcon />
      </span>
      <span className="text-cc-ink text-sm" {...languageAttribute(lang)}>
        {children}
      </span>
    </li>
  );
}
