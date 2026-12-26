"use client";

import { setSyntax, type Syntax, useSyntax } from "./syntax";
import { TextTabs } from "./TextTabs";

const OPTIONS: readonly { readonly value: Syntax; readonly label: string }[] = [
  { value: "linq", label: "LINQ" },
  { value: "fluent", label: "Fluent" },
];

/** Chooses between LINQ and fluent syntax for all Foam examples at once. */
export function SyntaxSwitch() {
  return (
    <TextTabs
      label="Syntax"
      options={OPTIONS}
      value={useSyntax()}
      onChange={setSyntax}
    />
  );
}
