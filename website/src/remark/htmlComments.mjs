/**
 * An HTML comment. MDX rejects them, so they are removed from a document
 * before it is compiled. They stay on disk for the tools that read them,
 * such as cspell (`<!-- spell-checker:ignore ... -->`).
 */
export const HTML_COMMENT = /<!--[\s\S]*?-->/g;
