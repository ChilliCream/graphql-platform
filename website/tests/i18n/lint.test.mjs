import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { readGlossary } from "../../scripts/i18n/glossary.mjs";
import {
  formatFinding,
  lintFile,
  listTranslations,
  resolveTranslations,
} from "../../scripts/i18n/lint-translations.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);
const GLOSSARY = readGlossary(PROJECT_ROOT);
const HASH = "0123456789abcdef";
const DOCUMENT = "docs/nitro/page.md";
const STRING_SET = "src/components/Footer.strings.ts";

/** A project of its own with `files` by their paths. */
function project(files) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "i18n-lint-"));
  for (const [file, text] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), text);
  }
  return root;
}

/** A Markdown file with a frontmatter that passes and `body`. */
const document = (body, head = 'title: "标题"') =>
  `---\n${head}\nsourceHash: "${HASH}"\n---\n\n${body}\n`;

/**
 * The findings for a translated Markdown body, as `line: rule` with the
 * severity of a warning. The body starts on line 6 of its file.
 */
async function lintMarkdown(body, { english, head } = {}) {
  const root = project({
    [`content-zh-cn/${DOCUMENT}`]: document(body, head),
    ...(english === undefined
      ? {}
      : { [`content/${DOCUMENT}`]: document(english, 'title: "Title"') }),
  });
  const findings = await lintFile(`content-zh-cn/${DOCUMENT}`, {
    projectRoot: root,
    glossary: GLOSSARY,
  });
  return findings.map(
    ({ line, rule, severity }) =>
      `${line}: ${rule}${severity === "warning" ? " (warning)" : ""}`,
  );
}

/** The findings for the strings of a Chinese string set, see `lintMarkdown`. */
async function lintStrings(translated, english) {
  const translation = STRING_SET.replace(/\.ts$/, ".zh-cn.ts");
  const root = project({
    [translation]: `// sourceHash: ${HASH}\nimport type source from "./Footer.strings";\n\nexport default {\n${translated}} satisfies typeof source;\n`,
    ...(english === undefined
      ? {}
      : { [STRING_SET]: `export default {\n${english}};\n` }),
  });
  const findings = await lintFile(translation, {
    projectRoot: root,
    glossary: GLOSSARY,
  });
  return findings.map(
    ({ line, rule, severity }) =>
      `${line}: ${rule}${severity === "warning" ? " (warning)" : ""}`,
  );
}

test("a translation that follows the glossary has no finding", async () => {
  const findings = await lintMarkdown(
    [
      "# 参数 {/* #arguments */}",
      "",
      "使用 `nitro login` 命令登录，不到 5 分钟。参阅[全局选项](./global-options.md)，或前往 [DataLoader](./dataloader.md) 了解 .NET 10。",
      "",
      "“**我想了解 schema 系统。**”阅读子图（subgraph）的说明：延迟 10 ms，占比 50%，时间 10:30。",
      "",
      "## 什么是 Cookie？ {/* #what */}",
      "",
      "> [!NOTE]",
      "> 由 ChilliCream, Inc. 运营的网站，调用 f(x) 之后……",
    ].join("\n"),
  );

  assert.deepEqual(findings, []);
});

test("您 is a violation", async () => {
  assert.deepEqual(await lintMarkdown("您可以创建工作区。"), ["6: formal-you"]);
  assert.deepEqual(await lintMarkdown("你可以创建工作区。"), []);
});

test("the quotation marks are “” and ‘’", async () => {
  assert.deepEqual(await lintMarkdown("这是「引号」。"), [
    "6: quotation-marks",
  ]);
  assert.deepEqual(await lintMarkdown("这是『引号』。"), [
    "6: quotation-marks",
  ]);
  assert.deepEqual(await lintMarkdown('点击 "Save" 按钮。'), [
    "6: quotation-marks",
  ]);
  assert.deepEqual(await lintMarkdown("这是'引号'。"), ["6: quotation-marks"]);
  assert.deepEqual(await lintMarkdown("这是“引号”，里面是‘引号’。"), []);
  assert.deepEqual(await lintMarkdown("这是 Meta's 的 API。"), []);
});

test("a dash and a hyphen that stands for one are violations", async () => {
  assert.deepEqual(await lintMarkdown("这是一句话——带破折号。"), ["6: dash"]);
  assert.deepEqual(await lintMarkdown("Hot Chocolate - 一个服务器。"), [
    "6: dash",
  ]);
  assert.deepEqual(await lintMarkdown("周一–周五提供支持。"), ["6: dash"]);
  assert.deepEqual(
    await lintMarkdown(
      "这是一句话：带冒号。2020–2024 年，值为 -1，保留 3-5 天。",
    ),
    [],
  );
});

