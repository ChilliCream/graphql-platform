import type { ReactNode } from "react";
import { DEFAULT_LOCALE, LOCALES } from "./config.mjs";
import { isTranslated } from "./translated";
import { TranslationNotice } from "./TranslationNotice";

interface RouteBodyProps {
  /** Path of the rendered route without base path, e.g. `/pricing`. */
  readonly path: string;
  /**
   * Whether the page has the fixed toolbar of a document (`DocsToolbar`)
   * above its body. The notice then keeps the distance the first heading has.
   */
  readonly belowToolbar?: boolean;
  readonly children: ReactNode;
}

/**
 * The body of a page. A route that this build does not render in its own
 * language shows the notice that it is not translated, followed by the body
 * marked as English, in an element that carries `data-untranslated-body` for
 * the check of the output. It takes the place of the fragment a page returns, or
 * wraps exactly one element. Around several children of another element it
 * would regroup them in the React payload and change the English page.
 */
export function RouteBody({
  path,
  belowToolbar = false,
  children,
}: RouteBodyProps) {
  if (isTranslated(path)) {
    return children;
  }
  return (
    <>
      <TranslationNotice path={path} belowToolbar={belowToolbar} />
      <div
        lang={LOCALES[DEFAULT_LOCALE].languageTag}
        className="contents"
        data-untranslated-body
      >
        {children}
      </div>
    </>
  );
}
