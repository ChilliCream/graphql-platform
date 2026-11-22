# Website internationalization

<!-- spell-checker:ignore docsearch googletagmanager Hiragino hreflang indexnow Josefin llms noindex Noto opengraph prerendered sidecar sidecars stargazers Turbopack ytimg -->

The website in `website/` is built once per locale. English is the source locale and stays at the root of the site. Simplified Chinese is the second locale. This document is the contract for maintainers, for the engineers who implement the remaining slices, and for translators.

## Status

| Part                                                                                                                                                             | State   |
| ---------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------- |
| Locale selection, site URLs, base path, one output directory per origin, the switch                                                                              | Built   |
| String sets: picking the translation, `format`, `Rich`, `richTextProblem`, `textLanguage`, required chrome sets                                                  | Built   |
| `i18n:start`, `i18n:finish` and `i18n:pin`: source snapshots, pinned heading ids and aliases                                                                     | Built   |
| String sets of the chrome: header and navigation, footer, 404 documents, docs chrome, components that Markdown renders, site title and description, web manifest | Built   |
| String sets of the author biographies, the blog index and the support thank-you page                                                                             | Built   |
| `i18n:sync`, language switcher, `check-hydration`                                                                                                                | Built   |
| Translated Markdown: body, frontmatter, links (with redirects of moved targets), images and heading ids of a document                                            | Built   |
| `isTranslated`, canonical URL in `pageMetadata` and on docs pages                                                                                                | Built   |
| Link resolution (`resolveLink`), dev server per locale, English output comparison                                                                                | Built   |
| Glossary and style guide (draft)                                                                                                                                 | Built   |
| `structure.yaml` titles, title languages in sidebars and tables of contents, English share cards, `i18n:check` in the build and in CI                            | Built   |
| `RouteBody`, notice, indexable route inventory, `routeAlternates`, Chinese sitemap, `i18n:check-output`                                                          | Built   |
| nginx, Dockerfile, workflows, `check-nginx`                                                                                                                      | Built   |
| `hreflang`, `og:locale`, `inLanguage`, robots, RSS                                                                                                               | Built   |
| Chinese typography, third parties, search, `i18n:check-reachability`                                                                                             | Built   |
| README, this document as built                                                                                                                                   | Slice 7 |

A slice that lands sets its rows to Built and corrects the sections it implements where the result differs.

## Locales

| Locale id | URL segment | Language tag | `og:locale` | Site in production              |
| --------- | ----------- | ------------ | ----------- | ------------------------------- |
| `en`      | none        | `en`         | `en_US`     | `https://chillicream.com`       |
| `zh-cn`   | `zh-cn`     | `zh-CN`      | `zh_CN`     | `https://chillicream.com/zh-cn` |

- The locale id is lower case and is what file names, directories, URLs, environment variables and code use.
- The language tag is what `lang`, `hreflang` and `inLanguage` use. Read it from `LANGUAGE_TAG` or `LOCALES[locale].languageTag`, never write `zh-CN` by hand.
- `LOCALES` in `website/src/i18n/config.mjs` is the registry.

## How a build selects its locale

The locale is a constant of the build. One `next build` renders one locale. The route tree in `app/` exists once and is built again for each locale. Nothing passes a locale through props, params or context, and no route file is duplicated per locale.

| Variable                          | Meaning                                                                | Default                        |
| --------------------------------- | ---------------------------------------------------------------------- | ------------------------------ |
| `NEXT_PUBLIC_SITE_LOCALE`         | Locale this build renders. Set by the build script, not by hand.       | `en`                           |
| `NEXT_PUBLIC_SITE_URL`            | Origin of the English site.                                            | `https://chillicream.com`      |
| `NEXT_PUBLIC_SITE_URL_ZH_CN`      | Base URL of the Chinese site.                                          | `<NEXT_PUBLIC_SITE_URL>/zh-cn` |
| `NEXT_PUBLIC_PUBLISH_ZH_CN`       | `true` publishes the Chinese locale. This is the only switch for that. | not published                  |
| `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN` | Algolia index of the Chinese site. It is no part of the site's URLs.   | the Chinese site has no search |

- The variables come from the shell or from the `.env` files Next.js reads. A variable of the shell wins. `scripts/i18n/locale.mjs` loads the `.env` files before it resolves the site, and every other script that resolves the site calls `loadEnvironment()` from `scripts/i18n/outputs.mjs` first.
- `resolveSite()` in `src/i18n/config.mjs` turns the variables into a `Site`: `locale`, `urls` (base URL per locale, `null` for a locale that is not published), `url`, `origin`, `basePath` and `outputDirectory`. `config.mjs` has no imports, so `next.config.ts`, client code and node scripts can load it.
- App code reads `SITE`, `LOCALE` and `LANGUAGE_TAG` from `@/src/i18n/locale`, and `SITE_URL`, `SITE_ORIGIN` and `toAbsoluteUrl()` from `@/src/helpers/siteUrl`.
- Builds and dev servers start through `scripts/i18n/locale.mjs` (`npm run build`, `build:en`, `build:zh-cn`, `dev:zh-cn`). Do not run `next build` for another locale by hand.
- There is no middleware, no server runtime and no redirect by geography or `Accept-Language`. A visitor changes language through the language switcher.

### The switch

While `NEXT_PUBLIC_PUBLISH_ZH_CN` is not `true`:

- `npm run build` skips the Chinese build and removes Chinese output of an earlier build.
- `SITE.urls["zh-cn"]` is `null`. Everything that advertises Chinese (language switcher, `hreflang`, `og:locale`, the second sitemap line in `robots.txt`) is rendered only when that URL is not `null`, so the English output is the same as before this work.

`npm run dev:zh-cn` turns the switch on for its own process.

## Site layouts

The Chinese site URL is either `/zh-cn` of the English origin or an origin of its own without a path. `resolveSite()` rejects every other URL.

| Layout     | Example                         | `basePath` | Output directory | `public/` files                | Sitemap              |
| ---------- | ------------------------------- | ---------- | ---------------- | ------------------------------ | -------------------- |
| Root       | `https://chillicream.com`       | none       | `out/`           | In `out/`                      | `/sitemap.xml`       |
| Prefixed   | `https://chillicream.com/zh-cn` | `/zh-cn`   | `out/zh-cn/`     | Shared, served from the origin | `/sitemap-zh-cn.xml` |
| Standalone | `https://chillicream.cn`        | none       | `out-zh-cn/`     | In `out-zh-cn/`                | `/sitemap.xml`       |

- Every origin has one output directory, and one directory holds one origin.
- After the build of a prefixed site, `finishPrefixedSite()` removes every top-level entry of `public/` and `robots.txt` from `out/zh-cn/` and moves its sitemap to `out/sitemap-zh-cn.xml`. `sitemapUrl()` returns the public URL.
- `removeObsoleteOutput()` deletes the output of a layout that is no longer configured.
- A new top-level directory in `public/` is added to `SHARED_PUBLIC_DIRECTORIES` in `config.mjs`. The Chinese build and `npm run test:i18n` fail until it is.

What gets the prefix in a prefixed build:

