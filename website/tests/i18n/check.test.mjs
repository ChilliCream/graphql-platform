import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import {
  checkTranslations,
  formatReport,
  selectFiles,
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

/**
 * The source and a current translation of it that both end with `links`, so
 * the translation has the structure of its source.
 */
function linking(links) {
  const source = `---\ntitle: Title\n---\n\n# Setup {/* #setup */}\n\n## Use {/* #use #usage */}\n\n${links}\n`;
  return {
    "content/docs/fusion/index.md": source,
    [TRANSLATED_DOCUMENT]: document({
      frontmatter: "title: 标题",
      hash: `sourceHash: "${sourceHash(source)}"`,
      body: `# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n${links}\n`,
    }),
  };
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

const SYNC = " Run npm run i18n:sync -- src/components/Footer.strings.ts";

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
    {
      file: STRING_SET,
      message:
        '"title" is not a string literal. A value is a string or an object of strings. Use one key per item in place of an array.',
    },
  );
});

test("an English string set is a tree of string literals, with or without a translation", async () => {
  const errors = async (body) =>
    (await check({ "src/components/Hero.strings.ts": body })).errors;
  const file = "src/components/Hero.strings.ts";
  const rule =
    "A value is a string or an object of strings. Use one key per item in place of an array.";

  assert.deepEqual(
    await errors(
      'export default {\n  title: "Title",\n  "nav.home": { label: `Home` },\n};\n',
    ),
    [],
  );
  assert.deepEqual(
    await errors('export default {\n  items: ["One", "Two"],\n};\n'),
    [{ file, message: `"items" is an array. ${rule}` }],
  );
  assert.deepEqual(
    await errors(
      'export default {\n  nav: { count: 3, title: "Title" },\n};\n',
    ),
    [{ file, message: `"nav.count" is not a string literal. ${rule}` }],
  );
  assert.deepEqual(
    await errors(
      'const year = "2026";\nexport default {\n  title: `Since ${year}`,\n};\n',
    ),
    [
      {
        file,
        message:
          "A string set is one `export default { ... }` and nothing else: no other statement, and no import except the type of its source.",
      },
    ],
  );
  assert.deepEqual(
    await errors('const title = "Title";\nexport default { title };\n'),
    [
      {
        file,
        message:
          "A string set is one `export default { ... }` and nothing else: no other statement, and no import except the type of its source.",
      },
    ],
  );
  assert.deepEqual(await errors("export default { ...{} };\n"), [
    {
      file,
      message:
        "The string set has a member that is not a `key: value` property with a literal key.",
    },
  ]);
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
      message: `"terms": placeholders and tags differ from the source (</link> <link> {year}).${SYNC}`,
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
      message: `"terms": tags are nested differently than in the source.${SYNC}`,
    },
  );
});

test("a nested key and a key with a dot in its name are told apart", async () => {
  const source =
    'export default {\n  "links.home": "Home",\n  links: { blog: "Blog" },\n};\n';
  const translation = (body) =>
    `// sourceHash: ${sourceHash(source)}\nimport type source from "./Footer.strings";\n\nexport default {\n${body}} satisfies typeof source;\n`;
  const errors = async (body) =>
    (
      await check({
        "src/components/Footer.strings.ts": source,
        [STRING_SET]: translation(body),
      })
    ).errors.map(({ message }) => message);

  assert.deepEqual(
    await errors('  "links.home": "首页",\n  links: { blog: "博客" },\n'),
    [],
  );
  // Flattened, both sets would have the keys "links.home" and "links.blog".
  assert.deepEqual(
    await errors('  "links.blog": "博客",\n  links: { home: "首页" },\n'),
    [
      `Lacks the key "links.home" of its source.${SYNC}`,
      `Has the key "links.blog" that its source does not have.${SYNC}`,
      `Lacks the key "links.blog" of its source.${SYNC}`,
      `Has the key "links.home" that its source does not have.${SYNC}`,
    ],
  );
});

