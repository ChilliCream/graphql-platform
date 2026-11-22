import {
  type Locale,
  LOCALES,
  resolveSite,
  textLanguageTag,
} from "./config.mjs";

export type { Locale } from "./config.mjs";

/** The site this build produces, resolved once from the environment. */
export const SITE = resolveSite();

/** The locale this build renders. */
export const LOCALE = SITE.locale;

/** BCP 47 tag of {@link LOCALE} for `lang`, `hreflang` and `inLanguage`. */
export const LANGUAGE_TAG = LOCALES[LOCALE].languageTag;

/**
 * Whether the readers of this build's site cannot rely on hosts of other
 * parties. Such a site loads nothing from another host.
 */
export const RESTRICTED_NETWORK = LOCALES[LOCALE].restrictedNetwork;

/**
 * The other locales that are published, which the language switcher links
 * to. Empty while this build's locale is the only one.
 */
export const OTHER_LOCALES = (Object.keys(LOCALES) as Locale[]).filter(
  (locale) => locale !== LOCALE && SITE.urls[locale] !== null,
);

/**
 * The `lang` attribute of an element, to spread onto it, from the strings it
 * renders: the build's language when one of them is translated, English
 * otherwise. Pass the strings the element shows, not the whole string set, so
 * an entry that is not translated yet is marked as English. Empty in the
 * English build, where no attribute is rendered.
 */
export function textLanguage(...texts: string[]): { lang?: string } {
  return languageAttribute(textLanguageTag(texts, LOCALE));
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