| Reference                                             | Prefixed     | Rule                                                             |
| ----------------------------------------------------- | ------------ | ---------------------------------------------------------------- |
| `next/link`, `useRouter()`                            | Yes, by Next | Use these for every link to a page.                              |
| `/_next/static/...` scripts, styles and fonts         | Yes, by Next | Each locale has its own `_next/` directory.                      |
| File-convention routes (`opengraph-image`, `icon`)    | Yes          | Exported per locale.                                             |
| Files of `public/` (`/images/...`, `/_optimized/...`) | No           | Write the path as it is in `src`, `srcSet` and plain `<a href>`. |
| A raw `<a href="/pricing">`                           | No           | Not allowed for pages. `i18n:check-output` fails for it.         |
| `fetch("/docs/x.md")` in client code                  | No           | Not allowed in a build of another locale.                        |

### Links and absolute URLs

Content and data are written for the English site. `resolveLink(href, SITE)` classifies a link target for a site in another locale: a root-relative path or a URL on the English origin is a `page` (rendered with `next/link`, inside the site), a path into `public/` is a `file` (plain `<a>` at the origin root), anything else is `external`.

- The design-system `Link` applies it in every build of a locale other than English. Markdown links render through `Link`. A raw `<a>` written in MDX does not, so content links use Markdown syntax.
- A component that renders a link from data uses the design-system `Link`, `next/link` or `resolveLink`.
- Canonical, `og:url`, `hreflang`, sitemap and structured-data URLs are absolute and come from `toAbsoluteUrl(path)`. It resolves a page path against `SITE_URL` and a `public/` path against `SITE_ORIGIN`. `toAbsoluteUrl(path, SITE.urls.en)` addresses the English page.
- The root page of a prefixed site is `https://chillicream.com/zh-cn`, without a trailing slash.

## Translations

A translation is used when its file exists. Nothing registers it and no file lists translations.

| Source                               | Translation                                |
| ------------------------------------ | ------------------------------------------ |
| `src/components/Footer.strings.ts`   | `src/components/Footer.strings.zh-cn.ts`   |
| `content/docs/fusion/v16/index.md`   | `content-zh-cn/docs/fusion/v16/index.md`   |
| `content/docs/fusion/structure.yaml` | `content-zh-cn/docs/fusion/structure.yaml` |

- English is the source. Change the English text first.
- A translation records the hash of the English source it was made from (`sourceHash`: the first 16 hexadecimal digits of the SHA-256, line endings normalized to LF). The hash is for reporting. It decides nothing in a build.
- A Chinese page may show English parts while translation is incomplete: an untranslated component inside a translated page, English posts next to Chinese ones in a list.
- One agent works on one file at a time. No translation task edits a file shared with another task.

| State     | Meaning                                          | Build            | `i18n:check`   |
| --------- | ------------------------------------------------ | ---------------- | -------------- |
| Current   | The recorded hash is the one of the English file | Used             | Exit 0         |
| Stale     | The recorded hash differs                        | Used             | Listed, exit 0 |
| Missing   | No translation                                   | English is shown | Listed, exit 0 |
| Malformed | The translation breaks a rule below              | Fails            | Exit 1         |
| Orphaned  | The English source is gone                       | Fails            | Exit 1         |

`npm run build` runs `i18n:check` first, so a malformed or orphaned translation never reaches a build. Malformed is:

- a string set without a `// sourceHash: <hash>` first line, that cannot be loaded, with keys that differ from its source, with a value that is not a string, or with a string that `richTextProblem` rejects (see UI strings),
- a Markdown translation without a well-formed `sourceHash`, with a frontmatter key other than `title`, `metaTitle`, `description` and `sourceHash`, with one of those that is not a non-empty string, or without a `title` its source has,
- a Markdown translation whose body is not empty and equals the English body once the heading ids are removed (a scaffold nobody touched). This is not a measure of coverage,
- a Markdown translation with a heading that has no id or with an id used twice, or, when it is current, without one of the anchors (ids and aliases) of its source,
- a Markdown translation with a link or an image that the build rejects (see Translated content),
- a `structure.yaml` translation without a well-formed `sourceHash`, with a `title` that is not a non-empty string, or, when it is current, with a `path` its source does not have,
- a file with the locale suffix that is not a string set (`Name.zh-cn.ts`). The Chinese build would load it in place of `Name.ts`.

Orphaned is a string set translation without its `Name.strings.ts`, and a file below a directory of `content-zh-cn/` without a file at the same path in `content/`. Files at the top of `content-zh-cn/` are not content and are ignored.

Two rules apply to English files and not to translations, and `i18n:check` fails for them as well:

- An English Markdown file that has a translation carries an id on every heading (see Translated content). The message names `npm run i18n:pin -- <file>`, which writes the ids. This holds whether the translation is current or stale.
- The `opengraph-image.tsx` next to a `page.strings.ts` does not read its title from `./page` (see Share cards).

`npm run i18n:check` (`scripts/i18n/check-translations.mjs`) prints, per locale, the number of current, stale and missing translations of string sets, Markdown files and `structure.yaml` files, the number of strings marked `// untranslated`, each stale source with the anchors its translation lacks, each missing source, and the `page.tsx` files of TSX routes that have no `page.strings.ts` yet. It exits 1 only for what is malformed or orphaned. CI runs it before the build.

### Starting and updating a translation

`npm run i18n:start -- <English source>...` reads the English file once and writes that text to a snapshot outside the repository (below the temporary directory, in a directory named after the hash). The translator works from the snapshot and from what the command prints, never from the English file in the checkout. For a Markdown file the command first writes the id of every heading into the English file (see Heading ids), and that change is committed with the translation.

- New translation: the command creates it from the snapshot with the hash of the snapshot, ready to be translated in place: a string set with every string marked `// untranslated`, a Markdown file with the translated frontmatter keys and the English body, a `structure.yaml` as a copy.
- Update: the command does not touch the translation. It prints the hash of the snapshot, the diff from the source the translation records (found in the git history by its hash) to the snapshot, and for Markdown the headings of the snapshot with their ids and the ids the source lost. When the translation is in line with the snapshot, `npm run i18n:finish -- <English source> <hash>` records that hash. It does not read the English file, and it refuses a hash without a snapshot. An update that is abandoned stays stale.
- Never write or change a `sourceHash` by hand.

## UI strings

A string set is a module that exports one object of strings and sits next to the module that uses it.

```ts
// DocPageMeta.strings.ts
export default {
  maintained: "Maintained by ChilliCream. ",
  updated: "Last updated on <date>{date}</date> by <author>{author}</author>",
};
```

```ts
// DocPageMeta.strings.zh-cn.ts, created by i18n:start
// sourceHash: 3f1c9a0b7d2e4856
import type source from "./DocPageMeta.strings";

export default {
  maintained: "由 ChilliCream 维护。",
  updated: "由 <author>{author}</author> 最后更新于 <date>{date}</date>",
} satisfies typeof source;
```

```tsx
// DocPageMeta.tsx, a server component. A client component reads its set the same way.
import { textLanguage } from "@/src/i18n/locale";
import { Rich } from "@/src/i18n/Rich";
import strings from "./DocPageMeta.strings";

<span {...textLanguage(strings.maintained)}>{strings.maintained}</span>
<span {...textLanguage(strings.updated)}>
  <Rich
    text={strings.updated}
    values={{ date, author }}
    tags={{
      date: (children) => <time dateTime={isoDate}><strong>{children}</strong></time>,
      author: (children) => <strong>{children}</strong>,
    }}
  />
</span>
```

