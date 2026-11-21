import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  checkTranslations,
  formatReport,
} from "../../scripts/i18n/check-translations.mjs";
import { estimateReadingTime } from "../../src/helpers/readingTime.ts";
import {
  sourceHash,
  withTranslatedTitles,
} from "../../src/i18n/translations.mjs";

const WEBSITE_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const STRINGS =
  'export default {\n  title: "Title",\n  terms: "See the <link>terms</link> of {year}.",\n  links: { home: "Home" },\n};\n';
const DOCUMENT =
  '---\ntitle: Title\ndescription: "Text"\ntags:\n  - one\n---\n\nIntro\n\n# Setup {/* #setup */}\n\nBody\n\n## Use {/* #use #usage */}\n\nMore\n';
const STRUCTURE =
  "title: Docs\nitems:\n  - path: index\n    title: Intro\n  - path: setup\n    title: Setup\n";

const SOURCES = {
  "src/components/Footer.strings.ts": STRINGS,
  "content/docs/fusion/index.md": DOCUMENT,
  "content/docs/fusion/structure.yaml": STRUCTURE,
};
const STRING_SET = "src/components/Footer.strings.zh-cn.ts";
const TRANSLATED_DOCUMENT = "content-zh-cn/docs/fusion/index.md";
const TRANSLATED_STRUCTURE = "content-zh-cn/docs/fusion/structure.yaml";

/** A translation of {@link STRINGS} that records `hash`. */
function strings(
  body = '  title: "标题",\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页" },\n',
  hash = sourceHash(STRINGS),
) {
  return `// sourceHash: ${hash}\nimport type source from "./Footer.strings";\n\nexport default {\n${body}} satisfies typeof source;\n`;
}

/** A translation of {@link DOCUMENT} that records `hash`. */
function document({
  frontmatter = 'title: 标题\ndescription: "文本"',
  hash = `sourceHash: "${sourceHash(DOCUMENT)}"`,
  body = "简介\n\n# 安装 {/* #setup */}\n\n正文\n\n## 使用 {/* #use #usage */}\n\n更多\n",
} = {}) {
  return `---\n${[frontmatter, hash].filter(Boolean).join("\n")}\n---\n\n${body}`;
}

/** A translation of {@link STRUCTURE} that records `hash`. */
function structure(
  body = "title: 文档\nitems:\n  - path: index\n    title: 简介\n",
  hash = `sourceHash: "${sourceHash(STRUCTURE)}"\n`,
) {
  return `${hash}${body}`;
}

function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-check-"));
  for (const [file, content] of Object.entries(files)) {
    const absolute = path.join(root, file);
    fs.mkdirSync(path.dirname(absolute), { recursive: true });
    fs.writeFileSync(absolute, content);
  }
  return root;
}

const check = (files) => checkTranslations(project(files), "zh-cn");

/** The state of each English source of the report by its path. */
const states = (report) =>
  Object.fromEntries(
    report.translations.map(({ source, state }) => [source, state]),
  );

/** The one problem a project with the sources and `files` has. */
async function problem(files) {
  const { errors } = await check({ ...SOURCES, ...files });
  assert.equal(errors.length, 1, JSON.stringify(errors, null, 2));
  return errors[0];
}

test("a current translation of each kind passes", async () => {
  const report = await check({
    ...SOURCES,
    [STRING_SET]: strings(),
    [TRANSLATED_DOCUMENT]: document(),
    [TRANSLATED_STRUCTURE]: structure(),
  });

  assert.deepEqual(report.errors, []);
  assert.deepEqual(states(report), {
    "src/components/Footer.strings.ts": "current",
    "content/docs/fusion/index.md": "current",
    "content/docs/fusion/structure.yaml": "current",
  });
});

test("a missing translation of each kind is listed and passes", async () => {
  const report = await check(SOURCES);

  assert.deepEqual(report.errors, []);
  assert.deepEqual(states(report), {
    "src/components/Footer.strings.ts": "missing",
    "content/docs/fusion/index.md": "missing",
    "content/docs/fusion/structure.yaml": "missing",
  });
});

