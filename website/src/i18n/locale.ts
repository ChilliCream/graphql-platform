import { LOCALES, resolveSite } from "./config.mjs";

export type { Locale } from "./config.mjs";

/** The site this build produces, resolved once from the environment. */
export const SITE = resolveSite();

/** The locale this build renders. */
export const LOCALE = SITE.locale;

/** BCP 47 tag of {@link LOCALE} for `lang`, `hreflang` and `inLanguage`. */
export const LANGUAGE_TAG = LOCALES[LOCALE].languageTag;