```tsx
// GitHubStarButton.tsx: a string with a placeholder in an attribute
import { format } from "@/src/i18n/richText";

const stargazers = format(strings.stargazers, { count });
<a aria-label={stargazers} {...textLanguage(stargazers)}>
  {count}
</a>;
```

| Syntax             | Meaning                                    | Rendered by                               |
| ------------------ | ------------------------------------------ | ----------------------------------------- |
| `{name}`           | Placeholder                                | `format(text, values)` or `<Rich values>` |
| `<name>...</name>` | Part of the sentence wrapped in an element | `<Rich tags>`                             |
| `<br/>`            | Line break                                 | `<Rich>`, built in                        |

`format` returns a string and is for attributes and metadata. `Rich` returns React nodes and is for element content. Both throw when a string names a placeholder or tag that has no value, which fails the static export.

- The syntax applies to a string that is rendered with `format` or `Rich`. There is no escape: literal braces or angle brackets reach such a string through a placeholder value (`"Use <code>{type}</code>"` with the value `List<T>`). A string that is rendered as it is may contain any text.
- `richTextProblem(source, translation)` is the rule for a translated string, used by `i18n:check` and `i18n:sync`. The translation has the tokens of its source (`{name}`, `<name>`, `</name>`, `<name/>`), with repeats. When the source is well-formed rich text, the translation is too and nests the same placeholders and tags inside the same tags, in any order of siblings. Tags that are closed in the wrong order, or two links that became one link inside another, are caught before a page renders. A source that is not well-formed (`List<T>`) is a plain string, and its literal syntax stays in the translation as tokens.

Where copy lives:

| Copy                                                                    | String set                                                                                    |
| ----------------------------------------------------------------------- | --------------------------------------------------------------------------------------------- |
| A component                                                             | `Name.strings.ts` next to `Name.tsx`                                                          |
| A page: its metadata and the copy written in `page.tsx`                 | `page.strings.ts` next to it. Its translation makes the route translated                      |
| A layout, `app/manifest.ts`, `src/helpers/site.ts`                      | A string set next to the module, like any other                                               |
| A component that Markdown renders (`Admonition`, `PackageInstallation`) | `Admonition.strings.ts` next to the component                                                 |
| A data module (`src/data/authors.ts`, `components/header/navData`)      | A string set next to the module with one key per record, read as `strings["<record id>"].bio` |
| `src/data/products.ts` (descriptions in the product selector)           | Not extracted yet. The descriptions stay English and carry `lang="en"`                        |

How a build picks the file:

- A module always imports `./Name.strings`. The English build uses that file.
- A build of another locale lists `.zh-cn.ts` first in the resolve extensions of Turbopack (`next.config.ts`). The import resolves to `Name.strings.zh-cn.ts` when that file exists and to `Name.strings.ts` otherwise. This holds for every importer: pages, layouts, client components, data modules, `manifest.ts`.
- A build holds one locale's file of a set, so a page's client JavaScript carries the strings it renders and not the other locale's.
- TypeScript, Storybook, node tests and editors resolve the English file. A dev server picks up a translation that is added or removed without a restart.

Keeping a Chinese string set valid:

- `satisfies typeof source` makes the type check fail when a Chinese set misses a key or has one the source does not have. `next build` runs that type check.
- An English change that only edits text needs nothing else. The Chinese set is stale and stays in use.
- An English change that adds, removes or renames a key, or changes the placeholders or tags of a string, runs `npm run i18n:sync -- <English file>...` (`scripts/i18n/sync-strings.mjs`). It removes dropped keys and writes the English text with the comment `// untranslated` for new keys and for strings that `richTextProblem` rejects. A renamed key is a new key. It does not touch the hash, so the set stays stale. Nobody has to translate to make an English change.
- `i18n:sync` writes the whole file again: the line of the hash, the import of the source type, and the strings in the order of the source. It keeps the marker of a string that has one and drops every other comment. `i18n:start` writes a new translation with the same printer.
- A translator removes `// untranslated` from a string when it is translated. `i18n:check` counts the marked strings.
- A string that is added in English is rendered in English inside the Chinese set. Its element carries `lang="en"`, and its neighbors `lang="zh-CN"` (see Language of a block).

Chrome string sets: `CHROME_STRING_SETS` in `src/i18n/translations.mjs` lists the string sets of the chrome every page shares: the root layout and the site title, the web manifest, header and navigation, footer, search, the 404 body, the docs chrome (sidebar, toolbar, table of contents, page meta, edit link, page actions, heading tags), the notice, and the components that Markdown renders (admonitions, package installation, tabs, the copy button of a code block, the link of a video on the Chinese site). `scripts/i18n/locale.mjs` fails the build of a locale that misses the translation of one of them and names the file. A change that converts chrome adds its sets to the list. No `page.strings.ts` is in the list.

What the chrome passes on:

- A client component gets a label from a page through a prop (`SidebarDrawer`, `DocsToolbar`, `BlogSidebar` on the blog and comparison article pages). The page reads the label from the string set of that component (`SidebarDrawer.strings.ts`), so the prop is the same text as before in the English payload and the page needs no string set of its own.
- The 404 titles and the labels of the second link of a 404 document are keys of `NotFoundContent.strings.ts` (`pageTitle`, `docs`, `productDocs`, `blog`, `comparison`). The three `[...slug]` pages name the label by its key.
- A design-system component that renders a label it is given takes the language of that label: `Tabs`, `IconButton` and `DropdownItem` call `textLanguage` on it, and `SolidButton`, `OutlineButton` and `Tag` take a `lang` prop that the caller spreads from `textLanguage`.
- The translations of the DocSearch modal are the object `modal` in `Search.strings.ts`, with the keys and English texts of `@docsearch/react`. They are passed to the modal in every locale.
- `DocPageMeta` writes the date of the last change with `Intl.DateTimeFormat(LANGUAGE_TAG)` in a build of another locale. The English build shows the date the git metadata carries.
- The edit link of a docs page opens the translated file when the document is translated, and the English file otherwise.

Rules:

- `page.strings.ts` holds the copy of the TSX routes its `page.tsx` renders and nothing else, because its translation states that those routes are translated. Copy of a 404 branch or of the frame around a document lives in the string set of the component that renders it (`NotFoundContent.strings.ts`).
- One string set per module, named after it. There is no shared catalog. A data module that several translators would work on at once is split into modules first.
- A string set has no imports except the type import in the Chinese file, and no logic. Values are strings or nested objects of strings. Do not use arrays.
- A sentence is one string. Do not build a sentence from several keys or by concatenation.
- Render interpolated element content with `Rich`. It produces the children of the JSX expression it replaces, except that text is split only at a placeholder or a tag. JSX that wrote a space as `{" "}` next to text had two pieces of text there, which React separates with `<!-- -->` in the markup. The English page then differs in those separators and nowhere else, and `compare-english-output.mjs` treats adjacent text as one text (see Comparing the English output).
- A value that is rendered next to text keeps its own place: `"{version}+"` with `Rich`, not `format`, where the JSX was `{since}+`.
- An attribute that only a build of another locale renders is spread from an object (`{...textLanguage(strings.title)}`). A prop with the value `undefined` is written into the React payload and changes the English page.
- Behavior that differs by locale branches on `LOCALE` or on a property of `LOCALES[LOCALE]`.

