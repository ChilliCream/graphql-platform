// Syntax of UI strings: `{name}` is a placeholder, `<name>…</name>` wraps a
// part of the sentence and `<name/>` stands alone. No imports, so the node
// scripts can load this module as it is.

export type RichNode =
  | { readonly type: "text"; readonly value: string }
  | { readonly type: "placeholder"; readonly name: string }
  | {
      readonly type: "tag";
      readonly name: string;
      readonly children: readonly RichNode[];
    };

const TOKEN = /\{(\w+)\}|<(\/?)(\w+)(\/?)>/g;

/**
 * Replaces each `{name}` placeholder of a string with its value. Throws when
 * a placeholder has no value.
 */
export function format(
  template: string,
  values: Readonly<Record<string, string | number>>,
): string {
  return template.replace(/\{(\w+)\}/g, (_match, name: string) => {
    if (!Object.hasOwn(values, name)) {
      throw new Error(`No value for {${name}} in "${template}".`);
    }
    return String(values[name]);
  });
}

/**
 * Parses a string into text, placeholders and tags. Throws when a tag is not
 * closed or closes a tag that is not open.
 */
export function parseRichText(text: string): RichNode[] {
  const root: RichNode[] = [];
  const open: { name: string; children: RichNode[] }[] = [];
  const target = () => open.at(-1)?.children ?? root;
  let offset = 0;

  for (const match of text.matchAll(TOKEN)) {
    if (match.index > offset) {
      target().push({ type: "text", value: text.slice(offset, match.index) });
    }
    offset = match.index + match[0].length;

    const [, placeholder, closing, name, selfClosing] = match;
    if (placeholder !== undefined) {
      target().push({ type: "placeholder", name: placeholder });
    } else if (selfClosing) {
      target().push({ type: "tag", name, children: [] });
    } else if (!closing) {
      open.push({ name, children: [] });
    } else {
      const element = open.pop();
      if (element?.name !== name) {
        throw new Error(`Unexpected </${name}> in "${text}".`);
      }
      target().push({ type: "tag", ...element });
    }
  }

  if (open.length > 0) {
    throw new Error(`Unclosed <${open.at(-1)?.name}> in "${text}".`);
  }
  if (offset < text.length) {
    root.push({ type: "text", value: text.slice(offset) });
  }
  return root;
}

/**
 * The placeholder and tag names of a string, sorted. A translation carries
 * the same names as its source.
 */
export function richTextNames(text: string): string[] {
  const names = new Set<string>();
  const visit = (nodes: readonly RichNode[]) => {
    for (const node of nodes) {
      if (node.type === "placeholder") {
        names.add(`{${node.name}}`);
      } else if (node.type === "tag") {
        names.add(`<${node.name}>`);
        visit(node.children);
      }
    }
  };
  visit(parseRichText(text));
  return [...names].sort();
}
