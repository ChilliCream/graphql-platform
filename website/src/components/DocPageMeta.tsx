import { DEFAULT_LOCALE } from "@/src/i18n/config.mjs";
import { LANGUAGE_TAG, LOCALE, textLanguage } from "@/src/i18n/locale";
import { Rich } from "@/src/i18n/Rich";
import strings from "./DocPageMeta.strings";

type DocPageMetaProps = {
  isoDate: string;
  displayDate: string;
  author: string;
};

export function DocPageMeta({
  isoDate,
  displayDate,
  author,
}: DocPageMetaProps) {
  // The display date is formatted for English. Another locale formats the
  // day of the same UTC timestamp in its own way.
  const date =
    LOCALE === DEFAULT_LOCALE
      ? displayDate
      : new Intl.DateTimeFormat(LANGUAGE_TAG, {
          dateStyle: "long",
          timeZone: "UTC",
        }).format(new Date(isoDate));

  return (
    <footer className="text-cc-ink-dim mt-12 text-right text-sm">
      <span {...textLanguage(strings.maintained)}>{strings.maintained}</span>
      {/* The language is the one of the sentence. The date is written in
          the locale of the build and the author is a name. */}
      <span {...textLanguage(strings.updated)}>
        <Rich
          text={strings.updated}
          values={{ date, author }}
          tags={{
            date: (children) => (
              <time dateTime={isoDate}>
                <strong>{children}</strong>
              </time>
            ),
            author: (children) => <strong>{children}</strong>,
          }}
        />
      </span>
    </footer>
  );
}