## Translated content

Translated Markdown lives in `website/content-zh-cn/`, a sibling of `website/content/` with the same relative paths and file names. It covers `docs` (with `structure.yaml`), `blog`, `comparison`, `legal`, `licensing` and `videos`. The loaders read only those collection directories, so `content-zh-cn/GLOSSARY.md`, the glossary and style guide, is not content.

- The English tree defines the routes, slugs, order, tags and sidebar structure. The translated tree never adds, removes or renames a route.
- `readFrontmatter()` and `compileDoc()` take the English path and are the only places that read a translated Markdown file. Every loader goes through them. `compileDoc()` returns the text it compiled as `source`, for whatever is derived from the text that is shown: the reading time and `wordCount` of an article, where each Han character counts as a word, and the Markdown the docs page copies in development.
- Frontmatter: a translation carries `title`, `metaTitle` and `description` where its source has them, and `sourceHash`. Every other key is read from the English file, also for a stale translation.
- `readSourceFrontmatter()` reads the English file in every locale, for what stays English (see Share cards).
- A translated `structure.yaml` supplies titles only. `readMeta()` in `src/helpers/buildContentTree.ts` matches its items to the English items by `path` (`withTranslatedTitles()`), keeps the English title where the translation has none and ignores a path the source does not have. Sidebars, breadcrumbs and the product name in a docs title all read it.
- Links and images are resolved as if the translation sat at its English path. Keep every link target and image path as it is in the source. An image resolves to the same file the English page uses, and a link to the same route inside the Chinese site.

Link targets. `src/remark/rewriteMdLinks.mjs` is the one resolver, for English content, for translations and for `i18n:check` (`resolveLinks`). It resolves and checks inline links, images and reference definitions: relative links to Markdown files under `content/docs`, `content/blog` and `content/videos`, root-relative links to pages, and relative paths into `public/`. It keeps the fragment and the query. It does not check absolute URLs, root-relative image paths or fragments, and a relative link to a comparison, legal or licensing file is not supported in either language.

- In a translation, a relative link to a Markdown file that no longer exists follows the redirects of its old route in `nginx/conf.d/redirects.conf` until it reaches a route that has a page. A stale translation therefore keeps building after its target moved, as long as the move has a redirect.
- When no rule matches, when the redirects end at a route without a page, or when they run in a circle, the link is broken and the build fails, as it does for English content. Whoever removes a file under `content/`, or moves or removes one under `public/`, repairs the paths in `content-zh-cn/` in the same commit. Paths are the same in both trees, so this needs no Chinese. The error names the translated file.
- A translation moves with its source (`git mv` in both trees). Otherwise it is orphaned.

Heading ids. An id is the identity of a section. It follows neither the text nor the position of its heading.

- A heading that ends with `{/* #id */}` has that id. More ids in the marker are aliases: `## Installation {/* #installation #setup */}` answers both anchors. The marker is not rendered.
- A heading without a marker gets the slug of its text, numbered when the text repeats, and never an id that a marker of the document carries. Such an id changes when the text changes or when a heading with the same text is added before it.
- An English file that has a translation therefore has a marker on every heading. `i18n:start` writes the markers with the ids the page has at that moment, so the rendered page does not change. `npm run i18n:pin -- <file>` writes them for headings that are added later, and `i18n:check` fails until it has run. From then on a section keeps its id when its heading is renamed, moved, or joined by another heading with the same text.
- To give a section a new id, write the new id first and keep the old one as an alias. Nothing can check an id that is changed by hand without an alias.
- Every heading of a translation ends with the marker of its English heading. The translator keeps it. Ids are never derived from translated text.
- When an update finds that the source lost an id, the translator keeps it as an alias where the section still exists, so links from pages that are still stale keep working. Checking that each id sits on the right section is part of the review of a translation. The tools check that ids exist and are unique, not where they are.
- A current translation has every anchor of its source, so every anchor that works on the English page works on the Chinese page. A stale translation can lack the anchor of a section the source gained. A link to it opens the Chinese page at its top, and `i18n:check` lists the missing anchors of each stale translation.

Share cards. The share-card fonts have no Chinese glyphs, so a share card (`opengraph-image.tsx`, `src/og`) carries English text in every locale.

- A card of a Markdown document reads its title with `readSourceFrontmatter()`: `app/docs-og` for docs pages, `createDocumentShareCardImage("legal/privacy-policy.md")` for a page that `createStaticPage` renders.
- `createPageShareCardImage(page)` reads the title from the metadata of `./page`. That title is Chinese in a Chinese build once it comes from a string set. The card of a page that has a `page.strings.ts` therefore names its English title itself with `createSectionShareCardImage("Pricing")`, in the commit that adds the string set. `i18n:check` fails until it does.

Linting. markdownlint covers `content/` and `content-zh-cn/`. `website/.markdownlint.yml` extends the configuration of the repository and turns off MD037 for the website, because the rule reads the marker of a heading id as emphasis with spaces inside. cspell checks `content/` only and skips the markers (`ignoreRegExpList` in `cspell.json`), so an id never needs a dictionary entry.

## Translation status

`isTranslated(routePath)` in `@/src/i18n/translated` (server only) answers whether this build renders a route in its own language. It is the single source for the notice, the canonical URL, `hreflang`, structured data and sitemap membership. `isTranslatedRoute(routePath, locale, projectRoot)` in `translations.mjs` is the same function for scripts and for asking about another locale.

| Route                                                                            | Translated when                                                       |
| -------------------------------------------------------------------------------- | --------------------------------------------------------------------- |
| Any route of the English build                                                   | Always                                                                |
| A Markdown document: docs page, blog post, comparison article, video, legal page | Its file exists in `content-zh-cn/`                                   |
| A TSX page, including list pages (`/blog`, `/blog/2`, `/blog/tags/x`, `/videos`) | `page.strings.zh-cn.ts` exists next to the `page.tsx` that renders it |

- A route is a document when the content tree has a Markdown file for its path (`routeSource()`). Every other route belongs to the `page.tsx` that matches it in `app/`.
- A list page renders each item in the item's own language, whatever the status of the list page.
- A path that no document or page renders throws.
- The 404 documents and routes that redirect have no status. They are not in a sitemap and nothing asks about them.

### Pages that are not translated

Every English route exists in the Chinese site. `RouteBody` in `src/i18n/RouteBody.tsx` wraps the body of every page and takes the route path. For a route that is not translated it renders:

- the notice in Chinese that the page is not translated yet (`src/i18n/TranslationNotice.tsx`, a chrome string set), with a link to the English page, marked `data-translation-notice`, in the static HTML,
- the body inside `<div lang="en" class="contents">`, which adds no box to the layout.

For a translated route, and for every route of the English build, it returns its children as they are.