test("a stale translation of each kind is listed and passes", async () => {
  const report = await check({
    ...SOURCES,
    [STRING_SET]: strings(undefined, "0000000000000000"),
    [TRANSLATED_DOCUMENT]: document({
      hash: 'sourceHash: "0000000000000000"',
    }),
    // A path the source does not have is ignored while the file is stale.
    [TRANSLATED_STRUCTURE]: structure(
      "title: 文档\nitems:\n  - path: removed\n    title: 已移除\n",
      'sourceHash: "0000000000000000"\n',
    ),
  });

  assert.deepEqual(report.errors, []);
  assert.deepEqual(states(report), {
    "src/components/Footer.strings.ts": "stale",
    "content/docs/fusion/index.md": "stale",
    "content/docs/fusion/structure.yaml": "stale",
  });
});

test("an orphaned translation of each kind fails", async () => {
  const { errors } = await check({
    "src/components/Gone.strings.zh-cn.ts": strings(),
    "content-zh-cn/docs/fusion/gone.md": document(),
    "content-zh-cn/docs/gone/structure.yaml": structure(),
    "content-zh-cn/GLOSSARY.md": "# Glossary\n",
  });

  assert.deepEqual(errors, [
    {
      file: "src/components/Gone.strings.zh-cn.ts",
      message:
        "Orphaned: src/components/Gone.strings.ts does not exist. Move the translation with its source or remove it.",
    },
    {
      file: "content-zh-cn/docs/fusion/gone.md",
      message:
        "Orphaned: content/docs/fusion/gone.md does not exist. Move the translation with its source (git mv in both trees) or remove it.",
    },
    {
      file: "content-zh-cn/docs/gone/structure.yaml",
      message:
        "Orphaned: content/docs/gone/structure.yaml does not exist. Move the translation with its source (git mv in both trees) or remove it.",
    },
  ]);
});

test("a string set without the hash line is malformed", async () => {
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings().replace(/^.*\n/, ""),
    }),
    {
      file: STRING_SET,
      message:
        "The first line is not `// sourceHash: <hash>`. npm run i18n:start writes it, never write it by hand.",
    },
  );
});

test("a string set that lacks a key of its source is malformed", async () => {
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: "标题",\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: {},\n',
      ),
    }),
    {
      file: STRING_SET,
      message:
        'Lacks the key "links.home" of its source. Run npm run i18n:sync -- src/components/Footer.strings.ts',
    },
  );
});

test("a string set with a key its source does not have is malformed", async () => {
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: "标题",\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页", blog: "博客" },\n',
      ),
    }),
    {
      file: STRING_SET,
      message:
        'Has the key "links.blog" that its source does not have. Run npm run i18n:sync -- src/components/Footer.strings.ts',
    },
  );
});

test("a string set with a value that is not a string is malformed", async () => {
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: 5,\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页" },\n',
      ),
    }),
    { file: STRING_SET, message: '"title" is not a string.' },
  );
});

test("a string that loses a placeholder or nests tags differently is malformed", async () => {
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: "标题",\n  terms: "参见<link>条款</link>。",\n  links: { home: "首页" },\n',
      ),
    }),
    {
      file: STRING_SET,
      message:
        '"terms": placeholders and tags differ from the source (</link> <link> {year}).',
    },
  );
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: "标题",\n  terms: "参见<link>{year} 年的条款</link>。",\n  links: { home: "首页" },\n',
      ),
    }),
    {
      file: STRING_SET,
      message: '"terms": tags are nested differently than in the source.',
    },
  );
});

test("a string set that cannot be loaded is malformed", async () => {
  const { file, message } = await problem({
    [STRING_SET]: strings('  title: "标题,\n'),
  });

  assert.equal(file, STRING_SET);
  assert.match(message, /^The string set cannot be loaded: /);
});

test("a file with the locale suffix that is not a string set is malformed", async () => {
  assert.deepEqual(
    await problem({
      "src/data/authors.ts": "export const AUTHORS = [];\n",
      "src/data/authors.zh-cn.ts": "export const AUTHORS = [];\n",
    }),
    {
      file: "src/data/authors.zh-cn.ts",
      message:
        "Only string sets carry the suffix .zh-cn.ts. A build of zh-cn would load this file in place of authors.ts.",
    },
  );
});

test("strings marked as untranslated are counted", async () => {
  const report = await check({
    ...SOURCES,
    [STRING_SET]: strings(
      '  title: "Title", // untranslated\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: {\n    home: "Home", // untranslated\n  },\n',
    ),
  });

  assert.deepEqual(report.errors, []);
  assert.equal(report.untranslated, 2);
});

