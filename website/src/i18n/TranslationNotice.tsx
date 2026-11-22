import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { DEFAULT_LOCALE, LOCALES } from "./config.mjs";
import { SITE, textLanguage } from "./locale";
import { Rich } from "./Rich";
import strings from "./TranslationNotice.strings";

interface TranslationNoticeProps {
  /** Path of the page without base path, e.g. `/pricing`. */
  readonly path: string;
  /** Whether a fixed toolbar lies over the top of the page body. */
  readonly belowToolbar: boolean;
}

/**
 * Tells the reader that the page below is not translated yet and links to
 * the page on the English site.
 */
export function TranslationNotice({
  path,
  belowToolbar,
}: TranslationNoticeProps) {
  return (
    <p
      data-translation-notice
      role="note"
      // The string has no placeholder, so its template is the text it shows.
      {...textLanguage(strings.notice)}
      // Below the toolbar the notice starts where the first heading of a
      // document starts (the top margin of an h1), so the buttons clear it.
      className={`border-cc-note/30 bg-cc-note/10 text-cc-ink mx-0 mb-6 border-y px-5 py-3 text-center text-sm ${belowToolbar ? "mt-10" : "mt-0"}`}
    >
      <Rich
        text={strings.notice}
        tags={{
          link: (children) => (
            // A plain anchor: the target is on the English site, which the
            // design-system link would map back to this site.
            <a
              href={toAbsoluteUrl(path, SITE.urls.en)}
              hrefLang={LOCALES[DEFAULT_LOCALE].languageTag}
              className="text-cc-accent decoration-cc-accent/30 hover:decoration-cc-accent underline underline-offset-2"
            >
              {children}
            </a>
          ),
        }}
      />
    </p>
  );
}
