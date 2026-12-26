"use client";

import type { ReactNode } from "react";

import { type Syntax, useSyntax } from "./syntax";
import { SyntaxSwitch } from "./SyntaxSwitch";

interface SyntaxTabsProps {
  readonly children: ReactNode;
}

/** Holds the `Linq` and `Fluent` version of an example in Markdown content. */
export function SyntaxTabs({ children }: SyntaxTabsProps) {
  return (
    <div className="relative my-6">
      {/* In the bar of the code block, left of its copy button. */}
      <div className="absolute top-0 right-14 z-10 flex">
        <SyntaxSwitch />
      </div>
      {children}
    </div>
  );
}

interface SyntaxPanelProps {
  readonly syntax: Syntax;
  readonly children: ReactNode;
}

/** Content for one syntax. Stays in the HTML when hidden, for text exports. */
export function SyntaxPanel({ syntax, children }: SyntaxPanelProps) {
  return (
    <div hidden={useSyntax() !== syntax} className="[&>figure]:my-0">
      {children}
    </div>
  );
}
