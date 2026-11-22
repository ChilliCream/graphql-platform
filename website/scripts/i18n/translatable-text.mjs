// The text of a Markdown file, a `structure.yaml` and a string set that a
// translator writes, as blocks, with everything that is never translated
// marked: code, link targets, MDX syntax, placeholders and tags. The lint
// and the term collection read translations and sources through it.
import matter from "gray-matter";
import { serialize } from "next-mdx-remote/serialize";
import remarkGfm from "remark-gfm";
import ts from "typescript";
import { HTML_COMMENT } from "../../src/remark/htmlComments.mjs";
import { splitFrontmatter } from "./headings.mjs";

/**
 * @typedef {object} TextBlock A paragraph, a heading, a table cell, an
 *   alternative text, a frontmatter value or a UI string.
 * @property {"paragraph" | "heading" | "cell" | "alt" | "title" | "description" | "string"} kind
 * @property {string} text The text as a reader sees it, without syntax.
 * @property {string} kinds The kind of each character of `text`: `t` for
 *   text a translator writes, `c` for code and other text that stays as it
 *   is, `o` for a placeholder or an element whose text is not known.
 * @property {number[]} lines The line of each character in its file.
 * @property {string | null} admonition The keyword of the admonition the
 *   block opens (`NOTE`), or `null`.
 */

export const TEXT = "t";
export const CODE = "c";
export const OPAQUE = "o";

/** Stands for a placeholder or an element in the text of a block. */
export const OBJECT = "\uFFFC";
const ADMONITION = /^\[!([A-Z]+)\][ \t]*\n?/;
const HIGHLIGHT_PREFIX = /^#!\S+\s+/;
const CODE_SPAN = /`[^`\n]+`/g;
const RICH_TOKEN = /\{(\w+)\}|<(\/?)(\w+)(\/?)>/g;

/** Collects the characters of one block. */
class BlockBuilder {
  text = "";
  kinds = "";
  /** @type {number[]} */
  lines = [];
  /** @type {string | null} */
  admonition = null;

  /**
   * @param {TextBlock["kind"]} kind
   */
  constructor(kind) {
    this.kind = kind;
  }

  /**
   * @param {string} value
   * @param {string} kind
   * @param {number} line Line of the first character.
   */
  add(value, kind, line) {
    for (const character of value) {
      this.text += character;
      this.kinds += kind.repeat(character.length);
      for (let unit = 0; unit < character.length; unit++) {
        this.lines.push(line);
      }
      if (character === "\n") {
        line++;
      }
    }
  }

  /** @returns {TextBlock} */
  build() {
    const { kind, text, kinds, lines, admonition } = this;
    return { kind, text, kinds, lines, admonition };
  }
}

/**
 * A string that is no Markdown as a block: a frontmatter value, a title of
 * a `structure.yaml` or a UI string.
 *
 * @param {TextBlock["kind"]} kind
 * @param {string} value
 * @param {number} line
 * @param {object} [syntax]
 * @param {boolean} [syntax.richText] `{name}` is a placeholder, `<name>` a
 *   tag and `<br/>` a line break, as in a UI string.
 * @param {boolean} [syntax.codeSpans] Text between backticks is code, as in
 *   a frontmatter value.
 * @returns {TextBlock}
 */
export function plainBlock(
  kind,
  value,
  line,
  { richText = false, codeSpans = false } = {},
) {
  const block = new BlockBuilder(kind);
  const tokens = [
    ...(richText ? value.matchAll(RICH_TOKEN) : []),
    ...(codeSpans ? value.matchAll(CODE_SPAN) : []),
  ].sort((left, right) => left.index - right.index);
  let offset = 0;
  for (const token of tokens) {
    if (token.index < offset) {
      continue;
    }
    block.add(value.slice(offset, token.index), TEXT, line);
    offset = token.index + token[0].length;
    if (token[0].startsWith("`")) {
      block.add(token[0].slice(1, -1), CODE, line);
    } else if (token[1] !== undefined) {
      block.add(OBJECT, OPAQUE, line);
    } else if (token[3] === "br") {
      block.add("\n", TEXT, line);
    }
    // Any other tag wraps a part of the sentence and adds no character.
  }
  block.add(value.slice(offset), TEXT, line);
  return block.build();
}

