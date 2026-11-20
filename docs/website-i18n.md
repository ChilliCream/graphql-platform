# Website internationalization

<!-- spell-checker:ignore hreflang indexnow Josefin llms opengraph prerendered sidecar sidecars Turbopack -->

The website in `website/` is built once per locale. English is the source locale and stays at the root of the site. Simplified Chinese is the second locale. This document is the contract for both: how a build selects its locale, where strings and translated content live, how a route counts as translated, and how the build, nginx and SEO pieces fit.

## Status

The foundation is in the repository. The remaining parts are specified here, and the State column names the slice that delivers each of them. A slice that lands sets its rows to Built and corrects the sections it implements where the result differs.

| Part                                                                         | State   |
| ---------------------------------------------------------------------------- | ------- |
| Locale selection, site URLs, base path, per-locale build, `out/` layout      | Built   |
| The switch that publishes Chinese                                            | Built   |
| String sets, `format`, `Rich`, completeness check by the type checker        | Built   |
| String sets of the 404 body and the docs page actions                        | Built   |
| Dev server per locale                                                        | Built   |
| Translated content tree, loaders, `sourceHash`, `i18n:check`, glossary       | Slice 1 |
| String sets of the remaining chrome, language switcher                       | Slice 2 |
| Translation status, fallback notice, canonical of fallback pages             | Slice 3 |
| `hreflang`, Open Graph locale, `inLanguage`, sitemaps, robots, RSS, sidecars | Slice 4 |
| Chinese typography, third parties on the Chinese site, search language       | Slice 5 |
| nginx, Dockerfile, workflows, link check of the Chinese output               | Slice 6 |

## Locales

| Locale id | URL segment | Language tag | `og:locale` | Site in production              |
| --------- | ----------- | ------------ | ----------- | ------------------------------- |
| `en`      | none        | `en`         | `en_US`     | `https://chillicream.com`       |
| `zh-cn`   | `zh-cn`     | `zh-CN`      | `zh_CN`     | `https://chillicream.com/zh-cn` |

- The locale id is lower case and is what file names, directories, URLs, environment variables and code use.
- The language tag is what `lang`, `hreflang` and `inLanguage` use. Read it from `LOCALES[locale].languageTag`, never write `zh-CN` by hand in components.
- `LOCALES` in `website/src/i18n/config.mjs` is the registry. A third locale is a new entry there, a new string and content suffix, and a new build step.

## How a build selects its locale

The locale is a constant of the build. One `next build` renders one locale. The route tree in `app/` exists once and is built again for each locale. Nothing passes a locale through props, params or context, and no route file is duplicated per locale.

`website/src/i18n/config.mjs` is the only module that reads the configuration. It is plain ESM without imports, and `next.config.ts`, the app and the node scripts all load it.

| Variable                     | Meaning                                                                                                   | Default                        |
| ---------------------------- | --------------------------------------------------------------------------------------------------------- | ------------------------------ |
| `NEXT_PUBLIC_SITE_LOCALE`    | Locale this build renders.                                                                                | `en`                           |
| `NEXT_PUBLIC_SITE_URL`       | Origin of the English site.                                                                               | `https://chillicream.com`      |
| `NEXT_PUBLIC_SITE_URL_ZH_CN` | Base URL of the Chinese site. A URL with a path gives a prefixed site, an origin gives a standalone site. | `<NEXT_PUBLIC_SITE_URL>/zh-cn` |
| `NEXT_PUBLIC_PUBLISH_ZH_CN`  | `true` publishes the Chinese locale. This is the only switch for that.                                    | not published                  |

`resolveSite()` turns these into a `Site`: `locale`, `urls` (base URL per locale, `null` for a locale that is not published), `url` (base URL of this build), `origin` and `basePath`. The base path is the path of the build's own URL. Nothing else configures the Next.js `basePath`.

App code reads the result through two modules:

