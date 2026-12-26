import type { ReactNode } from "react";

import { CORAL, CYAN, GREEN, VIOLET } from "@/src/components/mocha/palette";

const KEYWORDS =
  /^(?:public|private|sealed|partial|record|struct|class|var|await|new|async|static|int|decimal|bool|string|return|readonly|is|null|throw|if|with|switch|from|let|in|where|select)$/;

/**
 * Minimal deterministic C# highlighter for curated snippets on product pages: comments,
 * strings, dotted method calls, keywords, and capitalized type names. It is
 * not a parser; the snippets are written to read correctly under these rules.
 */
export function highlightCSharp(code: string): ReactNode[] {
  const out: ReactNode[] = [];
  let key = 0;
  const push = (text: string, color?: string, dim?: boolean) => {
    if (!text) {
      return;
    }
    out.push(
      dim ? (
        <span key={key++} className="text-cc-ink-dim">
          {text}
        </span>
      ) : (
        <span
          key={key++}
          className={color ? "" : "text-cc-ink"}
          style={color ? { color } : undefined}
        >
          {text}
        </span>
      ),
    );
  };
  const plain = (text: string) => {
    // Identifiers read as ink, punctuation/whitespace as dim.
    const parts = text.split(/([A-Za-z0-9_]+)/);
    for (const part of parts) {
      if (!part) {
        continue;
      }
      if (/^[A-Za-z0-9_]+$/.test(part) && !/^\s+$/.test(part)) {
        push(part);
      } else {
        push(part, undefined, true);
      }
    }
  };
  const token =
    /(\/\/[^\n]*)|("(?:[^"\\]|\\.)*")|(\.)([A-Z][A-Za-z0-9_]*)(?=\s*[(<])|(\.)([A-Z][A-Za-z0-9_]*)|\b([a-z]+)\b|([A-Z][A-Za-z0-9_]*)/g;
  let last = 0;
  for (const m of code.matchAll(token)) {
    plain(code.slice(last, m.index));
    last = m.index + m[0].length;
    if (m[1]) {
      push(m[1], undefined, true); // comment
    } else if (m[2]) {
      push(m[2], GREEN); // string
    } else if (m[4]) {
      push(m[3], undefined, true); // dot
      push(m[4], CORAL); // method call
    } else if (m[6]) {
      push(m[5], undefined, true); // dot
      push(m[6]); // property access
    } else if (m[7]) {
      if (KEYWORDS.test(m[7])) {
        push(m[7], VIOLET);
      } else {
        push(m[7]);
      }
    } else if (m[8]) {
      push(m[8], CYAN); // type name
    }
  }
  plain(code.slice(last));
  return out;
}