/**
 * The syntax tree of a Markdown body as the site parses it: MDX with GFM.
 *
 * @param {string} body
 */
async function parse(body) {
  let tree;
  const capture = () => (root) => {
    tree = structuredClone(root);
    // Nothing reads the compiled page, so there is nothing to compile.
    root.children = [];
  };
  await serialize(
    // A comment is removed as the site does, and keeps its line breaks so
    // that every line keeps its number.
    body.replace(HTML_COMMENT, (comment) => comment.replace(/[^\n]/g, "")),
    { blockJS: false, mdxOptions: { remarkPlugins: [remarkGfm, capture] } },
  );
  return tree;
}

/**
 * The blocks of a Markdown body without frontmatter, in document order.
 * Code blocks, link targets, image paths, reference definitions, MDX tags
 * with their attributes and MDX expressions, which the id marker of a
 * heading is one of, are left out. Inline code and the keyword of an
 * admonition are part of their block as code.
 *
 * @param {string} body
 * @param {number} [firstLine] Line of the first line of the body in its file.
 * @returns {Promise<TextBlock[]>}
 */
export async function markdownBlocks(body, firstLine = 1) {
  /** @type {TextBlock[]} */
  const blocks = [];
  const lineOf = (node) => node.position.start.line + firstLine - 1;

  /**
   * @param {object} node Phrasing content.
   * @param {BlockBuilder} block
   */
  const inline = (node, block) => {
    switch (node.type) {
      case "text":
        block.add(node.value, TEXT, lineOf(node));
        break;
      case "inlineCode":
        block.add(node.value.replace(HIGHLIGHT_PREFIX, ""), CODE, lineOf(node));
        break;
      case "break":
        block.add("\n", TEXT, lineOf(node));
        break;
      case "image":
      case "imageReference":
        if (node.alt) {
          blocks.push(plainBlock("alt", node.alt, lineOf(node)));
        }
        block.add(OBJECT, OPAQUE, lineOf(node));
        break;
      case "link":
        if (
          node.children.length === 1 &&
          node.children[0].type === "text" &&
          /^[a-z][a-z0-9+.-]*:|^www\./i.test(node.children[0].value)
        ) {
          // The text of a link that is written as its address is the address.
          block.add(node.children[0].value, CODE, lineOf(node));
          break;
        }
      // falls through
      case "linkReference":
      case "emphasis":
      case "strong":
      case "delete":
        node.children.forEach((child) => inline(child, block));
        break;
      case "mdxJsxTextElement":
        if (node.name === "br") {
          block.add("\n", TEXT, lineOf(node));
        } else if (node.children.length === 0) {
          block.add(OBJECT, OPAQUE, lineOf(node));
        } else {
          node.children.forEach((child) => inline(child, block));
        }
        break;
      default:
        block.add(OBJECT, OPAQUE, lineOf(node));
    }
  };

  /**
   * @param {object} node Flow content.
   * @param {boolean} quoted Whether the node is the first child of a quote.
   */
  const flow = (node, quoted) => {
    if (["paragraph", "heading", "tableCell"].includes(node.type)) {
      const block = new BlockBuilder(
        node.type === "tableCell" ? "cell" : node.type,
      );
      node.children.forEach((child) => inline(child, block));
      const keyword = quoted ? ADMONITION.exec(block.text) : null;
      if (keyword !== null) {
        block.admonition = keyword[1];
        block.kinds =
          CODE.repeat(keyword[0].length) + block.kinds.slice(keyword[0].length);
      }
      blocks.push(block.build());
    } else if (node.type !== "code" && node.children) {
      node.children.forEach((child, index) =>
        flow(child, node.type === "blockquote" && index === 0),
      );
    }
  };

  flow(await parse(body), false);
  return blocks;
}

