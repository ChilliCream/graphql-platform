"use client";

import { ListBulletsIcon } from "@/src/icons/ListBullets";
import { MenuLinesIcon } from "@/src/icons/MenuLines";
import { textLanguage } from "@/src/i18n/locale";
import strings from "./DocsToolbar.strings";
import { SIDEBAR_OPEN_EVENT } from "./SidebarDrawer";
import { TOC_OPEN_EVENT } from "./TocDrawer";

interface DocsToolbarProps {
  readonly menuLabel?: string;
  readonly menuPillLabel?: string;
}

export function DocsToolbar({
  menuLabel = strings.openMenu,
  menuPillLabel = strings.menu,
}: DocsToolbarProps) {
  return (
    <div className="pointer-events-none fixed inset-x-0 top-18 z-20 flex items-start justify-between px-4 py-3 print:hidden">
      <PillButton
        ariaLabel={menuLabel}
        event={SIDEBAR_OPEN_EVENT}
        label={menuPillLabel}
        className="lg:invisible 2xl:hidden"
      >
        <MenuLinesIcon className="h-3.5 w-3.5" aria-hidden="true" />
      </PillButton>
      <div className="pointer-events-auto flex items-center gap-2">
        <PillButton
          ariaLabel={strings.openTableOfContents}
          event={TOC_OPEN_EVENT}
          label={strings.onThisPage}
          iconPosition="right"
          className="2xl:hidden"
        >
          <ListBulletsIcon className="h-3.5 w-3.5" aria-hidden="true" />
        </PillButton>
      </div>
    </div>
  );
}

interface PillButtonProps {
  readonly ariaLabel: string;
  readonly event: string;
  readonly label: string;
  readonly children: React.ReactNode;
  readonly iconPosition?: "left" | "right";
  readonly className?: string;
}

function PillButton({
  ariaLabel,
  event,
  label,
  children,
  iconPosition = "left",
  className = "",
}: PillButtonProps) {
  return (
    <button
      type="button"
      aria-label={ariaLabel}
      onClick={() => window.dispatchEvent(new CustomEvent(event))}
      className={`border-cc-card-border bg-cc-bg/95 text-cc-ink-dim hover:bg-cc-bg pointer-events-auto inline-flex cursor-pointer items-center gap-2 rounded-md border px-3 py-1.5 text-xs font-medium shadow-sm backdrop-blur transition-colors ${className}`}
      {...textLanguage(ariaLabel, label)}
    >
      {iconPosition === "left" && children}
      {label}
      {iconPosition === "right" && children}
    </button>
  );
}