test("half-width punctuation in a Chinese sentence is a violation", async () => {
  for (const sentence of [
    "注意: 这是冒号。",
    "这是逗号, 这是下一句。",
    "这是分号;这是下一句。",
    "真的吗?",
    "是的!",
    "这是一句话.",
    "使用 Nitro CLI, 然后继续。",
    "子图(subgraph)是一个服务。",
    "子图 (subgraph) 是一个服务。",
    "Nitro (CLI) 是一个工具。",
    "(可选) 参数。",
  ]) {
    assert.deepEqual(
      await lintMarkdown(sentence),
      ["6: half-width-punctuation"],
      sentence,
    );
  }
  for (const sentence of [
    "注意：这是冒号。真的吗？是的！",
    "时间 10:30，比例 16:9，版本 16.6.0。",
    "由 ChilliCream, Inc. 运营，调用 f(x) 和 item(s) 之后（正确）。",
    "Since: 16.6.0, Nitro: 10.3.0",
  ]) {
    assert.deepEqual(await lintMarkdown(sentence), [], sentence);
  }
});

test("half-width punctuation that ends Latin text is a warning", async () => {
  assert.deepEqual(await lintMarkdown("输出 Hello World! 之后继续。"), [
    "6: latin-punctuation (warning)",
  ]);
  assert.deepEqual(await lintMarkdown("公司名称：ChilliCream Inc."), [
    "6: latin-punctuation (warning)",
  ]);
  assert.deepEqual(await lintMarkdown("# 什么是 GraphQL? {/* #what */}"), [
    "6: latin-punctuation (warning)",
  ]);
  assert.deepEqual(await lintMarkdown("# 什么是 GraphQL？ {/* #what */}"), []);
});

test("Chinese and Latin text or digits are one space apart", async () => {
  for (const sentence of [
    "使用Nitro 创建工作区。",
    "使用 Nitro创建工作区。",
    "不到5 分钟。",
    "使用 `nitro login`命令。",
    "参阅[全局选项](./a.md)和[DataLoader](./b.md) 了解。",
    "**Nitro**是一个平台。",
    "使用.NET 10。",
    "每月$20。",
  ]) {
    assert.deepEqual(
      await lintMarkdown(sentence),
      ["6: chinese-latin-space"],
      sentence,
    );
  }
  assert.deepEqual(
    await lintMarkdown(
      "使用 Nitro CLI 创建工作区，每月 $20，使用 .NET 10 和 `--api-key`。",
    ),
    [],
  );
});

test("no space stands next to full-width punctuation", async () => {
  assert.deepEqual(await lintMarkdown("这是逗号 ，这是下一句。"), [
    "6: punctuation-space",
  ]);
  assert.deepEqual(await lintMarkdown("这是句号。 这是下一句。"), [
    "6: punctuation-space",
  ]);
  assert.deepEqual(await lintMarkdown("点击 “保存” 按钮。"), [
    "6: punctuation-space",
  ]);
  assert.deepEqual(
    await lintMarkdown("这是句号。\n这是下一行，点击“保存”按钮。"),
    [],
  );
});

test("a digit and its unit are one space apart, and % has none", async () => {
  assert.deepEqual(await lintMarkdown("延迟为 10ms。"), ["6: unit-space"]);
  assert.deepEqual(await lintMarkdown("大小为 20MB。"), ["6: unit-space"]);
  assert.deepEqual(await lintMarkdown("占比 50 %。"), ["6: unit-space"]);
  assert.deepEqual(
    await lintMarkdown("延迟 10 ms，大小 20 MB，占比 50%。"),
    [],
  );
});

test("an ellipsis in a sentence is ……", async () => {
  assert.deepEqual(await lintMarkdown("等等...还有别的。"), ["6: ellipsis"]);
  assert.deepEqual(await lintMarkdown("等等。。。"), ["6: ellipsis"]);
  assert.deepEqual(await lintMarkdown("等等…还有别的。"), ["6: ellipsis"]);
  assert.deepEqual(await lintMarkdown("等等……还有别的。"), []);
  assert.deepEqual(await lintStrings('  placeholder: "搜索文档…",\n'), []);
});

test("bold text that Markdown does not read is a violation", async () => {
  assert.deepEqual(await lintMarkdown("**网络开销：**相互依赖的请求。"), [
    "6: bold-marker",
  ]);
  assert.deepEqual(await lintMarkdown("**网络开销**：相互依赖的请求。"), []);
});

test("a heading has no punctuation at its end, except ？", async () => {
  assert.deepEqual(await lintMarkdown("# 安装。 {/* #install */}"), [
    "6: heading-punctuation",
  ]);
  assert.deepEqual(await lintMarkdown("## 安装： {/* #install */}"), [
    "6: heading-punctuation",
  ]);
  assert.deepEqual(await lintMarkdown("# 如何安装？ {/* #install */}"), []);
  assert.deepEqual(await lintMarkdown("# 安装 Node.js {/* #install */}"), []);
});