/**
 * @typedef {object} FrontmatterValue A translated value of a frontmatter.
 * @property {string} key
 * @property {string} value
 * @property {string} raw The value as it is written, with its quotes.
 * @property {number} line
 */

/**
 * A Markdown file as blocks: the values of its frontmatter that a
 * translation carries and its body.
 *
 * @param {string} text The file.
 * @param {readonly string[]} keys The frontmatter keys to read.
 * @returns {Promise<{ blocks: TextBlock[], frontmatter: FrontmatterValue[] }>}
 */
export async function markdownFile(text, keys) {
  const { head, body } = splitFrontmatter(text);
  const { data } = matter(text);
  const headLines = head.split(/\r?\n/);
  const frontmatter = keys
    .filter((key) => typeof data[key] === "string")
    .map((key) => {
      const index = headLines.findIndex((line) => line.startsWith(`${key}:`));
      return {
        key,
        value: data[key],
        raw: headLines[index].slice(key.length + 1).trim(),
        line: index + 1,
      };
    });
  return {
    frontmatter,
    blocks: [
      ...frontmatter.map(({ key, value, line }) =>
        plainBlock(
          key === "description" ? "description" : "title",
          value,
          line,
          {
            codeSpans: true,
          },
        ),
      ),
      ...(await markdownBlocks(body, headLines.length)),
    ],
  };
}

/**
 * The titles of a `structure.yaml` as blocks. The file is read line by line,
 * because a title is all a translation changes and every title is one line.
 *
 * @param {string} text
 * @returns {TextBlock[]}
 */
export function structureBlocks(text) {
  return text.split(/\r?\n/).flatMap((line, index) => {
    const value = /^\s*(?:-\s+)?title:\s*(.*?)\s*$/.exec(line)?.[1];
    if (value === undefined || value === "") {
      return [];
    }
    const quoted = /^(["'])(.*)\1$/.exec(value);
    return [plainBlock("title", quoted ? quoted[2] : value, index + 1)];
  });
}

/**
 * The strings of a string set as blocks, in the order of the file. A string
 * that is marked `// untranslated` is still English and is left out when
 * `translated` is set.
 *
 * @param {string} text The file.
 * @param {string} file Its path, for the parser.
 * @param {{ translated?: boolean }} [options]
 * @returns {TextBlock[]}
 */
export function stringSetBlocks(text, file, { translated = false } = {}) {
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest);
  const lines = text.split(/\r?\n/);
  /** @type {TextBlock[]} */
  const blocks = [];
  const visit = (node) => {
    if (
      ts.isPropertyAssignment(node) &&
      (ts.isStringLiteral(node.initializer) ||
        ts.isNoSubstitutionTemplateLiteral(node.initializer))
    ) {
      const { line } = source.getLineAndCharacterOfPosition(
        node.initializer.getStart(source),
      );
      const end = source.getLineAndCharacterOfPosition(node.initializer.end);
      if (!translated || !/\/\/ untranslated\s*$/.test(lines[end.line])) {
        blocks.push(
          plainBlock("string", node.initializer.text, line + 1, {
            richText: true,
          }),
        );
      }
      return;
    }
    ts.forEachChild(node, visit);
  };
  visit(source);
  return blocks;
}

/**
 * The text of blocks that a translator writes, one block per paragraph.
 * Code and placeholders are left out, and each leaves a comma behind, so
 * that the words around it do not read as one phrase.
 *
 * @param {TextBlock[]} blocks
 */
export function translatableText(blocks) {
  return blocks
    .map(({ text, kinds }) => {
      let written = "";
      for (let index = 0; index < text.length; index++) {
        if (kinds[index] === TEXT) {
          written += text[index];
        } else if (kinds[index - 1] === TEXT) {
          written += ",";
        }
      }
      return written;
    })
    .join("\n\n");
}
