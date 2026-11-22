// Headings and links of a Markdown body as the site's pipeline sees them,
// for the scripts that write and check translations.
import { serialize } from "next-mdx-remote/serialize";
import remarkGfm from "remark-gfm";
import demoteHeadings from "../../src/remark/demoteHeadings.mjs";
import extractToc from "../../src/remark/extractToc.mjs";
import { HTML_COMMENT } from "../../src/remark/htmlComments.mjs";
import inlineCodeLanguage from "../../src/remark/inlineCodeLanguage.mjs";
import rewriteMdLinks from "../../src/remark/rewriteMdLinks.mjs";

/**
 * A body without its HTML comments, which is the text the site compiles, and
 * the function that maps an offset in that text to the offset in the body.
 *
 * @param {string} body
 * @returns {{ text: string, toSource: (offset: number) => number }}
 */
function withoutComments(body) {
  const removed = [];
  let text = "";
  let end = 0;
  for (const comment of body.matchAll(HTML_COMMENT)) {
    text += body.slice(end, comment.index);
    end = comment.index + comment[0].length;
    removed.push({ offset: text.length, shift: end - text.length });
  }
  text += body.slice(end);
  return {
    text,
    toSource: (offset) =>
      offset +
      (removed.findLast((comment) => comment.offset < offset)?.shift ?? 0),
  };
}

/**
 * Compiles a body with the given plugins. A failure is thrown with the
 * reason alone, without the frame next-mdx-remote puts around it.
 *
 * @param {string} body
 * @param {unknown[]} remarkPlugins
 */
async function compile(body, remarkPlugins) {
  try {
    await serialize(withoutComments(body).text, {
      blockJS: false,
      mdxOptions: { remarkPlugins },
    });
  } catch (error) {
    const reason = String(error?.message ?? error)
      .replace(/^\[next-mdx-remote\] error compiling MDX:\n/, "")
      .replace(/\n+More information: \S+\s*$/, "");
    throw new Error(reason, { cause: error });
  }
}

const FRONTMATTER = /^---\r?\n([\s\S]*?)\r?\n---\r?\n/;

/**
 * The frontmatter block of a Markdown file with its delimiters, and the body
 * after it.
 *
 * @param {string} text
 * @returns {{ head: string, body: string }}
 */
export function splitFrontmatter(text) {
  const head = FRONTMATTER.exec(text)?.[0] ?? "";
  return { head, body: text.slice(head.length) };
}

/**
 * The headings of a Markdown body without frontmatter, in document order,
 * with the ids the site gives them.
 *
 * @param {string} body
 * @param {{ translation?: boolean, reserved?: readonly string[] }} [options]
 *   `translation` requires an id marker on every heading, as the build does
 *   for a translation. `reserved` lists ids that no heading without a marker
 *   may take.
 * @returns {Promise<{ id: string, aliases: string[], text: string, end: number, explicit: boolean }[]>}
 *   `end` is the offset in `body` where the content of the heading ends,
 *   `explicit` whether the heading carries its id in a marker.
 */
export async function listHeadings(
  body,
  { translation = false, reserved = [] } = {},
) {
  let headings = [];
  const mark = () => (_tree, file) => {
    file.data.translation = translation;
    file.data.reservedHeadingIds = reserved;
  };
  const capture = () => (_tree, file) => {
    headings = file.data.headings;
  };
  await compile(body, [
    mark,
    remarkGfm,
    inlineCodeLanguage,
    demoteHeadings,
    extractToc,
    capture,
  ]);
  // The plugins see the text without comments. `end` is an offset in `body`.
  const { toSource } = withoutComments(body);
  return headings.map((heading) => ({
    ...heading,
    end: toSource(heading.end),
  }));
}