test("an object where the source has a string, and the reverse, is malformed", async () => {
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: {},\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页" },\n',
      ),
    }),
    { file: STRING_SET, message: `"title" is not a string.${SYNC}` },
  );
  assert.deepEqual(
    await problem({
      [STRING_SET]: strings(
        '  title: "标题",\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: "首页",\n',
      ),
    }),
    {
      file: STRING_SET,
      message: `"links" is not an object of strings, as it is in its source.${SYNC}`,
    },
  );
});

test("a string set that is not typed against its source is malformed", async () => {
  const body =
    '  title: "标题",\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页" },\n';
  const message =
    "Is not typed against its source with `satisfies typeof source`, so the type check does not cover it. Run npm run i18n:sync -- src/components/Footer.strings.ts";

  for (const untyped of [
    `// sourceHash: ${sourceHash(STRINGS)}\nexport default {\n${body}};\n`,
    `// sourceHash: ${sourceHash(STRINGS)}\nimport type source from "./Header.strings";\n\nexport default {\n${body}} satisfies typeof source;\n`,
    `// sourceHash: ${sourceHash(STRINGS)}\nimport type source from "./Footer.strings";\n\nexport default {\n${body}} as typeof source;\n`,
    // The syntax in a comment types nothing.
    `// sourceHash: ${sourceHash(STRINGS)}\n/*\nimport type source from "./Footer.strings";\n\nexport default {\n} satisfies typeof source;\n*/\nexport default {\n${body}};\n`,
  ]) {
    assert.deepEqual(await problem({ [STRING_SET]: untyped }), {
      file: STRING_SET,
      message,
    });
  }
});

