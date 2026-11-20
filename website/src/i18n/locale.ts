import { LOCALES, resolveSite, stringSetLanguage } from "./config.mjs";

export type { Locale } from "./config.mjs";

/** The site this build produces, resolved once from the environment. */
export const SITE = resolveSite();

/** The locale this build renders. */
export const LOCALE = SITE.locale;

/** BCP 47 tag of {@link LOCALE} for `lang`, `hreflang` and `inLanguage`. */
export const LANGUAGE_TAG = LOCALES[LOCALE].languageTag;

/**
 * The `lang` attribute of the element that renders a string set, to spread
 * onto it: the build's language when the set is translated, English
 * otherwise. Empty in the English build, where no attribute is rendered.
 */
export function stringsLanguage(strings: object): { lang?: string } {
  return languageAttribute(stringSetLanguage(strings, LOCALE));
}

/**
 * A language tag as a `lang` attribute to spread onto an element, or nothing
 * for `undefined`. A prop with the value `undefined` would still be written
 * into the React payload and change the English output.
 */
export function languageAttribute(language: string | undefined): {
  lang?: string;
} {
  return language === undefined ? {} : { lang: language };
}