/**
 * The body with the id of every heading written at its end as
 * `{/* #id *\/}`, which is how a translation keeps the English anchors. A
 * heading that carries a marker already keeps it. Rejects when a heading has
 * no id to write, or when the result does not carry every id in a marker
 * the site reads.
 *
 * @param {string} body
 * @param {readonly string[]} [reserved] Ids that no heading without a marker
 *   may take: those of sections the document had before.
 */
export async function withHeadingIds(body, reserved = []) {
  const headings = await listHeadings(body, { reserved });
  const unnamed = headings.find((heading) => heading.id === "");
  if (unnamed) {
    throw new Error(
      `${unnamed.text ? `The heading "${unnamed.text}"` : "A heading without text"} has no letter or digit to derive an id from. Write its id by hand at the end of the heading, e.g. {/* #increment */}`,
    );
  }
  const pinned = headings
    .filter((heading) => !heading.explicit)
    .toSorted((left, right) => right.end - left.end)
    .reduce(
      (text, { id, end }) =>
        `${text.slice(0, end)} {/* #${id} */}${text.slice(end)}`,
      body,
    );

  const anchors = (list) =>
    list.map(({ id, aliases, text }) => [id, ...aliases, text].join("\n"));
  const written = await listHeadings(pinned);
  if (
    written.some((heading) => !heading.explicit) ||
    anchors(written).join("\n\n") !== anchors(headings).join("\n\n")
  ) {
    const broken =
      written.find((heading) => !heading.explicit) ??
      headings.find((heading, index) => written[index]?.id !== heading.id);
    throw new Error(
      `The id of the heading "${broken?.text}" cannot be written as a marker the site reads. Write its id by hand at the end of the heading, e.g. {/* #setup */}`,
    );
  }
  return pinned;
}

/**
 * A Markdown file with the id of every heading written as a marker, see
 * {@link withHeadingIds}. Two revisions of a file whose results are equal
 * render the same page with the same anchors.
 *
 * @param {string} text The file with its frontmatter.
 * @param {readonly string[]} [reserved]
 */
export async function withPinnedHeadings(text, reserved = []) {
  const { head, body } = splitFrontmatter(text);
  return head + (await withHeadingIds(body, reserved));
}

/**
 * The anchors of headings: their ids and aliases. A heading that has no id
 * yet has no anchor.
 *
 * @param {{ id: string, aliases: string[] }[]} headings
 * @returns {string[]}
 */
export function headingAnchors(headings) {
  return headings
    .flatMap(({ id, aliases }) => [id, ...aliases])
    .filter((anchor) => anchor !== "");
}

/**
 * Every anchor of a Markdown body: the ids of its headings and their aliases.
 *
 * @param {string} body
 * @param {{ translation?: boolean }} [options]
 * @returns {Promise<string[]>}
 */
export async function listAnchors(body, options) {
  return headingAnchors(await listHeadings(body, options));
}

/**
 * The links, images and reference definitions of a Markdown body, each with
 * the target the build resolves it to, by the plugin the build uses. Rejects
 * with the message of the first target the build would reject.
 *
 * @param {string} body
 * @param {object} options
 * @param {string} options.sourcePath Absolute path of the English file the
 *   body belongs to. A translation resolves against the path of its source.
 * @param {string} options.projectRoot
 * @param {boolean} [options.translation]
 * @returns {Promise<{ url: string, target: string, image: boolean, destination?: string }[]>}
 *   `url` is the target as it is written, `image` whether it is an inline
 *   image. A reference definition is not, whatever uses it. `destination` is
 *   the root-relative path of the page an absolute URL into the site leads
 *   to, after the redirects of nginx.
 */
export async function resolveLinks(
  body,
  { sourcePath, projectRoot, translation = false },
) {
  const found = [];
  const visit = (node, fn) => {
    if (["link", "image", "definition"].includes(node.type)) {
      fn(node);
    }
    node.children?.forEach((child) => visit(child, fn));
  };
  const place = () => (tree, file) => {
    file.path = sourcePath;
    file.cwd = projectRoot;
    file.data.translation = translation;
    visit(tree, (node) => found.push({ node, url: node.url }));
  };
  await compile(body, [place, remarkGfm, rewriteMdLinks]);
  return found.map(({ node, url }) => ({
    url,
    target: node.url,
    image: node.type === "image",
    ...(node.data?.destination ? { destination: node.data.destination } : {}),
  }));
}

