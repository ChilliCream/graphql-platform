import strings from "./site.strings";

/** Brand/site name, used for `og:site_name`, the title template, etc. */
export const SITE_NAME = "ChilliCream";

/** Default/brand title for the site (home page and `title.default`). */
export const SITE_TITLE = strings.title;

/** Twitter/X handle for `twitter:site`. */
export const TWITTER_HANDLE = "@Chilli_Cream";

/** `<title>` template applied to per-page titles, e.g. `"Blog - ChilliCream"`. */
export const TITLE_TEMPLATE = `%s - ${SITE_NAME}`;