- `@/src/i18n/locale`: `SITE`, `LOCALE`, `LANGUAGE_TAG`.
- `@/src/helpers/siteUrl`: `SITE_URL` (base URL of this build's site), `SITE_ORIGIN`, `toAbsoluteUrl()`.

Rules:

- Scripts and the npm scripts set `NEXT_PUBLIC_SITE_LOCALE` through `scripts/i18n/locale.mjs`. Do not export it in a shell and run `next build` by hand.
- There is no middleware, no server runtime and no redirect by geography or `Accept-Language`. A visitor changes language through the language switcher.

### The switch

While `NEXT_PUBLIC_PUBLISH_ZH_CN` is not `true`:

- `npm run build` skips the Chinese build, so `out/` holds no Chinese page.
- `SITE.urls["zh-cn"]` is `null`. Everything that advertises Chinese (the language switcher, `hreflang`, the second sitemap line in `robots.txt`) is rendered only when that URL is not `null`, so the English output is the same as before this work.
- Building `zh-cn` directly fails with a message that names the switch.

`npm run dev:zh-cn` turns the switch on for its own process.

## Site layouts

A locale's site is either prefixed or standalone. The code is the same, the layout follows from the site's URL.

| Layout     | Example                         | `basePath` | Export directory | `public/` files                |
| ---------- | ------------------------------- | ---------- | ---------------- | ------------------------------ |
| Root       | `https://chillicream.com`       | none       | `out/`           | In `out/`                      |
| Prefixed   | `https://chillicream.com/zh-cn` | `/zh-cn`   | `out/zh-cn/`     | Shared, served from the origin |
| Standalone | `https://chillicream.cn`        | none       | `out/`           | In `out/`                      |

A prefixed site does not carry its own copy of `public/`. After the build, `scripts/i18n/locale.mjs` removes every top-level entry of `public/` and `robots.txt` from `out/zh-cn/`. Images, optimized images, schemas and agent skills are served once, from the root of the origin.

What gets the prefix in a prefixed build:

| Reference                                                 | Prefixed     | Rule                                                                                     |
| --------------------------------------------------------- | ------------ | ---------------------------------------------------------------------------------------- |
| `next/link`, `useRouter()`, the design-system `Link`      | Yes, by Next | Use these for every link to a page. `usePathname()` returns the path without the prefix. |
| `/_next/static/...` scripts, styles and fonts             | Yes, by Next | Each locale has its own `_next/` directory.                                              |
| Metadata URLs given as paths (canonical, icons, manifest) | Yes, by Next | `metadataBase` is `SITE_URL`, and Next joins its path with the given path.               |
| File-convention routes (`opengraph-image`, `sitemap.xml`) | Yes          | Exported per locale.                                                                     |
| Files of `public/` (`/images/...`, `/_optimized/...`)     | No           | Write the path as it is in `src`, `srcSet` and plain `<a href>`.                         |
| A raw `<a href="/pricing">`                               | No           | Not allowed for pages. It leaves the Chinese site.                                       |
| `fetch("/docs/x.md")` in client code                      | No           | Build the URL from `SITE.basePath`.                                                      |

Rules:

- Absolute URLs come from `toAbsoluteUrl(path)`. It resolves a page path against `SITE_URL` and a `public/` path against `SITE_ORIGIN`. Do not concatenate `SITE_URL` with a `public/` path.
- Do not pass a `public/` path to `next/link` or to a metadata field as a relative path. Next would add the prefix.
- A new top-level directory in `public/` is added to `SHARED_PUBLIC_DIRECTORIES` in `config.mjs`. The Chinese build and `npm run test:i18n` fail until it is.
- The root page of a prefixed site is `https://chillicream.com/zh-cn`, without a trailing slash. `toAbsoluteUrl("/")` returns that form.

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

How it works:

- A component imports `./Name.strings` without an extension. The English build resolves `Name.strings.ts`. The Chinese build sets Turbopack `resolveExtensions` so that `.zh-cn.ts` is tried first, and resolves `Name.strings.zh-cn.ts` when it exists and the English file otherwise.
- The other locale's file is never part of a build's module graph. A page's client JavaScript holds the strings of its own locale only.
- `satisfies typeof source` makes the type check fail when a Chinese set misses a key or has one the source does not have. `next build` runs that type check.
- Storybook, node tests and editors resolve the English file.

Syntax of a string:

| Syntax             | Meaning                                    | Rendered by                               |
| ------------------ | ------------------------------------------ | ----------------------------------------- |
| `{name}`           | Placeholder                                | `format(text, values)` or `<Rich values>` |
| `<name>...</name>` | Part of the sentence wrapped in an element | `<Rich tags>`                             |
| `<br/>`            | Line break                                 | `<Rich>`, built in                        |

`format` returns a string and is for attributes and metadata. `Rich` returns React nodes and is for element content. Both throw when a string names a placeholder or tag that has no value, which fails the static export.

Rules:

- English is the source. Change the English string first, then the Chinese one.
- One string set per component file, named after it. A page's own set is `page.strings.ts` next to `page.tsx` and holds at least the metadata title and description.
- There is no shared catalog and no index of string sets. Adding a string set touches only the component's own files.
- A string set file has no imports except the type import in the Chinese file, and no logic. Values are strings or nested objects of strings. Do not use arrays.
- A sentence is one string. Do not build a sentence from several keys or by concatenation. Use a placeholder or a tag.
- Render interpolated element content with `Rich`. It produces the same text nodes as the JSX expression it replaces, so the English HTML does not change.
- Only `*.strings.zh-cn.ts` files use the locale suffix. Behavior that differs by locale branches on `LOCALE`.
- The translation carries the same placeholders and tags as the source. `npm run i18n:check` verifies that.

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
- `readFrontmatter()` and `compileDoc()` read the translated file when the build's locale has one and the English file otherwise. Every loader goes through these two.
- `readSourceFrontmatter()` always reads the English file. The share-card routes (`opengraph-image`) use it, because the vendored share-card font in `src/og/fonts` has no Chinese glyphs. Share cards of Chinese pages carry the English title.
- A translated `structure.yaml` supplies titles only. The loader matches its items to the English items by `path` and keeps the English title where the translation has none.
- Links and images in a translated file are resolved as if the file sat at its English path. Keep every link target and image path identical to the English source. Links then stay inside the Chinese site, and images are the files the English page uses.

Frontmatter of a translated file:

- `title`, `description` and `metaTitle` are translated. Every other key has the same value as in the English source.
- `sourceHash` records the English source the translation was made from: the first 16 hexadecimal digits of the SHA-256 of the English file, with line endings normalized to LF. In `structure.yaml` it is a top-level key.

```bash
npm run i18n:stamp -- content-zh-cn/docs/fusion/v16/index.md   # write sourceHash
npm run i18n:check                                             # verify everything
```

`i18n:check` reports a translation as missing (no translated file), stale (`sourceHash` differs from the English file), or orphaned (the English file is gone). Stale and orphaned translations fail the check, missing ones are listed. It also verifies frontmatter keys, link targets, and the placeholders and tags of string sets.

## Translation status

`website/src/i18n/translationStatus.mjs` decides whether a route is translated. It is the only place that does. It is plain ESM, and the app and the node scripts both load it.

`isRouteTranslated(routePath)` returns `true` when:

- the route is rendered from Markdown and the translated file exists in `content-zh-cn/`, or
- the route is rendered by a `page.tsx` without a Markdown source and `page.strings.zh-cn.ts` exists next to that `page.tsx`.

A route that maps to a Markdown file uses the first rule, also when a `page.tsx` wraps it (legal and licensing). A dynamic TSX route (blog listing pages, tag pages, author pages) uses the marker next to its `page.tsx` for all of its paths.

`i18n:check` fails when a route is marked translated by `page.strings.zh-cn.ts` while a string set that its page imports, directly or through its components, has no Chinese file.

The status drives the fallback notice, the canonical URL, `hreflang`, `og:locale`, `inLanguage`, the Chinese sitemap, the Chinese RSS feed and the Markdown sidecars. No other code checks for translated files.

## Fallback pages

Every English route exists in the Chinese site. A route that is not translated:

- renders the English body inside the Chinese chrome, in an element with `lang="en"`,
- shows a notice in Chinese that the page is not translated yet, marked with `data-translation-notice`, present in the static HTML. The root layout renders it between the header and the page, from the translation status of the current path,
- has its canonical URL on the English page,
- has no `hreflang` links, and the English page does not advertise it,
- is not in the Chinese sitemap and has no Markdown sidecar.

## SEO

| Signal               | English page                                 | Translated Chinese page    | Fallback Chinese page        |
| -------------------- | -------------------------------------------- | -------------------------- | ---------------------------- |
| `<html lang>`        | `en`                                         | `zh-CN`                    | `zh-CN`, body in `lang="en"` |
| Canonical            | Itself                                       | Itself                     | The English page             |
| `hreflang`           | `en`, `zh-CN`, `x-default` when translated   | `en`, `zh-CN`, `x-default` | None                         |
| `og:locale`          | `en_US` when translated, unchanged otherwise | `zh_CN`, alternate `en_US` | `en_US`                      |
| JSON-LD `inLanguage` | `en`                                         | `zh-CN`                    | `en`                         |
| Sitemap              | `/sitemap.xml`                               | `/zh-cn/sitemap.xml`       | Not listed                   |
| Markdown sidecar     | Yes                                          | Yes                        | No                           |

- `x-default` points at the English page.
- `robots.txt` exists once per origin. With a prefixed Chinese site, the English `robots.txt` lists both sitemaps. A standalone Chinese site has its own.
- The Chinese blog feed is `/zh-cn/blog/rss.xml`. It lists translated posts only and declares `zh-CN`. Chinese pages advertise it only while it has at least one post.
- `llms.txt` and `llms-full.txt` are English catalogs and list English pages only.
- Markdown sidecars follow the sitemap in both locales. The docs action that copies a page as Markdown reads the sidecar of the page whose body is shown, so a fallback page reads the English sidecar.
- The IndexNow manifest lists the URLs of both sitemaps of an origin.

## Typography

- Chinese rules are scoped with `:lang(zh-CN)` in `app/globals.css`. Rules without that scope are English and do not change.
- Chinese text uses a system font stack for Simplified Chinese. No font is requested from a third party at runtime. Josefin Sans stays self-hosted by `next/font` for Latin text.
- The English body of a fallback page is inside `lang="en"` and keeps the English type scale.

## Third parties on the Chinese site

The Chinese site does not wait for a host that is blocked or unreliable in mainland China, and no layout depends on its response.

- Cookiebot and Google Tag Manager are not loaded, and their preconnect hints are not rendered.
- A YouTube video renders a poster served by this site and a link to the video. The player is not loaded.
- The GitHub star count is not fetched in the browser.
- DocSearch loads on demand and filters results by the page's language tag.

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

| Step                         | Result                                                                             |
| ---------------------------- | ---------------------------------------------------------------------------------- |
| `validate:benchmarks`        | Unchanged.                                                                         |
| `build:en`                   | English site in `out/`. Recreates `out/`.                                          |
| `generate:llms`              | English catalogs and sidecars.                                                     |
| `validate:llms`              | Unchanged.                                                                         |
| `build:zh-cn`                | Chinese site in `out/zh-cn/`, without `public/` files. Skipped when not published. |
| `generate:indexnow-manifest` | Manifest of the published sitemaps.                                                |

- The English build always runs first, because it recreates `out/`. `build:zh-cn` fails when `out/index.html` is missing.
- Both builds use `.next/` for build artifacts and cannot run at the same time.
- `node scripts/i18n/compare-english-output.mjs <baseline out>` compares the English pages of `out/` with an earlier build and fails when a page differs by more than the build id, hashed asset names and the markup listed in its `ALLOWED_ADDITIONS`.

A standalone Chinese site for another origin:

```bash
NEXT_PUBLIC_SITE_URL=https://chillicream.com \
NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn \
NEXT_PUBLIC_PUBLISH_ZH_CN=true \
npm run build:zh-cn
```

This writes the Chinese site to the root of `out/`, with its own `public/` files, `robots.txt` and sitemap. `NEXT_PUBLIC_SITE_URL` stays the English origin, so alternate links point at it.

### Development

```bash
npm run dev          # English, http://localhost:3002
npm run dev:zh-cn    # Chinese, http://localhost:3003
```

The Chinese dev server serves a standalone site at the root of its port, so `public/` files resolve. It keeps its state in `.next-zh-cn/`, so both servers can run at once.

### Tests

`npm run test:i18n` runs the node tests in `tests/i18n/`. CI runs them in the website job.

## nginx and Docker

The image serves `out/` as it is. For a prefixed locale the configuration repeats, under `/zh-cn/`, what it does at the root:

- immutable caching for `/zh-cn/_next/static/`,
- the page locations with revalidation, `Vary: Accept` and Markdown negotiation,
- the prerendered 404 pages: `/zh-cn/docs/<product>/404.html`, `/zh-cn/docs/404.html`, `/zh-cn/blog/404.html`, `/zh-cn/comparison/404.html` and `/zh-cn/404.html` for every other path under `/zh-cn/`,
- the root page `/zh-cn`, served from `/zh-cn/index.html` without a redirect.

The canonical `Link` header of a negotiated Markdown response names the page the sidecar belongs to, with the origin taken from configuration and not written into the location blocks. A fallback page has no sidecar, so nginx sends no such header for it.

Redirects in `redirects.conf` apply to English paths. A redirect that must also hold in Chinese is added for the `/zh-cn/` path.