- A TSX page wraps what it returns. A new page does the same: `<RouteBody path={PAGE.path}>` in place of the fragment around its sections.
- A page that renders a document inside a frame of its own (docs pages, blog posts, comparison articles) wraps its `<article>` element, so the notice sits above the reading column and the sidebar, toolbar and table of contents stay outside.
- `RouteBody` takes the place of the fragment a page returns, or wraps exactly one element. Then the English build renders the same tree as without it. Around several children of another element it regroups them in the React payload of the English page, which `compare-english-output.mjs` reports for long documents.
- The edit link and the page meta of a docs page are inside its `<article>` and therefore inside the English body. They carry their own language once they have a string set (see Language of a block).
- `createStaticPage` and `BenchmarkPage` wrap for the pages they render. Each benchmark variant passes its own path.
- The notice comes from the page and not from a layout, so a 404 document shows none. A branch that renders `NotFoundContent` and a route of `REDIRECT_ROUTES` do not use `RouteBody`.

### Language of a block

Text carries the `lang` of what it is, at the element that renders it, whatever the status of the route around it. The English build renders none of these attributes.

| Text                                                                                                                                                   | Attribute                                                                                                                        |
| ------------------------------------------------------------------------------------------------------------------------------------------------------ | -------------------------------------------------------------------------------------------------------------------------------- |
| The body of a route that is not translated                                                                                                             | `lang="en"` from `RouteBody`                                                                                                     |
| An item of a list (a teaser of a post, a video or an article)                                                                                          | `{...languageAttribute(item.lang)}` on the root element of the teaser: the item's own language, `zh-CN` or `en`                  |
| Any other text that can differ in language from what surrounds it: a string of a string set, a sidebar or table-of-contents title, an author biography | `{...textLanguage(text)}` on the element that renders exactly that text: `zh-CN` when it has a Chinese character, `en` otherwise |

- The loaders set `lang` on each item they list: `listCollectionSummaries()` (blog posts and comparison articles) and `listVideos()` spread `routeLanguage(href)` into the summary. The key is absent in the English build. A teaser reads it from the item, because `routeLanguage` is server only and the teaser components also render in Storybook, in a browser. A client component that receives the item writes `lang={item.lang}`.
- `routeLanguageTag(routePath)` in `@/src/i18n/translated` returns the tag of a route as this build renders it, `zh-CN` or `en`, for `inLanguage`.
- `textLanguage` takes the text as it is rendered: the strings the element shows, after `format`, never the whole string set and never the template. An entry that `i18n:sync` added in English is then marked as English inside a set that is otherwise Chinese.
- Both directions occur. Chinese text inside an English body carries `zh-CN` and overrides the inherited language: the label of an admonition in an English document, an author biography on a page that is not translated. English text inside a Chinese page carries `en`: a sidebar title without a translation, `PackageInstallation` until it is translated.
- The attribute goes on the element that holds the text, not on an element that also holds other content of the page.

## SEO

`listIndexableRoutes()` in `src/helpers/indexableRoutes.ts` is the one inventory of the routes that are indexable and their own canonical target: the home page, the docs hub, the pages of the `(content)` route group except those it excludes, docs pages, blog and comparison archives and articles, videos and authors. An entry is the path and, for a Markdown document, the English file that dates it. `app/sitemap.ts` is built from it: the English sitemap lists all of them, the Chinese sitemap those that are translated, and it is empty when none is.

`routeAlternates(routePath, { canonicalPath })` in `@/src/helpers/pageMetadata` builds `alternates` for the metadata of every page, and `og:url` is its `canonical`. `routePath` is the rendered route and decides the status. `canonicalPath` is the route the page consolidates to (the benchmark variants name their parent) and defaults to the rendered route. `pageMetadata({ path, canonicalPath })` passes both on. Pages do not write canonical URLs or `hreflang` themselves. The function reads the inventory, and the loaders of the inventory read the translation status, so it lives with `pageMetadata` and not in `@/src/i18n/translated`, which the loaders import. The decisions are `canonicalTarget()` and `languageAlternates()` in `translations.mjs`, which scripts use as well:

| Rendered route | Canonical target | Canonical URL                     |
| -------------- | ---------------- | --------------------------------- |
| Not translated | Any              | English URL of the target         |
| Translated     | Translated       | Chinese URL of the target         |
| Translated     | Not translated   | Chinese URL of the rendered route |

| Signal               | English page                         | Translated Chinese page    | Chinese page that is not translated |
| -------------------- | ------------------------------------ | -------------------------- | ----------------------------------- |
| `<html lang>`        | `en`                                 | `zh-CN`                    | `zh-CN`, body in `lang="en"`        |
| Canonical            | Own URL                              | Own URL                    | URL of the English page             |
| `hreflang`           | When the Chinese route is translated | Yes                        | None                                |
| `og:locale`          | `en_US` while Chinese is published   | `zh_CN`, alternate `en_US` | `en_US`                             |
| JSON-LD `inLanguage` | `en`                                 | `zh-CN`                    | `en`                                |
| Sitemap              | `/sitemap.xml`                       | The Chinese sitemap        | Not listed                          |

- `hreflang` is `en`, `zh-CN` and `x-default` (the English URL), the same three absolute URLs on both locales, also when the Chinese site is on an origin of its own. `languageAlternates()` returns them when all of this holds: Chinese is published, the deployment is indexed, the rendered route is in `listIndexableRoutes()`, and the route is translated in Chinese. These are exactly the routes of the Chinese sitemap, by construction. A page outside the inventory (tag archives, the thank-you page, the benchmark variants, 404 documents) never has it.
- A preview deployment (`NEXT_PUBLIC_NOINDEX=true`) has no `hreflang` on any page, and its `robots.txt` disallows everything and names no sitemap, as today. Canonical URLs follow the same rules as in a public build. `npm run build` stops at `generate:llms` for such a deployment, because that script rejects a sitemap page that is marked `noindex`, as it did before this work. A preview is built with `npm run build:en` and `npm run build:zh-cn`.
- `og:locale` comes from `routeOpenGraphLocale(routePath)` in `@/src/helpers/pageMetadata`, which `pageMetadata` and the templates that build `openGraph` themselves (docs pages, blog posts, comparison articles, videos) spread into it. A page without metadata of its own (a 404 document) has the locale of the build from the root layout. While Chinese is not published no page has `og:locale`.
- `inLanguage` is per node, and each node has the language of the route it describes (`routeLanguageTag(path)`): the page node that of the rendered route, an article node that of its document, the `Blog` and comparison collection nodes that of their index page, and an entry of a list that of its own document, not of the list. The site node in the root layout has `LANGUAGE_TAG`. A `VideoObject` has the language of the recording, which is English.
- `robots.txt` exists once per origin and lists the sitemaps of the published sites on that origin (`originSitemapUrls()` in `config.mjs`): two lines on an origin with a Chinese site under a prefix, one line on each origin of a standalone setup.
- The Chinese blog feed is `/zh-cn/blog/rss.xml`. It lists translated posts only (`listBlogFeedPosts()`), declares `zh-CN`, takes its title and description from `app/blog/rss.xml/route.strings.ts`, and exists without an item while no post is translated. Next.js replaces `alternates` as a whole when a page sets it, so the Chinese blog index adds the feed to its own `alternates` while the feed has an item, and the root layout advertises a feed in the English build only. English metadata and the English feed do not change.
- `llms.txt`, `llms-full.txt` and the Markdown sidecars are English and exist only in the English output. The Chinese site has none.
- The IndexNow manifest lists the English sitemap. Chinese pages are not submitted.
- The docs action that copies a page as Markdown copies the Markdown embedded in the page in a build of another locale: the docs page passes the text it rendered and no sidecar URL, so nothing is fetched there.