test("a Markdown translation without a well-formed hash is malformed", async () => {
  assert.deepEqual(
    await problem({ [TRANSLATED_DOCUMENT]: document({ hash: "" }) }),
    {
      file: TRANSLATED_DOCUMENT,
      message:
        '"sourceHash" is missing. npm run i18n:start writes it, never write it by hand.',
    },
  );
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({ hash: "sourceHash: 1234567890123456" }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message:
        '"sourceHash" is 1234567890123456, not the 16-digit hash of the source. npm run i18n:start writes it, never write it by hand.',
    },
  );
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({ hash: 'sourceHash: "abc"' }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message:
        '"sourceHash" is "abc", not the 16-digit hash of the source. npm run i18n:start writes it, never write it by hand.',
    },
  );
});

test("a Markdown translation with a frontmatter key of the source is malformed", async () => {
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        frontmatter: "title: 标题\ntags:\n  - one",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message:
        'The frontmatter key "tags" is read from the English file. A translation carries only title, metaTitle, description and sourceHash.',
    },
  );
});

test("a Markdown translation with a frontmatter value of the wrong type is malformed", async () => {
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        frontmatter: "title: 标题\ndescription: 2026",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message: '"description" is not a non-empty string.',
    },
  );
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        frontmatter: 'title: 标题\nmetaTitle: ""',
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message: '"metaTitle" is not a non-empty string.',
    },
  );
});

test("a Markdown translation without the title of its source is malformed", async () => {
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({ frontmatter: 'description: "文本"' }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message: 'Lacks the "title" its source has.',
    },
  );
});

test("a scaffold nobody touched is malformed, whatever its heading ids", async () => {
  const body = DOCUMENT.slice(DOCUMENT.indexOf("Intro"));
  const expected = {
    file: TRANSLATED_DOCUMENT,
    message: "The body is the English body. Translate it or remove the file.",
  };

  assert.deepEqual(
    await problem({ [TRANSLATED_DOCUMENT]: document({ body }) }),
    expected,
  );
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        body: body.replace("{/* #setup */}", "{/* #setup #install */}"),
      }),
    }),
    expected,
  );
});

test("a translation of a document without a body is not a scaffold", async () => {
  const source = "---\ntitle: Video\n---\n";
  const report = await check({
    "content/videos/2026-01-01-video.md": source,
    "content-zh-cn/videos/2026-01-01-video.md": `---\ntitle: 视频\nsourceHash: "${sourceHash(source)}"\n---\n`,
  });

  assert.deepEqual(report.errors, []);
});

test("a translated heading without an id or with a repeated id is malformed", async () => {
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n## 更多\n",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message:
        'The heading "更多" has no id. A translated heading ends with the id of its English heading, e.g. {/* #getting-started */}',
    },
  );
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n## 更多 {/* #setup */}\n",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message: 'The heading id "setup" is used twice',
    },
  );
});

test("a current translation without an anchor of its source is malformed", async () => {
  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use */}\n",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message:
        "Lacks the anchors #usage of its source. A translated heading ends with the marker of its English heading.",
    },
  );
});

test("a stale translation without an anchor of its source is listed with it", async () => {
  const report = await check({
    ...SOURCES,
    [TRANSLATED_DOCUMENT]: document({
      hash: 'sourceHash: "0000000000000000"',
      body: "# 安装 {/* #setup */}\n",
    }),
  });

  assert.deepEqual(report.errors, []);
  assert.deepEqual(
    report.translations.find(({ kind }) => kind === "document"),
    {
      kind: "document",
      source: "content/docs/fusion/index.md",
      translation: TRANSLATED_DOCUMENT,
      state: "stale",
      missingAnchors: ["use", "usage"],
    },
  );
  assert.deepEqual(
    formatReport(report, "zh-cn").filter((line) => line.includes("anchors")),
    ["  content/docs/fusion/index.md (lacks the anchors #use #usage)"],
  );
});