/**
 * @typedef {object} Block A block of a Markdown body.
 * @property {string} label What the block is, in words: `a level 2 heading`,
 *   `a list of 3 items`, `a table of 4 rows and 2 columns`.
 * @property {number} depth How deep the block is nested in lists, quotes and
 *   components.
 * @property {number} line Line of the body the block starts at, from 1.
 */

/**
 * @typedef {object} Structure What a translation keeps of its source.
 * @property {Block[]} blocks The blocks in document order.
 * @property {{ text: string, line: number }[]} code The fenced code blocks
 *   with their info string, as they are written.
 * @property {string[]} targets The targets of links, images and reference
 *   definitions, as they are written.
 * @property {string[]} components The MDX components with their attributes.
 */

const ADMONITION = /^\[!([A-Za-z]+)\]/;

/**
 * The structure of a Markdown body without frontmatter: its blocks, its code
 * blocks, its link targets and its MDX components. A translation that is in
 * line with its source has the same.
 *
 * @param {string} body
 * @returns {Promise<Structure>}
 */
export async function listStructure(body) {
  /** @type {Structure} */
  const structure = { blocks: [], code: [], targets: [], components: [] };
  const { text, toSource } = withoutComments(body);
  const lineOf = (node) =>
    body.slice(0, toSource(node.position.start.offset)).split("\n").length;
  const attribute = (entry) =>
    entry.type === "mdxJsxExpressionAttribute"
      ? `{${entry.value}}`
      : entry.value === null || entry.value === undefined
        ? entry.name
        : `${entry.name}=${typeof entry.value === "string" ? JSON.stringify(entry.value) : `{${entry.value.value}}`}`;
  const visit = (node, depth) => {
    const block = (label) =>
      structure.blocks.push({ label, depth, line: lineOf(node) });
    let inner = depth;
    switch (node.type) {
      case "heading":
        block(`a level ${node.depth} heading`);
        break;
      case "paragraph":
        block("a paragraph");
        break;
      case "thematicBreak":
        block("a divider");
        break;
      case "code":
        block("a code block");
        structure.code.push({
          text: text.slice(
            node.position.start.offset,
            node.position.end.offset,
          ),
          line: lineOf(node),
        });
        break;
      case "list":
        block(
          `${node.ordered ? "a numbered" : "a"} list of ${node.children.length} item(s)`,
        );
        inner = depth + 1;
        break;
      case "table":
        block(
          `a table of ${node.children.length} row(s) and ${node.children[0]?.children.length ?? 0} column(s)`,
        );
        break;
      case "blockquote": {
        const first = node.children[0]?.children?.[0];
        const keyword =
          first?.type === "text"
            ? ADMONITION.exec(first.value)?.[1]
            : undefined;
        block(keyword ? `an admonition [!${keyword}]` : "a quote");
        inner = depth + 1;
        break;
      }
      case "mdxjsEsm":
        block("an import or export");
        break;
      case "mdxJsxFlowElement":
      case "mdxJsxTextElement": {
        const tag = `<${[node.name ?? "", ...node.attributes.map(attribute)].join(" ")}>`;
        structure.components.push(tag);
        if (node.type === "mdxJsxFlowElement") {
          block(`the component <${node.name ?? ""}>`);
          inner = depth + 1;
        }
        break;
      }
      case "link":
      case "image":
      case "definition":
        structure.targets.push(node.url);
        break;
    }
    node.children?.forEach((child) => visit(child, inner));
  };
  const capture = () => (tree) => visit(tree, 0);
  await compile(body, [remarkGfm, capture]);
  return structure;
}