## 404 documents and the language switcher

nginx serves a prerendered 404 document (`/404`, `/docs/404`, `/docs/<product>/404`, `/blog/404`, `/comparison/404`) at URLs other than the one it was rendered for.

- `usePathname()` returns the prerendered path on the server and the path of the address bar during hydration. Rendering anything from it in the chrome is a hydration error on a 404 document.
- `useSelectedLayoutSegments()` and `useParams()` return the route tree of the prerendered document on the server and during hydration.
- The language switcher (`src/components/LanguageSwitcher.tsx`) is a client component in the header, in the mobile navigation drawer and in the footer. `routePathFromSegments()` in `src/i18n/routePath.ts`, a module without imports, builds the path of the page from `useSelectedLayoutSegments()`: route groups are dropped and the value of a catch-all segment is split. The switcher links to that path on the site of each other published locale (`OTHER_LOCALES` in `@/src/i18n/locale`) with a plain `<a>` that carries `hrefLang`, `lang` and `data-language-switcher`, labeled with `LOCALES[locale].name`. The target is an absolute URL, so it is right for a site under a prefix and for a site on an origin of its own.
- On a 404 document the target is the parent section: the `404` segment is dropped (`/docs/fusion/404` leads to `/docs/fusion`), and the root 404 (`/_not-found`) links to the home page.
- The switcher is rendered only when another locale is published. A server component (`Header`, `Footer`) decides that itself and renders the element it had before when there is none: `{OTHER_LOCALES.length > 0 ? <>{search}<LanguageSwitcher /></> : search}`. A child that renders nothing would still be written into the React payload of the English page.
- Nothing that is rendered reads `usePathname()`. `MobileDrawer` reads it in an effect, to close itself after a navigation.
- `node scripts/i18n/check-hydration.mjs <base URL> [--standalone]` checks this against a running container. On each site it loads two unknown URLs (one below the docs of a product, one elsewhere), the home page and a docs page in Chromium. It fails when React reports an error (`Minified React error`), when a link of the switcher in the served HTML differs from the one in the DOM after hydration, or when it does not lead to the same page of the other site. Every page it loads hydrates `Rich` in a client component (the navigation panel of the header). No client component renders two links from one string yet. The first page that does is added to `pagesOf()` in the script.

## Routes that redirect

- A page that only redirects (`app/(content)/platform/continuous-integration/page.tsx`) is exported in both locales. `REDIRECT_ROUTES` in `src/i18n/translations.mjs` lists these routes. They are not in a sitemap, do not use `RouteBody` and have no translation status.
- nginx answers every redirect of `nginx/conf.d/redirects.conf` under `/zh-cn/` as well, to the target under `/zh-cn/`. A rule whose target is `/` goes to `/zh-cn`. A rule whose target is a file of `public/` keeps its target, because those files are served from the root of the origin (`/zh-cn/img/projects/x.svg` goes to `/resources/x.png`).
- The prefixed rules are generated from that file with `nginx/zh-cn/redirects.sed` when the image is built with a Chinese site in the web root. `redirects.conf` stays the only file to edit. Every rule in it starts with `^/` and targets a root-relative path, and a target ends in a file extension exactly when it is a file of `public/`, which is how the generator tells the two apart. `npm run test:i18n` checks both and the generated rules. The build reads the same file for links of translations.
- The prefixed rules are included before `redirects.conf`. Its last rule strips a trailing slash from every path and would otherwise add a hop to a prefixed redirect.
- `/zh-cn/` redirects permanently to `/zh-cn`, the one URL of the Chinese home page.

## Typography

All of it is in `app/typography-zh-cn.css`, and every rule in it is scoped with `:lang(zh-CN)`. `app/globals.css` is English and did not change.

- Only the Chinese build loads the stylesheet, after `globals.css`. The root layout requires `app/typography-zh-cn.ts`, which imports it, inside `if (process.env.NEXT_PUBLIC_SITE_LOCALE === "zh-cn")`. The bundler replaces the variable with its value and drops the branch from the English build. An import in every build would change the English pages: Turbopack merges the font stylesheet of `next/font` into `globals.css` only while both are small, and one more stylesheet makes it emit two. `compare-english-output.mjs` fails for that.
- `:lang(zh-CN)` matches every element whose language is Chinese: a page of the Chinese site outside its `lang="en"` blocks. It sets the names of the theme again, so every utility that reads them (`text-h1`, `font-heading`, `font-mono`) gets the Chinese value on such an element.
- Fonts: `--font-cjk` is the system stack for Simplified Chinese (`"PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", "Noto Sans CJK SC", "Source Han Sans SC"`). The body uses it, a heading puts Josefin Sans in front of it for its Latin text, and code falls back to it after the monospace fonts. No font is requested from another host: Josefin Sans stays self-hosted by `next/font`.
- Scale: the display sizes are smaller (hero 4.5rem, h1 3.5rem, h2 2.75rem, h3 2.125rem) and no line height is below 1.25. Body text has a line height of 1.75. A utility that writes a tighter line height as a number (`leading-[1.05]`) is raised to 1.25.
- `letter-spacing` is 0, and Chinese text has no uppercase transform and no italics. Emphasis shows as weight. These rules are outside the cascade layers, so they win over `tracking-*`, `uppercase` and `italic`.
- `:lang(zh-CN) :lang(en)` gives English text inside Chinese text the English values back, name by name. An element whose language differs from its parent's also starts from the body font of its own language, and a block (`div`, `article`, `section`, `li`) from its body line height. Chinese text inside that English text matches `:lang(zh-CN)` again.
- A name that the theme derives from another name (`--font-sans`, `--default-font-family`, `--default-mono-font-family`) is resolved where it is declared, at the root. Both blocks therefore state it again.
- `tests/i18n/typography.test.mjs` fails when a name that `:lang(zh-CN)` changes is not restored to the value of `@theme` or of Tailwind's theme, when a derived name is missing in a block, when a Chinese line height is below 1.25, when a stylesheet names another host, when `globals.css` has a `:lang()` rule, or when the layout imports the Chinese stylesheet in another way. A change to the English scale in `@theme` is repeated in the `:lang(zh-CN) :lang(en)` block.

## Third parties and search on the Chinese site

In mainland China the hosts of other parties are blocked or unreliable. `LOCALES[locale].restrictedNetwork` says that the readers of a locale's site are there. It is `true` for `zh-cn`, and app code reads it as `RESTRICTED_NETWORK` from `@/src/i18n/locale`. Such a site asks no other host for anything while a page loads, so nothing blocks, hangs or shifts because a host does not answer.