test("schema has no plural and is lower case inside a sentence", async () => {
  assert.deepEqual(await lintMarkdown("组合多个 schemas。"), [
    "6: schema-form",
  ]);
  assert.deepEqual(await lintMarkdown("这是一个 Schema 的定义。"), [
    "6: schema-form (warning)",
  ]);
  assert.deepEqual(
    await lintMarkdown(
      "Schema 始终贴近你的代码。组合多个 schema，参阅 GraphQL Composite Schemas 规范和 **Schema Registry** 页面。",
    ),
    [],
  );
});

test("a frontmatter value stands in double quotes", async () => {
  assert.deepEqual(await lintMarkdown("正文。", { head: "title: 标题" }), [
    "2: frontmatter-quotes",
  ]);
  assert.deepEqual(
    await lintMarkdown("正文。", {
      head: 'title: "标题"\ndescription: 这是一句描述。',
    }),
    ["3: frontmatter-quotes"],
  );
  assert.deepEqual(
    await lintMarkdown("正文。", {
      head: 'title: "标题"\nmetaTitle: "标题：Nitro"\ndescription: "这是一句描述。"',
    }),
    [],
  );
});

test("a description ends with 。", async () => {
  assert.deepEqual(
    await lintMarkdown("正文。", {
      head: 'title: "标题"\ndescription: "这是一句描述"',
    }),
    ["3: description-period"],
  );
  assert.deepEqual(
    await lintMarkdown("正文。", {
      head: 'title: "标题"\ndescription: "使用 `nitro login` 登录。"',
    }),
    [],
  );
});

test("the rules apply to the values of the frontmatter", async () => {
  assert.deepEqual(
    await lintMarkdown("正文。", {
      head: 'title: "您的工作区"\ndescription: "使用Nitro。"',
    }),
    ["2: formal-you", "3: chinese-latin-space"],
  );
});

test("an admonition has no label of its own", async () => {
  assert.deepEqual(await lintMarkdown("> [!NOTE]\n> 备注：不要写标签。"), [
    "7: admonition-label",
  ]);
  assert.deepEqual(await lintMarkdown("> [!WARNING]\n> 警告: 不要写标签。"), [
    "7: admonition-label",
    "7: half-width-punctuation",
  ]);
  assert.deepEqual(
    await lintMarkdown(
      "> [!NOTE]\n> 备注功能由网站渲染。\n\n> 备注：普通引用。",
    ),
    [],
  );
});

test("what is never translated is not checked", async () => {
  const findings = await lintMarkdown(
    [
      "# 参数 {/* #arguments */}",
      "",
      "```csharp",
      '// 您好, "引号"——代码(不检查)使用Nitro...',
      "```",
      "",
      "运行 `您好,(代码)——使用Nitro...` 命令。",
      "",
      "参阅[链接](./您好,page.md#a(b))和![图片](../../../public/images/您好,a(b).png)。",
      "",
      '<PackageInstallation packageName="您好,(属性)——使用Nitro" />',
      "",
      "<Tabs>",
      '<Tab title="您好,标题">',
      "",
      "内容。",
      "",
      "</Tab>",
      "</Tabs>",
      "",
      "> [!NOTE]",
      "> 正文。",
      "",
      "[链接]: https://example.com/您好,(a)",
    ].join("\n"),
  );

  assert.deepEqual(findings, []);
});

test("a line break and an element without text separate the text around them", async () => {
  assert.deepEqual(
    await lintMarkdown(
      "| 说明 |\n| --- |\n| 第一行<br />Second 行<Icon />Third |",
    ),
    [],
  );
});

test("a file that is no Markdown is one violation", async () => {
  assert.deepEqual(await lintMarkdown("<Tabs>\n\n未闭合的标签。"), [
    "1: markdown",
  ]);
});

test("the alternative text of an image and the text of a link are checked", async () => {
  assert.deepEqual(await lintMarkdown("![您的截图](../../a.png)"), [
    "6: formal-you",
  ]);
  assert.deepEqual(await lintMarkdown("参阅[您的选项](./a.md)。"), [
    "6: formal-you",
  ]);
});

test("the strings of a string set are checked by their lines", async () => {
  assert.deepEqual(
    await lintStrings(
      '  title: "您的工作区",\n  links: {\n    home: "返回Nitro 首页",\n  },\n',
    ),
    ["5: formal-you", "7: chinese-latin-space"],
  );
});

test("placeholders, tags and untranslated strings of a string set are not checked", async () => {
  const findings = await lintStrings(
    [
      '  notice: "本页面尚未翻译。<link>查看英文页面</link><br/>由{author}于{date}更新",',
      '  stars: "{count} 人已在 GitHub 上点 Star",',
      '  rights: "© {year} ChilliCream, Inc. ・ 保留所有权利",',
      '  pending: "您好, this is still English", // untranslated',
      "",
    ].join("\n"),
  );

  assert.deepEqual(findings, []);
});

