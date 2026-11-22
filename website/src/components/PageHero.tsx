import type { ReactNode } from "react";
import { textLanguage } from "@/src/i18n/locale";

interface PageHeroProps {
  readonly eyebrow?: string;
  readonly title: ReactNode;
  readonly subtitle?: string;
  readonly teaser?: ReactNode;
  readonly children?: ReactNode;
}

/**
 * The `lang` attribute of the element that renders a text of the hero. A
 * text that is given as markup carries the language of its parts itself.
 */
function language(text: ReactNode): { lang?: string } {
  return typeof text === "string" ? textLanguage(text) : {};
}

export function PageHero({
  eyebrow,
  title,
  subtitle,
  teaser,
  children,
}: PageHeroProps) {
  return (
    <section className="py-16 text-center sm:py-24">
      {eyebrow && (
        <div
          className="text-cc-ink-dim mb-3 font-mono text-xs font-semibold tracking-widest uppercase"
          {...language(eyebrow)}
        >
          {eyebrow}
        </div>
      )}
      <h1
        className="text-cc-ink text-5xl leading-tight font-semibold tracking-tight sm:text-6xl lg:text-7xl"
        {...language(title)}
      >
        {title}
      </h1>
      {subtitle && (
        <p
          className="text-cc-ink mt-2 text-5xl leading-tight font-semibold tracking-tight sm:text-6xl lg:text-7xl"
          {...language(subtitle)}
        >
          {subtitle}
        </p>
      )}
      {teaser && (
        <p
          className="text-cc-ink-dim mx-auto mt-6 max-w-2xl text-base sm:text-lg"
          {...language(teaser)}
        >
          {teaser}
        </p>
      )}
      {children}
    </section>
  );
}