| On the English site                                                   | On the Chinese site                                                                                                                                            |
| --------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Cookiebot and Google Tag Manager, with their hints in the `<head>`    | Not rendered (`AnalyticsScripts`, `app/layout.tsx`). Nothing sets a cookie that needs consent, and nothing is measured.                                        |
| A YouTube video: the poster, and the player after consent             | The poster as a link that opens the video on YouTube in a new tab (`YouTubeVideo`). No player. The structured data of a video has no `embedUrl`.               |
| A poster without a self-hosted copy: the thumbnail from `ytimg.com`   | A neutral fill of the same box (`IMAGE_PLACEHOLDER_SRC`), and the share card of the site as `thumbnailUrl` and `og:image` (`videoPosterUrl`).                  |
| The GitHub star count, fetched in the browser                         | Not fetched (`useGitHubStarCount`). The star button and the pill of the ecosystem page render as they do before a count arrives, and stay that way.            |
| The Nitro release manifest, fetched in the browser                    | Not fetched (`NitroDownload`). The button offers the web version, as it does where no operating system is detected.                                            |
| An author image from GitHub (`src/data/authors.ts`, blog frontmatter) | The self-hosted copy of the image pipeline, or the neutral fill when there is none. The data carries that `src`, so markup, structured data and props have it. |
| The contributor avatars of the ecosystem page, from GitHub            | The neutral fill at the same fixed size. The image pipeline has no copy of them.                                                                               |

- `reachableImageSrc(src)` in `src/image-optimization/manifest.ts` is the one place that decides the `src` of a remote image. A data module calls it where it states the URL. `getOptimizedImage()` finds a remote image by its URL and by the path of its self-hosted copy, so `Picture` renders the same sources from either.
- The image pipeline reads no manifest in development, so `npm run dev:zh-cn` shows the neutral fill for every remote image.
- Links to other hosts stay links. A reader who cannot reach the host gets the error of the browser after a click, and the page is not affected.

Search:

- Each locale has an Algolia index of its own. The Chinese site reads `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`, next to the `NEXT_PUBLIC_ALGOLIA_APP_ID` and `NEXT_PUBLIC_ALGOLIA_API_KEY` both sites share. Without an index the Chinese site has no search: `Search` returns `null` before a hook runs, so there is no button, no keyboard shortcut and no import of the modal. The English site without an index shows the disabled button, as before.
- `searchHitPath(url, site)` in `config.mjs` maps the URL of a hit to a path inside the site, or `null`. A hit of the Chinese site is at the base path or below it (`/zh-cn`, `/zh-cn/docs`, not `/zh-cnx`), and the base path is removed. A hit of the English site is not at or below `/zh-cn`. The origin of the hit is not compared, because a preview and a dev server search the index that was crawled from production.
- `Search.tsx` uses it in `transformItems` (a hit with `null` is dropped), for the `href` of a hit and in `navigator.navigate`, so a click, the Enter key and a stored recent hit lead to the same path.
- A request to Algolia that is never answered leaves the modal usable: it opens, takes a query and closes on Escape.

Checks:

- `i18n:check-output` fails when a page of a site on a restricted network names `cookiebot`, `googletagmanager`, `youtube-nocookie.com/embed`, `ytimg.com` or `githubusercontent.com` in a `src`, `srcset` or `href` or in an inline script. The React payload and the structured data are inline scripts, so a URL that is only passed to a client component counts.
- `npm run i18n:check-reachability -- <base URL> [--standalone]` (`scripts/i18n/check-reachability.mjs`) loads the Chinese site of a running container in Chromium and never answers a request to another host. The home page, a video, a docs page, the ecosystem page, an author page and a blog post each reach `load` within 5 seconds, log no error, do not shift after `load` and ask no other host. With `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN` and the two shared variables set as for the build, it opens search, types a query and closes it with Escape while the request is open. Without them it expects no search button and that the shortcuts open nothing.

Open for the business:

- The Algolia crawler is configured outside this repository. The Chinese site needs an index of its own that is fed from the Chinese sitemap (`/sitemap-zh-cn.xml`, or `/sitemap.xml` of an origin of its own), and the crawler of the English index has to exclude `/zh-cn`. Until both are done, `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN` stays unset. Whether Algolia answers reliably in mainland China is not known and decides whether the Chinese site gets search at all.
- The Chinese site has no analytics and no consent banner. A service that works in mainland China, and what consent it needs, is to be chosen.
- Videos open on YouTube, which readers in mainland China cannot reach. A host for the videos that they can reach is to be chosen.
- The header, the footer and the ecosystem page link to GitHub, Slack, X, LinkedIn and YouTube, and the contact form posts to `forms.chillicream.com`. Which of these channels the Chinese site offers, and whether the hosts of ChilliCream itself (`nitro.chillicream.com`, `cdn.chillicream.com`, `forms.chillicream.com`, `slack.chillicream.com`, `store.chillicream.com`) answer there, is to be decided and measured.
- The contributor avatars of the ecosystem page and the Nitro download buttons are replaced by a neutral fill and the web version. Self-hosting the avatars and the release manifest would bring both back.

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

| Step of `npm run build`      | Result                                                                          |
| ---------------------------- | ------------------------------------------------------------------------------- |
| `validate:benchmarks`        | Unchanged.                                                                      |
| `i18n:check`                 | Lists stale and missing translations. Fails on a malformed or orphaned one.     |
| `build:en`                   | English site in `out/`. Recreates `out/`.                                       |
| `generate:llms`              | English catalogs and sidecars.                                                  |
| `validate:llms`              | Unchanged.                                                                      |
| `build:zh-cn`                | Chinese site in the output directory of its origin. Skipped when not published. |
| `generate:indexnow-manifest` | Manifest of the English origin.                                                 |

- The English build always runs first, because it recreates `out/`. `build:zh-cn` fails for a prefixed site when `out/index.html` is missing, and for a missing chrome string set.
- Both builds use `.next/` for build artifacts and cannot run at the same time. Each one prints how long it took (`[i18n] Built the "zh-cn" site into out/zh-cn/ in 14.1 s.`).
- With `NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn` the same command writes `out/` for the English origin and `out-zh-cn/` for the Chinese origin, each a complete site.
- `npm run i18n:check-output` (`scripts/i18n/check-output.mjs`) reads the built output and verifies what this document states. It loads the `.env` files like the build and takes directories, sitemaps and URLs from `resolveSite()`, so it checks the prefixed and the standalone layout alike. The publish workflow runs it between the build and the image.
  - Chinese not published: no output of either Chinese layout exists, and the English sitemap and every English page name no path under `/zh-cn`, no `hreflang`, no `og:locale`, no `og:locale:alternate` and no language switcher.
  - Chinese published: no output of the layout that is not configured exists, and the Chinese site has exactly the routes of the English site (`listSiteRoutes()` in `scripts/built-pages.mjs`).
  - Every Chinese page has `<html lang="zh-CN">`. A route of `REDIRECT_ROUTES` is a redirect page and is exempt from this and the rest. A 404 document shows no notice and is exempt from the rest, except for the links below.
  - A page of a site under a prefix, 404 documents included, has no `href` that starts with `/` and is outside the prefix, unless it addresses a file of `public/` (`isSharedPublicPath`) or `/_next/`. This is what finds a raw `<a>` to a page.
  - A route that is not translated has one notice, an element with `lang="en"` in its body and the canonical URL of the English page at the same route, and is not in the Chinese sitemap.
  - A translated route has no notice and the canonical URL the table in SEO gives, with the canonical URL of the English page as the target, and is in the Chinese sitemap exactly when the English sitemap has the route.
  - For each translated route of the Chinese sitemap, the English page and the Chinese page carry exactly the three `hreflang` links with the URLs of both sites. Every other page of both sites, 404 documents included, carries none.
  - `og:locale`, `og:locale:alternate` and the `inLanguage` of the page node (the node whose id ends in `#webpage`, where a page has one) match the table in SEO, on every English page and on every Chinese page that is not a 404 document.
  - The `robots.txt` of each origin lists exactly the sitemaps of the published sites on that origin.
  - The Chinese feed exists and lists only translated posts of the Chinese site. The Chinese blog index links to it exactly when it has an item, and no other Chinese page links to a feed.
  - The Chinese output has no `llms*.txt` and no `.md` file outside the directories of `public/`, and `out/indexnow-manifest.json` names no page of the Chinese site.
  - No page of the Chinese site, 404 documents and redirect pages included, names a host its readers cannot reach (see Third parties and search on the Chinese site).
  - Preview deployment (`NEXT_PUBLIC_NOINDEX=true`): no page carries `hreflang` and no `robots.txt` names a sitemap. Everything else, canonical URLs included, is checked as in a public build.

