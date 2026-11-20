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
 * The placeholders and tags of a string as they are written, sorted and with
 * repeats (`{year}`, `<link>`, `</link>`, `<br/>`). A translation carries the
 * same ones as its source. The string is not parsed, so literal syntax of a
 * string that is rendered as it is (`List<T>`) counts like any other token.
 */
export function richTextTokens(text: string): string[] {
  return [...text.matchAll(TOKEN)].map((match) => match[0]).sort();
}

/**
 * What keeps a translated string from being rendered where its source is:
 * other tokens than the source, or tags that are not balanced where the
 * source is well-formed rich text. `null` when nothing does. A source that
 * is not well-formed (`List<T>`) is a plain string, and only its tokens are
 * compared.
 */
export function richTextProblem(
  source: string,
  translation: string,
): string | null {
  const expected = richTextTokens(source);
  if (expected.join(" ") !== richTextTokens(translation).join(" ")) {
    return `placeholders and tags differ from the source (${expected.join(" ") || "none"})`;
  }
  try {
    parseRichText(source);
  } catch {
    return null;
  }
  try {
    parseRichText(translation);
  } catch (error) {
    return error instanceof Error ? error.message : String(error);
  }
  return null;
}