for (const [state, hash] of [
  ["current", (source) => sourceHash(source)],
  ["stale", () => "0000000000000000"],
]) {
  test(`an English heading without an id beside a ${state} translation fails`, async () => {
    const source = `${DOCUMENT}\n## Next steps\n\n## More\n`;
    const { errors } = await check({
      ...SOURCES,
      "content/docs/fusion/index.md": source,
      [TRANSLATED_DOCUMENT]: document({
        hash: `sourceHash: "${hash(source)}"`,
        body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n## 后续步骤 {/* #next-steps */}\n\n## 更多 {/* #more */}\n",
      }),
    });

    assert.deepEqual(errors, [
      {
        file: "content/docs/fusion/index.md",
        message:
          'Has a translation, and these headings have no id: "Next steps", "More". Run npm run i18n:pin -- content/docs/fusion/index.md',
      },
    ]);
  });
}

test("an English file without a translation needs no heading ids", async () => {
  const report = await check({
    "content/docs/fusion/index.md": "---\ntitle: Title\n---\n\n# Setup\n",
  });

  assert.deepEqual(report.errors, []);
});

test("a translation with a broken link or image names both trees", async () => {
  const hint =
    ". Paths are the same in both trees: repair this one in content/docs/fusion/index.md and in content-zh-cn/docs/fusion/index.md.";

  assert.deepEqual(
    await problem({
      [TRANSLATED_DOCUMENT]: document({
        body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n参见[指南](./guide.md)。\n",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message: `Broken markdown link "./guide.md" — file not found at content/docs/fusion/guide.md, and the redirects of /docs/fusion/guide in nginx/conf.d/redirects.conf do not lead to a page${hint}`,
    },
  );
  assert.deepEqual(
    await problem({
      "public/images/kept.png": "",
      [TRANSLATED_DOCUMENT]: document({
        body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n![截图](../../../public/images/kept.png)\n\n![截图](../../../public/images/gone.png)\n",
      }),
    }),
    {
      file: TRANSLATED_DOCUMENT,
      message: `Broken asset link "../../../public/images/gone.png" — file not found at public/images/gone.png${hint}`,
    },
  );
});

test("a translation that does not compile is reported once", async () => {
  const { file, message } = await problem({
    [TRANSLATED_DOCUMENT]: document({
      body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n<div>\n",
    }),
  });

  assert.equal(file, TRANSLATED_DOCUMENT);
  assert.match(message, /^Expected a closing tag for `<div>`/);
});

test("a structure.yaml translation without a hash or a title is malformed", async () => {
  assert.deepEqual(
    await problem({ [TRANSLATED_STRUCTURE]: structure(undefined, "") }),
    {
      file: TRANSLATED_STRUCTURE,
      message:
        '"sourceHash" is missing. npm run i18n:start writes it, never write it by hand.',
    },
  );
  assert.deepEqual(
    await problem({
      [TRANSLATED_STRUCTURE]: structure(
        'title: ""\nitems:\n  - path: index\n    title: 简介\n',
      ),
    }),
    {
      file: TRANSLATED_STRUCTURE,
      message: '"title" is not a non-empty string.',
    },
  );
});

test("a structure.yaml translation that is not a mapping lacks its hash and its title", async () => {
  const { errors } = await check({ ...SOURCES, [TRANSLATED_STRUCTURE]: "~\n" });

  assert.deepEqual(errors, [
    {
      file: TRANSLATED_STRUCTURE,
      message:
        '"sourceHash" is missing. npm run i18n:start writes it, never write it by hand.',
    },
    {
      file: TRANSLATED_STRUCTURE,
      message: '"title" is not a non-empty string.',
    },
  ]);
});

test("a structure.yaml translation that cannot be read is malformed", async () => {
  assert.deepEqual(await problem({ [TRANSLATED_STRUCTURE]: "" }), {
    file: TRANSLATED_STRUCTURE,
    message:
      "The file cannot be read: expected a document, but the input is empty",
  });
});

test("a current structure.yaml translation with a path its source lacks is malformed", async () => {
  assert.deepEqual(
    await problem({
      [TRANSLATED_STRUCTURE]: structure(
        "title: 文档\nitems:\n  - path: removed\n    title: 已移除\n",
      ),
    }),
    {
      file: TRANSLATED_STRUCTURE,
      message: 'Has the path "removed" that its source does not have.',
    },
  );
});

test("the sidebar takes the titles of a translated structure.yaml by path", () => {
  const source = {
    title: "Docs",
    items: [
      { path: "index", title: "Intro" },
      { path: "setup", title: "Setup" },
      { path: "cli", title: "CLI" },
    ],
  };

  assert.deepEqual(
    withTranslatedTitles(source, {
      sourceHash: "0000000000000000",
      title: "文档",
      items: [
        { path: "removed", title: "已移除" },
        { path: "setup", title: "安装" },
        { path: "cli", title: "" },
      ],
    }),
    {
      title: "文档",
      items: [
        { path: "index", title: "Intro" },
        { path: "setup", title: "安装" },
        { path: "cli", title: "CLI" },
      ],
    },
  );
  assert.deepEqual(withTranslatedTitles(source, { items: "none" }), source);
  assert.deepEqual(withTranslatedTitles({ title: "Docs" }, { title: "文档" }), {
    title: "文档",
  });
});

test("pages of TSX routes without a string set are listed", async () => {
  const page = "export default function Page() {\n  return null;\n}\n";
  const report = await check({
    "app/(content)/pricing/page.tsx": page,
    "app/(content)/help/page.tsx": page,
    "app/(content)/help/page.strings.ts": STRINGS,
    "app/(content)/legal/privacy-policy/page.tsx": page,
    "content/legal/privacy-policy.md": "---\ntitle: Privacy\n---\n",
    "app/(content)/platform/continuous-integration/page.tsx": page,
    "app/docs/[...slug]/page.tsx": page,
  });

  assert.deepEqual(report.errors, []);
  assert.deepEqual(report.pagesWithoutStrings, [
    "app/(content)/pricing/page.tsx",
    "app/docs/[...slug]/page.tsx",
  ]);
});

test("a share card that reads the title of a page with a string set fails", async () => {
  const card = (factory) =>
    `import * as page from "./page";\nexport default ${factory};\n`;
  const { errors } = await check({
    "app/pricing/page.tsx": "",
    "app/pricing/page.strings.ts": STRINGS,
    "app/pricing/opengraph-image.tsx": card("createPageShareCardImage(page)"),
    "app/help/page.tsx": "",
    "app/help/page.strings.ts": STRINGS,
    "app/help/opengraph-image.tsx": card('createSectionShareCardImage("Help")'),
    "app/videos/page.tsx": "",
    "app/videos/opengraph-image.tsx": card("createPageShareCardImage(page)"),
  });

  assert.deepEqual(errors, [
    {
      file: "app/pricing/opengraph-image.tsx",
      message:
        "Reads the title of ./page, which comes from a string set and is not English in every build. Name the English title with createSectionShareCardImage.",
    },
  ]);
});

test("the report lists what is stale, missing and malformed", async () => {
  const report = await check({
    ...SOURCES,
    [STRING_SET]: strings(undefined, "0000000000000000"),
    "content-zh-cn/docs/fusion/gone.md": document(),
  });

  assert.deepEqual(formatReport(report, "zh-cn"), [
    "[i18n] Translations for zh-cn",
    "  String sets:     0 current, 1 stale, 0 missing, 0 strings marked untranslated",
    "  Markdown files:  0 current, 0 stale, 1 missing",
    "  structure.yaml:  0 current, 0 stale, 1 missing",
    "  Pages without page.strings.ts: 0",
    "",
    "Stale: the source changed. The translation stays in use, npm run i18n:start -- <source> starts its update.",
    "  src/components/Footer.strings.ts",
    "",
    "Missing: English is shown.",
    "  content/docs/fusion/index.md",
    "  content/docs/fusion/structure.yaml",
    "",
    "Malformed or orphaned: a build must not use these.",
    "  content-zh-cn/docs/fusion/gone.md: Orphaned: content/docs/fusion/gone.md does not exist. Move the translation with its source (git mv in both trees) or remove it.",
  ]);
});

test("the translations in the repository are well formed", async () => {
  const report = await checkTranslations(WEBSITE_ROOT, "zh-cn");

  assert.deepEqual(report.errors, []);
});

test("reading time counts each Han character as a word", () => {
  assert.deepEqual(estimateReadingTime("one two three"), {
    minutes: 1,
    text: "1 min read",
    words: 3,
  });
  assert.deepEqual(estimateReadingTime("使用 Nitro CLI 创建工作区。"), {
    minutes: 1,
    text: "1 min read",
    words: 9,
  });
  assert.equal(estimateReadingTime("字".repeat(1200)).minutes, 3);
});

test("reading time does not count the id a heading carries", () => {
  assert.equal(
    estimateReadingTime("# Getting started {/* #getting-started #setup */}\n")
      .words,
    estimateReadingTime("# Getting started\n").words,
  );
});