test("a string set is typed against its source whatever its formatting", async () => {
  const empty = "export default {};\n";
  const report = await check({
    "src/components/Footer.strings.ts": STRINGS,
    "src/components/Empty.strings.ts": empty,
    "src/components/Empty.strings.zh-cn.ts": `// sourceHash: ${sourceHash(empty)}\nimport type source from "./Empty.strings";\n\nexport default {} satisfies typeof source;\n`,
    [STRING_SET]: `// sourceHash: ${sourceHash(STRINGS)}\nimport type english from './Footer.strings'\nexport default { title: "标题", terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页" } } satisfies typeof english\n`,
  });

  assert.deepEqual(report.errors, []);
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
        frontmatter: 'title: 标题\ndescription: "文本"\ntags:\n  - one',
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
        frontmatter: 'title: 标题\ndescription: "文本"\nmetaTitle: ""',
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

test("a current translation carries every translated key its source has", async () => {
  const source = DOCUMENT.replace(
    "title: Title",
    "title: Title\nmetaTitle: Meta",
  );
  const translation = (frontmatter, hash = sourceHash(source)) => ({
    "content/docs/fusion/index.md": source,
    [TRANSLATED_DOCUMENT]: document({
      frontmatter,
      hash: `sourceHash: "${hash}"`,
    }),
  });

  assert.deepEqual(
    (await check({ ...SOURCES, ...translation("title: 标题") })).errors,
    [
      {
        file: TRANSLATED_DOCUMENT,
        message: 'Lacks the "metaTitle" its source has.',
      },
      {
        file: TRANSLATED_DOCUMENT,
        message: 'Lacks the "description" its source has.',
      },
    ],
  );
  // English gained the keys after the translation was made.
  assert.deepEqual(
    (
      await check({
        ...SOURCES,
        ...translation("title: 标题", "0123456789abcdef"),
      })
    ).errors,
    [],
  );
});

test("a translation without a body of a document that has one is malformed", async () => {
  // Without headings no anchor is missing, so nothing else reports the file.
  const source = "---\ntitle: Article\n---\n\nText without a heading.\n";
  const translation = "content-zh-cn/comparison/article.md";

  assert.deepEqual(
    await problem({
      "content/comparison/article.md": source,
      [translation]: `---\ntitle: 文章\nsourceHash: "${sourceHash(source)}"\n---\n`,
    }),
    {
      file: translation,
      message:
        "The body is empty, and its source has one. Translate it or remove the file.",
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
      words: 5,
      untranslated: 0,
      missingAnchors: ["use", "usage"],
      lostAnchors: [],
    },
  );
  assert.deepEqual(
    formatReport(report, "zh-cn").filter((line) => line.includes("anchors")),
    ["  content/docs/fusion/index.md (lacks the anchors #use #usage)"],
  );
});

test("an id the English file lost is listed with its stale translation", async () => {
  // The marker of #use was removed and pinned again, and #usage was dropped.
  const source = DOCUMENT.replace("{/* #use #usage */}", "{/* #use-2 */}");
  const report = await check({
    ...SOURCES,
    "content/docs/fusion/index.md": source,
    [TRANSLATED_DOCUMENT]: document(),
  });

  assert.deepEqual(report.errors, []);
  const entry = report.translations.find(({ kind }) => kind === "document");
  assert.equal(entry.state, "stale");
  assert.deepEqual(entry.missingAnchors, ["use-2"]);
  assert.deepEqual(entry.lostAnchors, ["use", "usage"]);
  assert.deepEqual(
    formatReport(report, "zh-cn").filter((line) => line.includes("anchors")),
    [
      "  content/docs/fusion/index.md (lacks the anchors #use-2; still answers #use #usage, which the source does not have: an id the English page lost breaks the links to it, so restore it or keep it as an alias)",
    ],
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

test("a heading without text needs an id like every other heading", async () => {
  const translated = "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n";

  // In the translation: an empty heading and a heading that is an image.
  for (const heading of ["##", "## ![图](/images/a.png)"]) {
    assert.deepEqual(
      await problem({
        "public/images/a.png": "",
        [TRANSLATED_DOCUMENT]: document({ body: `${translated}${heading}\n` }),
      }),
      {
        file: TRANSLATED_DOCUMENT,
        message:
          "A heading without text has no id. A translated heading ends with the id of its English heading, e.g. {/* #getting-started */}",
      },
    );
  }

  // In the English file of a translation.
  const source = `${DOCUMENT}\n## ![Diagram](/images/a.png)\n`;
  assert.deepEqual(
    await problem({
      "public/images/a.png": "",
      "content/docs/fusion/index.md": source,
      [TRANSLATED_DOCUMENT]: document({
        hash: `sourceHash: "${sourceHash(source)}"`,
        body: `${translated}## ![图](/images/a.png) {/* #diagram */}\n`,
      }),
    }),
    {
      file: "content/docs/fusion/index.md",
      message:
        "Has a translation, and these headings have no id: a heading without text. Run npm run i18n:pin -- content/docs/fusion/index.md",
    },
  );
});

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

test("a fragment of a translated link names an anchor of the page it leads to", async () => {
  const guide =
    "---\ntitle: Guide\n---\n\n# Guide {/* #guide */}\n\n## Arguments {/* #arguments */}\n";
  const translatedGuide = (body, hash = sourceHash(guide)) =>
    `---\ntitle: 指南\nsourceHash: "${hash}"\n---\n\n${body}`;
  const hint =
    "Paths are the same in both trees: repair this one in content/docs/fusion/index.md and in content-zh-cn/docs/fusion/index.md.";
  const files = {
    "app/docs/[...slug]/page.tsx": "",
    "app/(content)/pricing/page.tsx": "",
    "content/docs/fusion/guide.md": guide,
  };

  // An id, an alias, an anchor of a document without a translation, and what
  // nothing can check: a TSX page and another site.
  assert.deepEqual(
    (
      await check({
        ...SOURCES,
        ...files,
        ...linking(
          "[a](#use) [b](#usage) [c](./guide.md#arguments) [d](/pricing#plans) [e](https://example.com/#x) [f][ref] [g](https://chillicream.com/docs/fusion/guide#arguments)\n\n[ref]: ./guide.md#guide",
        ),
      })
    ).errors,
    [],
  );
  assert.deepEqual(
    (
      await check({
        ...SOURCES,
        ...files,
        "content-zh-cn/docs/fusion/guide.md": translatedGuide(
          "# 指南 {/* #guide */}\n\n## 参数 {/* #arguments */}\n",
        ),
        // The English file has no such link, so only the translation fails.
        [TRANSLATED_DOCUMENT]: document({
          body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n[a](#uses) [b](./guide.md#argument) [c](./guide.md#arguments) [d](https://chillicream.com/docs/fusion/guide#made-up)\n",
        }),
      })
    ).errors,
    [
      {
        file: TRANSLATED_DOCUMENT,
        message: `The link "#uses" names the anchor #uses, which the page of content/docs/fusion/index.md does not have. ${hint}`,
      },
      {
        file: TRANSLATED_DOCUMENT,
        message: `The link "./guide.md#argument" names the anchor #argument, which the page of content/docs/fusion/guide.md does not have. ${hint}`,
      },
      {
        file: TRANSLATED_DOCUMENT,
        message: `The link "https://chillicream.com/docs/fusion/guide#made-up" names the anchor #made-up, which the page of content/docs/fusion/guide.md does not have. ${hint}`,
      },
    ],
  );
});

test("a link of an English document names an anchor of the English page, with or without a translation", async () => {
  const guide = (links) =>
    `---\ntitle: Guide\n---\n\n# Guide {/* #guide */}\n\n## OAuth 2.0\n\n${links}\n`;
  const errors = async (links) =>
    (
      await check({
        ...SOURCES,
        "app/docs/[...slug]/page.tsx": "",
        "app/(content)/pricing/page.tsx": "",
        "content/docs/fusion/guide.md": guide(links),
      })
    ).errors;

  // Its own anchors, those of another document, and what nothing can check.
  assert.deepEqual(
    await errors(
      "[a](#oauth-2-0) [b](./index.md#usage) [c](/pricing#plans) [d](https://example.com/#x)",
    ),
    [],
  );
  assert.deepEqual(await errors("[a](#oauth-20) [b](./index.md#gone)"), [
    {
      file: "content/docs/fusion/guide.md",
      message:
        'The link "#oauth-20" names the anchor #oauth-20, which content/docs/fusion/guide.md does not have.',
    },
    {
      file: "content/docs/fusion/guide.md",
      message:
        'The link "./index.md#gone" names the anchor #gone, which content/docs/fusion/index.md does not have.',
    },
  ]);
});

test("the fragment of an absolute link is checked at the page nginx redirects to", async () => {
  const files = {
    ...SOURCES,
    "app/docs/[...slug]/page.tsx": "",
    "content/docs/fusion/guide.md":
      "---\ntitle: Guide\n---\n\n# Guide {/* #guide */}\n\n## Arguments {/* #arguments */}\n",
    "nginx/conf.d/redirects.conf":
      "rewrite ^/docs/fusion/old/?$ /docs/fusion/guide permanent;\n" +
      "rewrite ^/docs/fusion/args/?$ /docs/fusion/guide#arguments permanent;\n",
  };

  // A fragment of the redirect replaces the one of the link.
  assert.deepEqual(
    (
      await check({
        ...files,
        ...linking(
          "[a](https://chillicream.com/docs/fusion/old#arguments) [b](https://chillicream.com/docs/fusion/args#made-up)",
        ),
      })
    ).errors,
    [],
  );
  assert.deepEqual(
    (
      await check({
        ...files,
        [TRANSLATED_DOCUMENT]: document({
          body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n[a](https://chillicream.com/docs/fusion/old#made-up)\n",
        }),
      })
    ).errors,
    [
      {
        file: TRANSLATED_DOCUMENT,
        message:
          'The link "https://chillicream.com/docs/fusion/old#made-up" names the anchor #made-up, which the page of content/docs/fusion/guide.md does not have. Paths are the same in both trees: repair this one in content/docs/fusion/index.md and in content-zh-cn/docs/fusion/index.md.',
      },
    ],
  );
});

test("a fragment is checked against the page that is rendered, and a stale target only warns", async () => {
  const guide =
    "---\ntitle: Guide\n---\n\n# Guide {/* #guide */}\n\n## Options {/* #options */}\n";
  const report = await check({
    ...SOURCES,
    "app/docs/[...slug]/page.tsx": "",
    "content/docs/fusion/guide.md": guide,
    // The translation was made before the source gained #options and lost
    // #arguments, which it keeps. It is the page a Chinese reader gets.
    "content-zh-cn/docs/fusion/guide.md":
      '---\ntitle: 指南\nsourceHash: "0123456789abcdef"\n---\n\n# 指南 {/* #guide */}\n\n## 参数 {/* #arguments */}\n',
    // Stale as well: its source cannot link to an anchor English lost.
    [TRANSLATED_DOCUMENT]: document({
      hash: 'sourceHash: "0000000000000000"',
      body: "# 安装 {/* #setup */}\n\n## 使用 {/* #use #usage */}\n\n[a](./guide.md#options) [b](./guide.md#arguments)\n",
    }),
  });
  const warning = {
    file: TRANSLATED_DOCUMENT,
    message:
      'The link "./guide.md#options" names the anchor #options, which the stale translation of content/docs/fusion/guide.md does not have yet. The link opens that page at its top until the translation is updated.',
  };

  assert.deepEqual(report.errors, []);
  assert.deepEqual(report.warnings, [warning]);
  assert.deepEqual(
    report.translations.find(
      ({ source }) => source === "content/docs/fusion/guide.md",
    ).missingAnchors,
    ["options"],
  );
  assert.deepEqual(formatReport(report, "zh-cn").slice(-3), [
    "",
    "Broken links: the translation they lead to is stale. Both stay in use.",
    `  ${warning.file}: ${warning.message}`,
  ]);
});

test("a fragment of a stale translation to a section of its own that it lacks only warns", async () => {
  const report = await check({
    ...SOURCES,
    [TRANSLATED_DOCUMENT]: document({
      hash: 'sourceHash: "0000000000000000"',
      body: "# 安装 {/* #setup */}\n\n[a](#use) [b](#gone)\n",
    }),
  });
  const hint =
    "Paths are the same in both trees: repair this one in content/docs/fusion/index.md and in content-zh-cn/docs/fusion/index.md.";

  assert.deepEqual(report.warnings, [
    {
      file: TRANSLATED_DOCUMENT,
      message:
        'The link "#use" names the anchor #use, which the stale translation of content/docs/fusion/index.md does not have yet. The link opens that page at its top until the translation is updated.',
    },
  ]);
  assert.deepEqual(report.errors, [
    {
      file: TRANSLATED_DOCUMENT,
      message: `The link "#gone" names the anchor #gone, which the page of content/docs/fusion/index.md does not have. ${hint}`,
    },
  ]);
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

test("a structure.yaml translation with items of the wrong shape is malformed, also when stale", async () => {
  const stale = 'sourceHash: "0123456789abcdef"\n';
  const errors = async (body, hash) =>
    (
      await check({ ...SOURCES, [TRANSLATED_STRUCTURE]: structure(body, hash) })
    ).errors.map(({ message }) => message);

  for (const hash of [undefined, stale]) {
    assert.deepEqual(
      await errors("title: 文档\nitems:\n  index: 简介\n", hash),
      ['"items" is not a list.'],
    );
    assert.deepEqual(
      await errors(
        "title: 文档\nitems:\n  - path: index\n    title: 2026\n  - title: 安装\n  - 简介\n",
        hash,
      ),
      [
        'Item 1 needs a "path" and a "title" that are non-empty strings.',
        'Item 2 needs a "path" and a "title" that are non-empty strings.',
        'Item 3 needs a "path" and a "title" that are non-empty strings.',
      ],
    );
    assert.deepEqual(
      await errors(
        "title: 文档\nitems:\n  - path: index\n    title: 简介\n  - path: index\n    title: 概述\n",
        hash,
      ),
      ['Lists the path "index" twice.'],
    );
  }
  // A stale translation may still list a path its source no longer has.
  assert.deepEqual(
    await errors(
      "title: 文档\nitems:\n  - path: removed\n    title: 已移除\n",
      stale,
    ),
    [],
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
    // A page with a dynamic segment counts for its archive pages, and not
    // for the documents and the 404 documents it renders.
    "app/docs/[...slug]/page.tsx": page,
    "app/videos/[slug]/page.tsx": page,
    "app/comparison/[...slug]/page.tsx": page,
    "content/comparison/one.md": "---\ntitle: One\n---\n",
    "app/blog/[...slug]/page.tsx": page,
    ...Object.fromEntries(
      Array.from({ length: 10 }, (_, index) => [
        `content/blog/2024-01-${index + 10}-post.md`,
        "---\ntitle: Post\n---\n",
      ]),
    ),
  });

  assert.deepEqual(report.errors, []);
  assert.deepEqual(report.pagesWithoutStrings, [
    "app/(content)/pricing/page.tsx",
    "app/blog/[...slug]/page.tsx",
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
        'Reads the title of ./page, which comes from a string set and is not English in every build. Import the English file with its extension (import strings from "./page.strings.ts") and pass its title to createSectionShareCardImage.',
    },
  ]);
});

test("a share card reads a string set from the English file", async () => {
  const card = (specifier) =>
    `import strings from "${specifier}";\nexport default createSectionShareCardImage(strings.title);\n`;
  const { errors } = await check({
    "app/pricing/page.tsx": "",
    "app/pricing/page.strings.ts": STRINGS,
    "app/pricing/opengraph-image.tsx": card("./page.strings"),
    "app/help/page.tsx": "",
    "app/help/page.strings.ts": STRINGS,
    "app/help/opengraph-image.tsx": card("./page.strings.ts"),
  });

  assert.deepEqual(errors, [
    {
      file: "app/pricing/opengraph-image.tsx",
      message:
        'Imports "./page.strings", which is the translation in a build of another locale, and the share-card fonts have no glyphs for it. Import the English file with its extension: "./page.strings.ts".',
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

test("a scaffold of a page's string set that nobody touched is malformed", async () => {
  const scaffold = (hash) =>
    strings(
      '  title: "Title", // untranslated\n  terms: "See the <link>terms</link> of {year}.", // untranslated\n  links: { home: "Home" }, // untranslated\n',
      hash,
    ).replace("./Footer.strings", "./page.strings");
  const page = "app/(content)/pricing/page.strings.zh-cn.ts";
  const source = { "app/(content)/pricing/page.strings.ts": STRINGS };

  assert.deepEqual(await problem({ ...source, [page]: scaffold() }), {
    file: page,
    message:
      "Every string is still marked `// untranslated`, and this file states that the routes of its page are translated. Translate it or remove the file.",
  });
  // A stale one was marked by i18n:sync for an English change, and the set
  // of a component decides no status.
  const { errors } = await check({
    ...SOURCES,
    ...source,
    [page]: scaffold("0000000000000000"),
    [STRING_SET]: scaffold().replace("./page.strings", "./Footer.strings"),
  });
  assert.deepEqual(errors, []);
});

test("a current translation keeps the structure of its source", async () => {
  const body = (text) =>
    [
      text.intro,
      "# Setup {/* #setup */}".replace("Setup", text.setup),
      "> [!NOTE]\n> " + text.note,
      '```bash title="Install"\nnpm install # ' + text.comment + "\n```",
      "- " + text.one + "\n- " + text.two,
      "| A | B |\n| - | - |\n| 1 | 2 |",
      '<Video id="' + text.video + '" />',
      "## Use {/* #use */}".replace("Use", text.use),
      "[" +
        text.link +
        "](" +
        text.target +
        ") ![" +
        text.link +
        "](/images/a.png)",
    ].join("\n\n") + "\n";
  const english = {
    intro: "Intro",
    setup: "Setup",
    note: "Note",
    comment: "all",
    one: "One",
    two: "Two",
    video: "abc",
    use: "Use",
    link: "Guide",
    target: "https://example.com/guide",
  };
  const chinese = {
    ...english,
    intro: "简介",
    setup: "安装",
    note: "注意",
    one: "一",
    two: "二",
    use: "使用",
    link: "指南",
  };
  const source = `---\ntitle: Title\n---\n\n${body(english)}`;
  const errors = async (translated, hash = sourceHash(source)) =>
    (
      await check({
        "public/images/a.png": "",
        "content/docs/fusion/index.md": source,
        [TRANSLATED_DOCUMENT]: document({
          frontmatter: "title: 标题",
          hash: `sourceHash: "${hash}"`,
          body: translated,
        }),
      })
    ).errors.map(({ message }) => message);
  const kept =
    " A translation keeps the paragraphs, headings, list items, tables, admonitions, components and code blocks of its source in their order.";

  assert.deepEqual(await errors(body(chinese)), []);
  // A summary: the list lost an item and the table is gone.
  assert.deepEqual(await errors(body(chinese).replace("- 一\n", "")), [
    `Block 6 is a list of 1 item(s) (line 17), where its source has a list of 2 item(s) (line 16).${kept}`,
  ]);
  assert.deepEqual(
    await errors(body(chinese).replace("> [!NOTE]", "> [!TIP]")),
    [
      `Block 3 is an admonition [!TIP] (line 10), where its source has an admonition [!NOTE] (line 9).${kept}`,
    ],
  );
  assert.deepEqual(await errors(`${body(chinese)}\n补充说明\n`), [
    `Block 13 is a paragraph (line 30), where its source has nothing.${kept}`,
  ]);
  assert.deepEqual(await errors(body({ ...chinese, comment: "全部" })), [
    "The code block at line 13 differs from the one at line 12 of its source. Code is not translated: copy the block as it is, with its info string, comments and output.",
  ]);
  assert.deepEqual(
    await errors(
      body({
        ...chinese,
        target: "https://example.com/zh/guide",
        video: "xyz",
      }),
    ),
    [
      "Does not have the link targets and image paths of its source: lacks https://example.com/guide, has https://example.com/zh/guide in addition. They are kept as they are written in the source.",
      'Does not have the MDX components of its source: lacks <Video id="abc">, has <Video id="xyz"> in addition. They are kept as they are written in the source.',
    ],
  );
  assert.deepEqual(
    await errors(
      body(chinese)
        .replace("{/* #setup */}", "{/* #use */}")
        .replace("使用 {/* #use */}", "使用 {/* #setup */}"),
    ),
    [
      'Heading 1 ("安装") carries #use, where its source has #setup ("Setup"). An id stays on its section.',
    ],
  );
  // A stale translation is behind its source and is not compared.
  assert.deepEqual(
    await errors("简介\n\n# 安装 {/* #setup */}\n", "0000000000000000"),
    [],
  );
});

test("the report of chosen files covers those files and their translations", async () => {
  const whole = await check({
    ...SOURCES,
    [STRING_SET]: strings('  title: "标题",\n', sourceHash(STRINGS)),
    [TRANSLATED_DOCUMENT]: document({ body: DOCUMENT.split("---\n\n")[1] }),
    "app/(content)/pricing/page.tsx": "",
  });
  assert.equal(whole.errors.length, 3);

  // A translation stands for its source, and a file that is neither is named.
  const { report, unknown } = selectFiles(whole, [
    TRANSLATED_DOCUMENT,
    "content/docs/fusion/structure.yaml",
    "README.md",
  ]);
  assert.deepEqual(unknown, ["README.md"]);
  assert.deepEqual(states(report), {
    "content/docs/fusion/index.md": "current",
    "content/docs/fusion/structure.yaml": "missing",
  });
  assert.deepEqual(report.errors, [
    {
      file: TRANSLATED_DOCUMENT,
      message: "The body is the English body. Translate it or remove the file.",
    },
  ]);
  assert.deepEqual(
    formatReport(report, "zh-cn", { scoped: true }).slice(0, 4),
    [
      "[i18n] Translations for zh-cn, 2 file(s)",
      "  String sets:     0 current, 0 stale, 0 missing, 0 strings marked untranslated",
      "  Markdown files:  1 current, 0 stale, 0 missing",
      "  structure.yaml:  0 current, 0 stale, 1 missing",
    ],
  );
});

test("each source is listed with the number of words a translator reads", async () => {
  const report = await check({
    ...SOURCES,
    "content/docs/fusion/index.md": `${DOCUMENT}\n\`\`\`bash\nnpm install everything\n\`\`\`\n`,
    [STRING_SET]: strings(
      '  title: "Title", // untranslated\n  terms: "参见 {year} 年的<link>条款</link>。",\n  links: { home: "首页" },\n',
    ),
  });

  assert.deepEqual(
    report.translations.map(({ source, words, untranslated }) => [
      source,
      words,
      untranslated,
    ]),
    [
      // Title, "See the terms of" and "Home", without the placeholder.
      ["src/components/Footer.strings.ts", 6, 1],
      // The body without its code block and its heading ids.
      ["content/docs/fusion/index.md", 5, 0],
      // The title of the directory and of its two items.
      ["content/docs/fusion/structure.yaml", 3, 0],
    ],
  );
});
