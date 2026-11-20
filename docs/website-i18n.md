# Website internationalization

<!-- spell-checker:ignore hreflang indexnow Josefin llms noindex opengraph prerendered Shiki sidecar sidecars Turbopack -->

The website in `website/` is built once per locale. English is the source locale and stays at the root of the site. Simplified Chinese is the second locale. This document is the contract for both: how a build selects its locale, where strings and translated content live, how a route counts as translated, and how the build, nginx and SEO pieces fit.

## Status

The foundation is in the repository. The remaining parts are specified here, and the State column names the slice that delivers each of them. A slice that lands sets its rows to Built and corrects the sections it implements where the result differs.

| Part                                                                                | State   |
| ----------------------------------------------------------------------------------- | ------- |
| Locale selection from shell and `.env` files, site URLs, base path                  | Built   |
| One output directory per origin, removal of obsolete output, sitemap at origin root | Built   |
| The switch that publishes Chinese                                                   | Built   |
| String sets, `format`, `Rich`, ownership, freshness, `i18n:stamp`, the loader       | Built   |
| String sets of the 404 body, the docs page actions and the support thank-you page   | Built   |
| Link resolution for authored links (`resolveLink`)                                  | Built   |
| Dev server per locale, English output comparison                                    | Built   |
| Translated content tree, loaders, heading ids, `i18n:check`, `i18n:sync`, coverage  | Slice 1 |
| String sets of the remaining chrome, language switcher                              | Slice 2 |
| Route inventory, status of documents and lists, fallback bodies, notice, canonical  | Slice 3 |
| `hreflang`, robots, RSS, sidecars, IndexNow, validators on the route inventory      | Slice 4 |
| Chinese typography, third parties on the Chinese site, Chinese search index         | Slice 5 |
| nginx, Dockerfile, workflows, output and navigation checks                          | Slice 6 |

## Locales

| Locale id | URL segment | Language tag | `og:locale` | Site in production              |
| --------- | ----------- | ------------ | ----------- | ------------------------------- |
| `en`      | none        | `en`         | `en_US`     | `https://chillicream.com`       |
| `zh-cn`   | `zh-cn`     | `zh-CN`      | `zh_CN`     | `https://chillicream.com/zh-cn` |

- The locale id is lower case and is what file names, directories, URLs, environment variables and code use.
- The language tag is what `lang`, `hreflang` and `inLanguage` use. Read it from `LOCALES[locale].languageTag`, never write `zh-CN` by hand in components.
- `LOCALES` in `website/src/i18n/config.mjs` is the registry.

## How a build selects its locale

The locale is a constant of the build. One `next build` renders one locale. The route tree in `app/` exists once and is built again for each locale. Nothing passes a locale through props, params or context, and no route file is duplicated per locale.

`website/src/i18n/config.mjs` is the only module that reads the configuration. It is plain ESM without imports, and `next.config.ts`, the app and the node scripts all load it.

| Variable                     | Meaning                                                                | Default                        |
| ---------------------------- | ---------------------------------------------------------------------- | ------------------------------ |
| `NEXT_PUBLIC_SITE_LOCALE`    | Locale this build renders. Set by the build script, not by hand.       | `en`                           |
| `NEXT_PUBLIC_SITE_URL`       | Origin of the English site.                                            | `https://chillicream.com`      |
| `NEXT_PUBLIC_SITE_URL_ZH_CN` | Base URL of the Chinese site.                                          | `<NEXT_PUBLIC_SITE_URL>/zh-cn` |
| `NEXT_PUBLIC_PUBLISH_ZH_CN`  | `true` publishes the Chinese locale. This is the only switch for that. | not published                  |

The variables come from the shell or from the `.env` files Next.js reads (`.env`, `.env.production`, `.env.local`). A variable of the shell wins. `scripts/i18n/locale.mjs` loads the `.env` files with the loader of the installed Next.js before it resolves the site, and the build it starts inherits the result. Every script that resolves the site calls `loadEnvironment()` from `scripts/i18n/outputs.mjs` first.

`resolveSite()` turns the variables into a `Site`: `locale`, `urls` (base URL per locale, `null` for a locale that is not published), `url` (base URL of this build), `origin`, `basePath` and `outputDirectory`. The base path is the path of the build's own URL. Nothing else configures the Next.js `basePath`.

App code reads the result through two modules:

- `@/src/i18n/locale`: `SITE`, `LOCALE`, `LANGUAGE_TAG`.
- `@/src/helpers/siteUrl`: `SITE_URL` (base URL of this build's site), `SITE_ORIGIN`, `toAbsoluteUrl()`.

Rules:

- Builds and dev servers start through `scripts/i18n/locale.mjs` (`npm run build`, `build:en`, `build:zh-cn`, `dev:zh-cn`). Do not run `next build` for another locale by hand.
- There is no middleware, no server runtime and no redirect by geography or `Accept-Language`. A visitor changes language through the language switcher.

### The switch

While `NEXT_PUBLIC_PUBLISH_ZH_CN` is not `true`:

- `npm run build` skips the Chinese build and removes Chinese output of an earlier build: the English build recreates `out/`, and the skipped step deletes `out-zh-cn/`.
- `SITE.urls["zh-cn"]` is `null`. Everything that advertises Chinese (the language switcher, `hreflang`, the second sitemap line in `robots.txt`) is rendered only when that URL is not `null`, so the English output is the same as before this work.
- Building `zh-cn` directly does nothing but that removal.

`npm run dev:zh-cn` turns the switch on for its own process.

## Site layouts

The Chinese site URL is either `/zh-cn` of the English origin or an origin of its own without a path. `resolveSite()` rejects every other URL. The layout follows from the URL.

| Layout     | Example                         | `basePath` | Output directory | `public/` files                | Sitemap              |
| ---------- | ------------------------------- | ---------- | ---------------- | ------------------------------ | -------------------- |
| Root       | `https://chillicream.com`       | none       | `out/`           | In `out/`                      | `/sitemap.xml`       |
| Prefixed   | `https://chillicream.com/zh-cn` | `/zh-cn`   | `out/zh-cn/`     | Shared, served from the origin | `/sitemap-zh-cn.xml` |
| Standalone | `https://chillicream.cn`        | none       | `out-zh-cn/`     | In `out-zh-cn/`                | `/sitemap.xml`       |

- Every origin has one output directory, and one directory holds one origin. A build never writes into the directory of another origin.
- After the build of a prefixed site, `finishPrefixedSite()` removes every top-level entry of `public/` and `robots.txt` from `out/zh-cn/` and moves its sitemap to `out/sitemap-zh-cn.xml`. A sitemap covers the URLs below its own directory, and the root page `/zh-cn` is not below `/zh-cn/`. `sitemapUrl()` in `config.mjs` returns the public URL.
- `removeObsoleteOutput()` deletes the output of a layout that is no longer configured: `out/zh-cn/` and `out/sitemap-zh-cn.xml` when the Chinese site is not prefixed, `out-zh-cn/` when it is not standalone.

What gets the prefix in a prefixed build:

| Reference                                             | Prefixed     | Rule                                                                                     |
| ----------------------------------------------------- | ------------ | ---------------------------------------------------------------------------------------- |
| `next/link`, `useRouter()`                            | Yes, by Next | Use these for every link to a page. `usePathname()` returns the path without the prefix. |
| `/_next/static/...` scripts, styles and fonts         | Yes, by Next | Each locale has its own `_next/` directory.                                              |
| Metadata URLs given as paths (icons, manifest)        | Yes, by Next | `metadataBase` is `SITE_URL`, and Next joins its path with the given path.               |
| File-convention routes (`opengraph-image`)            | Yes          | Exported per locale.                                                                     |
| Files of `public/` (`/images/...`, `/_optimized/...`) | No           | Write the path as it is in `src`, `srcSet` and plain `<a href>`.                         |
| A raw `<a href="/pricing">`                           | No           | Not allowed for pages. It leaves the Chinese site.                                       |
| `fetch("/docs/x.md")` in client code                  | No           | Build the URL from `SITE.basePath`.                                                      |

### Links and absolute URLs

Content and data are written for the English site. `resolveLink(href, SITE)` in `config.mjs` classifies a link target for a site in another locale:

| Target                                                         | Kind       | Rendered as                              |
| -------------------------------------------------------------- | ---------- | ---------------------------------------- |
| `/docs/nitro`, `/pricing#plans`                                | `page`     | `next/link`, inside the site             |
| `https://chillicream.com/services/support`, the English origin | `page`     | `next/link` to `/services/support`       |
| `/images/a.png`, `https://chillicream.com/resources/a.png`     | `file`     | Plain `<a>` to the file at the site root |
| Any other URL                                                  | `external` | Unchanged                                |

- The design-system `Link` applies it in every build of a locale other than English. Markdown links and reference definitions render through `Link`. A raw `<a>` element written in MDX does not, so content links use Markdown syntax. The English build keeps its links as authored.
- A component that renders a link from data (a path or URL in a variable) uses the design-system `Link` or calls `resolveLink`.
- Canonical, `og:url`, `hreflang`, sitemap and structured-data URLs are absolute and come from `toAbsoluteUrl(path)`. It resolves a page path against `SITE_URL` and a `public/` path against `SITE_ORIGIN`. Do not pass these as paths and let Next join them.
- The root page of a prefixed site is `https://chillicream.com/zh-cn`, without a trailing slash, in links, canonical URLs and the sitemap. Its files are `out/zh-cn/index.html` and `out/zh-cn/index.md`.
- A new top-level directory in `public/` is added to `SHARED_PUBLIC_DIRECTORIES` in `config.mjs`. The Chinese build and `npm run test:i18n` fail until it is.

## UI strings

A string set is a module that sits next to the component that uses it and exports one object of strings.

```text
src/components/Footer.tsx
src/components/Footer.strings.ts          English, the source
src/components/Footer.strings.zh-cn.ts    Chinese
```

```ts
// Footer.strings.ts
export default {
  company: "Company",
  rights: "© {year} ChilliCream, Inc. ・ All Rights Reserved",
  terms: "By using this site you accept our <link>Terms of Service</link>.",
};
```

```ts
// Footer.strings.zh-cn.ts
// sourceHash: 3f1c9a0b7d2e4856
import type source from "./Footer.strings";

export default {
  company: "公司",
  rights: "© {year} ChilliCream, Inc. ・ 保留所有权利",
  terms: "使用本网站即表示你接受我们的<link>服务条款</link>。",
} satisfies typeof source;
```

```tsx
// Footer.tsx, a server or a client component
import { Rich } from "@/src/i18n/Rich";
import { format } from "@/src/i18n/richText";
import strings from "./Footer.strings";

<h3>{strings.company}</h3>
<p aria-label={format(strings.rights, { year })}>
  <Rich text={strings.rights} values={{ year }} />
</p>
<Rich
  text={strings.terms}
  tags={{ link: (children) => <Link href="/legal/terms-of-service">{children}</Link> }}
/>
```

Syntax of a string:

| Syntax             | Meaning                                    | Rendered by                               |
| ------------------ | ------------------------------------------ | ----------------------------------------- |
| `{name}`           | Placeholder                                | `format(text, values)` or `<Rich values>` |
| `<name>...</name>` | Part of the sentence wrapped in an element | `<Rich tags>`                             |
| `<br/>`            | Line break                                 | `<Rich>`, built in                        |

`format` returns a string and is for attributes and metadata. `Rich` returns React nodes and is for element content. Both throw when a string names a placeholder or tag that has no value, which fails the static export.

### Owners

Every string set has one owner. `analyzeStringSets()` in `src/i18n/translations.mjs` finds it through the static imports of the owner's files.

| Owner      | Its files                                                                                                   | Its string sets are used in Chinese when                                                       |
| ---------- | ----------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------- |
| Chrome     | Every `layout.tsx` and `not-found.tsx`, and the route files of documents and lists (`TEMPLATE_ROUTE_FILES`) | The set is fresh                                                                               |
| Page route | Every other `page.tsx`. `ROUTE_GROUPS` joins routes that share a body or data into one owner                | `page.strings.ts` exists next to the page and every set the route reaches is its own and fresh |

- A component that is rendered by more than one owner has no string set. Its copy arrives as props from each owner, typed with the owner's string set (`typeof strings.hero`). This holds for server and client components. A client component then receives only the copy that was selected for the page, in the page's payload.
- A string set that two owners reach is a conflict. It keeps a page route from being translated, and `i18n:check` fails on it.
- The string sets of a page route enter the build together or not at all. The body of a route is rendered from one language, and a set that goes stale affects its own route only.
- `page.strings.ts` holds at least the metadata title and description. It is added when all copy of the route is in string sets.

### How a build picks the file

- A component always imports `./Name.strings`. The English build uses that module as it is.
- A build of another locale sends every `*.strings.ts` module through `src/i18n/stringsLoader.mjs` (a Turbopack loader rule in `next.config.ts`). For a set in `liveStringSets()`, the loader replaces the module with a re-export of `Name.strings.zh-cn.ts`. Every other set stays English. The existence of a Chinese file alone does not put it into a build.
- A build holds one locale's file of a set. A page's client JavaScript holds the strings it renders and not the other locale's.
- Storybook, node tests and editors use the English file.
- The live sets are computed when the build or the dev server starts. A dev server is restarted after a Chinese string set is added or stamped.

### Keeping a Chinese string set valid

- `satisfies typeof source` makes the type check fail when a Chinese set misses a key or has one the source does not have. `next build` runs that type check.
- A Chinese set is fresh when its first line, `// sourceHash: <hash>`, records the hash of the current English file. `npm run i18n:stamp -- <file>` writes it, and only when the set has the keys, placeholders and tags of its source and no key marked `// untranslated`.
- An English change that only edits text needs nothing else. The Chinese set is stale from then on and is not used.
- An English change that adds, removes or renames a key runs `npm run i18n:sync -- <English file>`. It removes dropped keys from the Chinese file and adds new keys with the English text and the comment `// untranslated`. The file passes the type check again, stays stale, and keeps its translations for the translator. Nobody has to translate to make an English change.

### Extraction coverage

A route with `page.strings.ts` claims that all of its copy is in string sets. `i18n:check` verifies the claim:

- In the files only that route reaches, JSX text with a letter and string literals in `alt`, `title`, `placeholder`, `label`, `aria-label`, `aria-description` and `aria-valuetext` are errors.
- In the Chinese output of a translated route, the body may not contain a text node or one of those attributes with three or more consecutive Latin words and no Chinese character, outside `code`, `pre`, `kbd`, elements with a `lang` attribute, and the names listed in `content-zh-cn/keep-in-english.txt`. This covers copy that comes from data modules.

Rules:

- English is the source. Change the English string first.
- One string set per component file, named after it. There is no shared catalog and no index of string sets.
- A string set file has no imports except the type import in the Chinese file, and no logic. Values are strings or nested objects of strings. Do not use arrays.
- A sentence is one string. Do not build a sentence from several keys or by concatenation. Use a placeholder or a tag.
- Render interpolated element content with `Rich`. It produces the same text nodes as the JSX expression it replaces, so the English HTML does not change.
- Only `*.strings.zh-cn.ts` files use the locale suffix. Behavior that differs by locale branches on `LOCALE`.

## Translated content

Translated Markdown lives in `website/content-zh-cn/`, a sibling of `website/content/` with the same relative paths and file names.

```text
content/docs/fusion/v16/index.md             English
content-zh-cn/docs/fusion/v16/index.md       Chinese
content/docs/fusion/structure.yaml
content-zh-cn/docs/fusion/structure.yaml
```

The tree covers `docs` (with `structure.yaml`), `blog`, `comparison`, `legal`, `licensing` and `videos`. `content-zh-cn/GLOSSARY.md` is the glossary and style guide. The loaders read only the collection directories, so files at the top of `content-zh-cn/` are not content.

How the loaders use it:

- The English tree defines the routes, slugs, order and sidebar structure. The translated tree never adds, removes or renames a route.
- `readFrontmatter()` and `compileDoc()` take the English path and read the live translation when the build's locale has one, and the English file otherwise. Every loader goes through these two. They never test for files themselves: `liveTranslation(file, locale)` in `translations.mjs` decides.
- `readSourceFrontmatter()` always reads the English file. The items of a fallback list use it, and so do the share-card routes (`opengraph-image`), because the vendored share-card font in `src/og/fonts` has no Chinese glyphs. Share cards of Chinese pages carry the English title.
- A translated `structure.yaml` supplies titles only. The loader matches its items to the English items by `path` and keeps the English title where the translation has none.
- Links and images in a translated file are resolved as if the file sat at its English path. Keep every link target and image path identical to the English source.

Heading ids:

- A translated document takes its heading ids from its English source at build time. The id of its n-th heading is the id `extractToc` derives for the n-th heading of the current English file. Ids are never derived from translated text, and no id is stored in the translation.
- A fragment therefore resolves on the Chinese page exactly when it resolves on the English page. The English site has links whose fragment has no target today. They are the same on the Chinese site, and the output check reports them as inherited.

Frontmatter of a translated file:

- `title`, `description` and `metaTitle` are translated. Every other key has the same value as in the English source.
- `sourceHash` records the English source the translation was made from: the first 16 hexadecimal digits of the SHA-256 of the English file, with line endings normalized to LF. In `structure.yaml` it is a top-level key.

### Fresh, stale, malformed, orphaned

| State     | Meaning                                                                               | Build                      | `i18n:check`      |
| --------- | ------------------------------------------------------------------------------------- | -------------------------- | ----------------- |
| Fresh     | `sourceHash` equals the hash of the English file                                      | Used                       | Validated in full |
| Stale     | `sourceHash` differs                                                                  | Not used, route falls back | Listed, exit 0    |
| Malformed | Fails a check that does not need the English file, or a fresh file fails a comparison | Not used                   | Exit 1            |
| Orphaned  | The English file is gone                                                              | Not used                   | Exit 1            |
| Missing   | No translation                                                                        | Route falls back           | Listed, exit 0    |

- Checks that do not need the English file run on every translation: parseable frontmatter, a well-formed `sourceHash`, a path inside a collection, only known frontmatter keys.
- Comparisons with the English file (frontmatter values, link and image targets, heading outline, `structure.yaml` paths, placeholders and tags) run only on a fresh translation, and `i18n:stamp` runs them before it stamps. A stale translation was validated against the source it was stamped for, and it is not compared with a newer one.
- An English edit of text, links, headings or frontmatter therefore never fails the check. It makes the translation stale.

## Translation status

### Route inventory

`website/src/i18n/routes.ts` holds one record per concrete route and is the one place that answers whether a route is translated. It builds on `translations.mjs` and on the listing helpers the pages use.

| Field           | Meaning                                                                             |
| --------------- | ----------------------------------------------------------------------------------- |
| `path`          | The route, without base path.                                                       |
| `kind`          | `document`, `list` or `page`.                                                       |
| `translated`    | Whether the body is rendered in Chinese.                                            |
| `canonicalPath` | The route the page consolidates to. Equal to `path` unless the page says otherwise. |
| `index`         | Whether the page may be indexed.                                                    |

`app/sitemap.ts`, the page metadata, the fallback notice and the RSS feed read the inventory. Each build also exports it as `i18n-routes.json`, with the resolved canonical URL, `hreflang` links and sitemap and sidecar membership of every route. The build script moves that file out of the served directory to `out-routes/<locale>.json`. The validators and generators read it there.

### Chrome, body and references

| Part       | What it is                                                                                                                      | Language                                                      |
| ---------- | ------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------- |
| Chrome     | Header, footer, 404, language switcher, notice, the template around a document or a list (docs sidebar, toolbar, page meta)     | The site's locale where the set is fresh                      |
| Body       | What the route exists to show: the document, the items of a list, the copy of a page                                            | One language per route: Chinese when translated, else English |
| References | Titles and summaries of other documents shown outside a body: sidebar entries, breadcrumbs, similar and adjacent posts, teasers | The referenced document's own, with `lang="en"` when English  |

### Route kinds

| Kind     | Routes                                                                              | Translated when                                            |
| -------- | ----------------------------------------------------------------------------------- | ---------------------------------------------------------- |
| Document | Docs pages, blog posts, comparison articles, videos, legal and licensing pages      | Its translation is fresh                                   |
| List     | `/blog`, `/blog/<n>`, `/blog/tags/...`, `/comparison`, `/comparison/<n>`, `/videos` | Every document listed on that page has a fresh translation |
| Page     | Every other `page.tsx`                                                              | The rule for page routes under Owners holds                |

- Status is per concrete path for documents and lists, and per route group for pages.
- The body of a translated route is rendered from Chinese sources only, and the body of a fallback route from English sources only. A fallback list renders every item from English, also the items that have a translation.
- `i18n:check` lists, for every page route that is not translated, what holds it back.

## Fallback pages

Every English route exists in the Chinese site. A route that is not translated:

- renders its body from English sources inside the Chinese chrome. The body element carries `lang="en"`: the article of a document, the list of a list page, the `<main>` of a page,
- shows a notice in Chinese that the page is not translated yet, marked with `data-translation-notice`, present in the static HTML. The root layout renders it between the header and the page, from the inventory,
- has its canonical URL on the English site,
- has no `hreflang` links, and the English page does not advertise it,
- is not in the Chinese sitemap and has no Markdown sidecar.

## SEO

Canonical, `hreflang` and robots come from the route record, not from what a page happens to pass. A page that is not indexed (the benchmark variants, the tag lists, the support thank-you page, the 404 pages) has `index` false in its record, and a page that consolidates to another one (the benchmark variants) has that route as `canonicalPath`.

Canonical URL of a Chinese page, from the status of the rendered route and of its canonical target:

| Rendered route | Canonical target | Canonical URL                     |
| -------------- | ---------------- | --------------------------------- |
| Fallback       | Any              | English URL of the target         |
| Translated     | Translated       | Chinese URL of the target         |
| Translated     | Fallback         | Chinese URL of the rendered route |

An English body never consolidates to a Chinese URL, and a Chinese body never to an English one.

`hreflang` (`en`, `zh-CN`, `x-default` on the English URL) is emitted only for a route with `index` true and `canonicalPath` equal to `path` that is translated, while the other locale is published. Both locales emit the same three absolute URLs. The `robots` meta of a page is the same in both locales.

| Signal               | English page                                 | Translated Chinese page    | Fallback Chinese page        |
| -------------------- | -------------------------------------------- | -------------------------- | ---------------------------- |
| `<html lang>`        | `en`                                         | `zh-CN`                    | `zh-CN`, body in `lang="en"` |
| `og:locale`          | `en_US` when translated, unchanged otherwise | `zh_CN`, alternate `en_US` | `en_US`                      |
| JSON-LD `inLanguage` | `en`                                         | `zh-CN`                    | `en`                         |
| Sitemap              | `/sitemap.xml`                               | The Chinese sitemap        | Not listed                   |
| Markdown sidecar     | As today                                     | When eligible              | No                           |

- `robots.txt` exists once per origin and lists the sitemap URLs from `sitemapUrl()`: `/sitemap.xml` and, with a prefixed Chinese site, `/sitemap-zh-cn.xml`.
- The Chinese blog feed is `/zh-cn/blog/rss.xml`. It lists translated posts only and declares `zh-CN`. Next replaces `alternates` as a whole when a page sets it, so the feed link is composed with canonical and `hreflang` in the page metadata helper. The Chinese blog list and translated posts carry it while the feed has an item. English feed discovery stays as it is.
- `llms.txt` and `llms-full.txt` are English catalogs and exist only in the English output.
- Sidecar eligibility is decided on the path without base path. The English rules do not change (indexable pages except paginated lists). A Chinese route gets a sidecar when it is translated and the English rules make its path eligible.
- The scripts map a URL to its files through one helper (`scripts/i18n/output-paths.mjs`), which knows that the root of a prefixed site is `index.html` and `index.md` inside its directory.
- The docs action that copies a page as Markdown reads the sidecar of the page on a translated page. On a fallback page it reads the English sidecar when the English site has the same origin, and copies the English Markdown source embedded in the page otherwise. It never fetches from another origin.
- The IndexNow manifest of an origin lists the URLs of all sitemaps of that origin, and `indexnow:submit-all` reads the same sitemaps. Submission for a standalone Chinese origin is not wired: its output carries the manifest and the key file only.
- A site with no translated route has an empty sitemap, no sidecars and an empty manifest. The generators accept that.

### Validation

The validators take the route inventories of an origin as their input, not its sitemaps.

- They crawl every route of the inventory. A fallback page is a navigation node: links and breadcrumbs may lead through it.
- For every route they compare the rendered canonical, `hreflang` links, `robots`, sitemap membership and sidecar with the record. A missing `hreflang` cluster fails like a wrong one, and every `hreflang` target must link back.
- With a standalone Chinese site the check runs on the two output directories of one build.

## Typography

- Chinese rules are scoped with `:lang(zh-CN)` in `app/globals.css`. Rules without that scope are English and do not change.
- Chinese text uses a system font stack for Simplified Chinese. No font is requested from a third party at runtime. Josefin Sans stays self-hosted by `next/font` for Latin text.
- An English body or reference on a Chinese page is inside `lang="en"` and keeps the English type scale.

## Third parties and search on the Chinese site

The Chinese site does not wait for a host that is blocked or unreliable in mainland China, and no layout depends on its response.

- Cookiebot and Google Tag Manager are not loaded, and their preconnect hints are not rendered.
- A YouTube video renders a poster served by this site and a link to the video. The player is not loaded.
- The GitHub star count is not fetched in the browser.
- The Nitro download section renders its build-time state and does not fetch the release manifest in the browser.
- Search uses a separate Algolia index, named by `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`. The search control is rendered on the Chinese site only when that variable is set. The index holds translated pages only (the Chinese sitemap). English search keeps its index and its code path.
- A search result is followed only when its URL is inside the Chinese site: on the site's origin and under its base path. The component removes `SITE.basePath` before it hands the path to the router and drops every other hit.

## Build

One sequence builds everything, run from `website/`:

```bash
npm ci
npx playwright install chromium
npm run optimize-images
npm run generate-git-metadata
npm run generate-agent-skills
NEXT_PUBLIC_SITE_URL=https://chillicream.com NEXT_PUBLIC_PUBLISH_ZH_CN=true npm run build
```

`npm run build` runs these steps in order:

| Step                         | Result                                                                          |
| ---------------------------- | ------------------------------------------------------------------------------- |
| `validate:benchmarks`        | Unchanged.                                                                      |
| `build:en`                   | English site in `out/`. Recreates `out/`.                                       |
| `generate:llms`              | English catalogs and sidecars.                                                  |
| `validate:llms`              | Unchanged.                                                                      |
| `build:zh-cn`                | Chinese site in the output directory of its origin. Skipped when not published. |
| `generate:indexnow-manifest` | Manifest of the English origin.                                                 |

- The English build always runs first, because it recreates `out/`. `build:zh-cn` fails for a prefixed site when `out/index.html` is missing.
- Both builds use `.next/` for build artifacts and cannot run at the same time.
- With `NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn` the same command writes two outputs: `out/` for the English origin and `out-zh-cn/` for the Chinese origin, each a complete site. `NEXT_PUBLIC_SITE_URL` stays the English origin, so alternate links point at it.
- Each output directory is finalized on its own: sidecars, IndexNow manifest and the checks run once per origin, against that directory and its route inventories. Slice 4 gives the generators the output directory as a parameter.

### Comparing the English output

`node scripts/i18n/compare-english-output.mjs <baseline out> [<out>] [--additions]` compares the English pages of `out/` with an earlier build.

- Without `--additions`, for a build that does not publish Chinese: a page is identical after masking the build id and hashed asset names, or it has the same rendered markup and the same React payload rows in another order. Next.js emits head tags and payload rows in the order they resolve, so two builds of one source differ in that order on some pages.
- With `--additions`, for a build that publishes Chinese: the markup listed in `ALLOWED_ADDITIONS` is removed before the markup is compared, and the payload is not compared.
- A page that differs only in the token spans of highlighted code with the same text is listed as a warning. Shiki loads embedded grammars on demand, and the result depends on the order in which a build worker renders pages.

### Development

```bash
npm run dev          # English, http://localhost:3002
npm run dev:zh-cn    # Chinese, http://localhost:3003
```

The Chinese dev server serves a standalone site at the root of its port, so `public/` files resolve. It keeps its state in `.next-zh-cn/`, so both servers can run at once.

### Tests and CI

`npm run test:i18n` runs the node tests in `tests/i18n/`. CI runs them in the website job.

The `website-tests` job is a matrix with two legs, so the required status check covers both. One leg builds with the switch off, which is what production publishes until the switch is turned on. The other builds with the switch on, runs the output checks and, against the nginx container, the navigation, smoke and SEO checks for both locales. It then builds once more with the switch off in the same workspace and verifies that no Chinese output and no reference to it remains.

## nginx and Docker

The image serves one output directory, which is one origin. For a prefixed locale the configuration repeats, under `/zh-cn/`, what it does at the root:

- immutable caching for `/zh-cn/_next/static/`,
- the page locations with revalidation, `Vary: Accept` and Markdown negotiation,
- the prerendered 404 pages: `/zh-cn/docs/<product>/404.html`, `/zh-cn/docs/404.html`, `/zh-cn/blog/404.html`, `/zh-cn/comparison/404.html` and `/zh-cn/404.html` for every other path under `/zh-cn/`,
- the root page `/zh-cn`, served from `/zh-cn/index.html` without a redirect, with `/zh-cn/index.md` as its sidecar.

The canonical `Link` header of a negotiated Markdown response names the page the sidecar belongs to, with the origin taken from configuration and not written into the location blocks. A fallback page has no sidecar, so nginx sends no such header for it. The discovery headers of a root page (`llms.txt`, `index.md`) are sent only for files that exist in the served directory.

Redirects in `redirects.conf` apply to English paths. A redirect that must also hold in Chinese is added for the `/zh-cn/` path.
