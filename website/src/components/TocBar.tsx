import type { TocSection } from "./TableOfContents";

interface TocBarProps {
  readonly sections: readonly TocSection[];
}

/** The sections of a wide docs page, in one line that stays below the header. */
export function TocBar({ sections }: TocBarProps) {
  return (
    <nav
      aria-label="On this page"
      className="border-cc-card-border bg-cc-bg/95 sticky top-18 z-10 hidden border-b backdrop-blur xl:block print:hidden"
    >
      <ul className="flex h-12 gap-6 px-12 text-[13px] whitespace-nowrap">
        {sections.map(({ h2 }) => (
          <li key={h2.id} className="flex">
            <a
              href={`#${h2.id}`}
              data-toc-link={h2.id}
              className="text-cc-ink-dim hover:text-cc-heading data-active:border-cc-accent -mb-px flex items-center border-b-2 border-transparent transition-colors"
            >
              {h2.text}
            </a>
          </li>
        ))}
      </ul>
    </nav>
  );
}