test("the titles of a structure.yaml are checked", async () => {
  const root = project({
    "content-zh-cn/docs/nitro/structure.yaml": `sourceHash: "${HASH}"\ntitle: Nitro\nitems:\n  - path: index\n    title: 您的简介\n  - path: apis\n    title: "API"\n`,
  });

  const findings = await lintFile("content-zh-cn/docs/nitro/structure.yaml", {
    projectRoot: root,
    glossary: GLOSSARY,
  });

  assert.deepEqual(
    findings.map(({ line, rule }) => `${line}: ${rule}`),
    ["5: formal-you"],
  );
});

test("a banned rendering is a warning where the source uses the term", async () => {
  assert.deepEqual(
    await lintMarkdown("这个模式描述了类型。新特性已发布。", {
      english: "The schema describes the types. A new feature shipped.",
    }),
    ["6: banned-rendering (warning)", "6: banned-rendering (warning)"],
  );
});

test("a banned rendering is no finding where it renders another term", async () => {
  assert.deepEqual(
    await lintMarkdown(
      "这个 schema 使用了仓储模式。`[QueryType]` 特性启用了新功能。语法解析器读取文档。",
      {
        english:
          "The schema uses the repository pattern. The `[QueryType]` attribute enables the new feature. The parser reads the document.",
      },
    ),
    [],
  );
  assert.deepEqual(
    await lintMarkdown("这种模式很常见。", {
      english: "This approach is common.",
    }),
    [],
  );
  // `architectural` has no row and derives from `architecture`.
  assert.deepEqual(
    await lintMarkdown("这个 schema 是一种架构选择。", {
      english: "The schema is an architectural choice.",
    }),
    [],
  );
});

test("a banned rendering of a string set is compared with its English set", async () => {
  assert.deepEqual(
    await lintStrings(
      '  title: "模式注册表",\n',
      '  title: "Schema registry",\n',
    ),
    ["5: banned-rendering (warning)"],
  );
  assert.deepEqual(
    await lintStrings(
      '  title: "部署模式",\n',
      '  title: "Deployment model",\n',
    ),
    [],
  );
});

test("an exclamation mark the source does not have is a warning", async () => {
  assert.deepEqual(
    await lintMarkdown("太棒了！", { english: "This is great." }),
    ["6: exclamation (warning)"],
  );
  assert.deepEqual(
    await lintMarkdown("太棒了！", { english: "This is great!" }),
    [],
  );
});

test("a finding is printed as file, line, rule and message", () => {
  const finding = {
    file: "content-zh-cn/docs/nitro/page.md",
    line: 6,
    rule: "formal-you",
    message: "Address the reader as 你, never 您.",
  };

  assert.equal(
    formatFinding({ ...finding, severity: "error" }),
    "content-zh-cn/docs/nitro/page.md:6: formal-you: Address the reader as 你, never 您.",
  );
  assert.equal(
    formatFinding({ ...finding, severity: "warning" }),
    "content-zh-cn/docs/nitro/page.md:6: warning: formal-you: Address the reader as 你, never 您.",
  );
});

test("the translations of a project are its documents, sidebars and string sets", () => {
  const root = project({
    "content-zh-cn/GLOSSARY.md": "",
    "content-zh-cn/docs/nitro/page.md": "",
    "content-zh-cn/docs/nitro/structure.yaml": "",
    "content/docs/nitro/page.md": "",
    "src/components/Footer.strings.ts": "",
    "src/components/Footer.strings.zh-cn.ts": "",
    "src/components/Header.strings.ts": "",
  });
  const all = [
    "content-zh-cn/docs/nitro/page.md",
    "content-zh-cn/docs/nitro/structure.yaml",
    "src/components/Footer.strings.zh-cn.ts",
  ];

  assert.deepEqual(listTranslations(root), all);
  assert.deepEqual(resolveTranslations([], root), all);
  assert.deepEqual(
    resolveTranslations([path.join(root, "content-zh-cn/docs")], root),
    all.slice(0, 2),
  );
  assert.deepEqual(
    resolveTranslations(
      [
        path.join(root, "content/docs/nitro/page.md"),
        path.join(root, "src/components/Footer.strings.ts"),
      ],
      root,
    ),
    [all[0], all[2]],
  );
  assert.throws(
    () =>
      resolveTranslations([path.join(root, "content-zh-cn/GLOSSARY.md")], root),
    /names no translation/,
  );
  assert.throws(
    () =>
      resolveTranslations(
        [path.join(root, "src/components/Header.strings.ts")],
        root,
      ),
    /names no translation/,
  );
});