### Development

```bash
npm run dev          # English, http://localhost:3002
npm run dev:zh-cn    # Chinese, http://localhost:3003, PORT=<n> moves it
```

The Chinese dev server serves a standalone site at the root of its port, whatever site URLs the `.env` files configure, so `public/` files resolve. It keeps its state in `.next-zh-cn/`, so both servers can run at once. A translation that is added, edited or removed shows on the next request.

### Tests and CI

`npm run test:i18n` runs the node tests in `tests/i18n/`. CI (`website-tests` in `.github/workflows/ci.yml`) runs them and `i18n:check`, and builds twice in one workspace:

1. With the switch on: `npm run build`, `i18n:check-output`, the image, and `validate:structured-data`, `check-nginx`, `check-hydration` and `i18n:check-reachability` against its container. The build and the reachability check of this phase name an Algolia index that does not exist, so the Chinese site has search and the check can open it.
2. With the switch off, after leaving an `out-zh-cn/` behind: `npm run build` and `i18n:check-output`, which proves that the Chinese output of the first build and of a standalone build is removed. The image of this output gets the same container checks, and the visual tests run as before.

`validate:structured-data` covers the English routes (its inventory is `listSiteRoutes()` of the English site), and `i18n:check-output`, `check-nginx`, `check-hydration` and `i18n:check-reachability` cover the Chinese ones. The origin and the indexing policy (`NEXT_PUBLIC_SITE_URL`, `NEXT_PUBLIC_NOINDEX`) are set for the whole job and the switch for every step of a phase, so a build and every check after it resolve the same site. The job summary lists the duration of each locale's build and the size of both images.

The publish workflow sets `NEXT_PUBLIC_SITE_URL`, `NEXT_PUBLIC_SITE_URL_ZH_CN`, `NEXT_PUBLIC_PUBLISH_ZH_CN`, `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN` (the repository variables of those names) and `NEXT_PUBLIC_NOINDEX` for the whole job.

## nginx and Docker

The image serves one output directory, which is one origin. The Dockerfile takes two build arguments:

| Argument            | Default | Meaning                                                                                                                          |
| ------------------- | ------- | -------------------------------------------------------------------------------------------------------------------------------- |
| `OUTPUT_DIRECTORY`  | `out`   | The output directory that becomes the web root.                                                                                  |
| `MARKDOWN_SIDECARS` | `on`    | `off` is for a site without sidecars: nginx probes none and sends no canonical or discovery `Link` header and no `Vary: Accept`. |

```bash
docker build -f Dockerfile -t website .
docker build -f Dockerfile -t website-zh-cn --build-arg OUTPUT_DIRECTORY=out-zh-cn --build-arg MARKDOWN_SIDECARS=off .
```

The first image is the English origin, with the Chinese site under `/zh-cn` when `out/` has it. The second is the Chinese site on an origin of its own.

| File                               | Role                                                                                                                 |
| ---------------------------------- | -------------------------------------------------------------------------------------------------------------------- |
| `nginx/conf.d/default.conf`        | The server and the locations of the site at the root.                                                                |
| `nginx/conf.d/redirects.conf`      | The redirects. The only file to edit for a redirect.                                                                 |
| `nginx/markdown-sidecars/on.conf`  | The variables of Markdown negotiation: the probed suffix, the canonical and discovery `Link` values, `Vary`.         |
| `nginx/markdown-sidecars/off.conf` | The same variables, empty. The image build copies one of the two.                                                    |
| `nginx/zh-cn/locations.conf`       | The locations of the Chinese site under `/zh-cn`. The image build removes it when the web root has no `zh-cn/`.      |
| `nginx/zh-cn/redirects.sed`        | Derives the redirects under `/zh-cn/` from `redirects.conf`. The image build runs it when the web root has `zh-cn/`. |

- `default.conf` includes the two files of the Chinese site with a mask, so an image without `zh-cn/` has neither and answers every path as before this work. The image build ends with `nginx -t`, so a rule that does not parse fails the build of the image.
- A header that depends on sidecars is written with a variable (`add_header Link $md_canonical_link always;`). nginx omits a header whose value is empty.

For the prefixed site, `nginx/zh-cn/locations.conf` repeats, under `/zh-cn/`, what `default.conf` does at the root:

- the same caching and content types: immutable for `/zh-cn/_next/static/` and other assets, revalidation for pages, the manifest type for `/zh-cn/manifest.webmanifest`, `noindex` for the `.txt` payloads and `__next.*` segment files of client navigation,
- the redirects (see Routes that redirect),
- the prerendered 404 documents: `/zh-cn/docs/<product>/404.html`, then `/zh-cn/docs/404.html`, then `/zh-cn/404.html` for docs, `/zh-cn/blog/404.html` and `/zh-cn/comparison/404.html` for those sections, and `/zh-cn/404.html` for every other path under `/zh-cn/`, including a missing asset or payload,
- the root page `/zh-cn`, served from `/zh-cn/index.html` without a redirect.

Chinese paths are never negotiated to Markdown and get no canonical `Link` header, because the Chinese site has no sidecars. A change to a location of `default.conf` that applies to pages, payloads or assets is repeated in `locations.conf`.

`node scripts/i18n/check-nginx.mjs <base URL> [--standalone]` checks a running container. It resolves the sites from the environment like the build and reads the output on disk for what to request and what to expect.

- Without `--standalone` the container serves `out/`: the English site and, when it is published under a prefix, the Chinese site. With `--standalone` it serves `out-zh-cn/` of a Chinese site on an origin of its own.
- Direct requests, never following a redirect: pages, the manifest, a payload and a segment file, an asset and an image, each 404 document (the body must be the file of the output), redirects of every section of `redirects.conf` with their `Location`, and `Accept: text/markdown` on a docs page. A response has no `Link` header unless the check names one, so a Chinese site sends none.
- Chinese coverage: every URL of the Chinese sitemap answers 200 with itself as canonical URL, and every `hreflang` link of that page answers 200 without a redirect (in the container, or exists in `out/` when the container does not serve the English site). A sample of pages that are not translated names an English URL as canonical, and that page answers 200 (in the container, or exists in `out/` for a standalone site).
- Client navigation in Chromium from the root page of each site: a click on a header link and back. Every `.txt` and `__next.` response has status 200, the document is not replaced, and the address is the start page again.
