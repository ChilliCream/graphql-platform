import { highlightCSharp } from "@/src/components/highlightCSharp";

interface CSharpSnippetProps {
  readonly code: string;
  readonly title?: string;
  /** Shrinks the text on phones, so lines of up to 51 characters fit. */
  readonly fit?: boolean;
}

/** A C# snippet in a scrollable card, for product pages. */
export function CSharpSnippet({
  code,
  title,
  fit = false,
}: CSharpSnippetProps) {
  return (
    <div>
      {title && (
        <div className="text-cc-ink-dim mb-2 font-mono text-[0.65rem] tracking-[0.18em] uppercase">
          {title}
        </div>
      )}
      <div
        role="region"
        aria-label={title ? `${title} C# example` : "C# code example"}
        tabIndex={0}
        className={`border-cc-card-border/60 focus-visible:ring-cc-accent/40 overflow-x-auto rounded-lg border bg-black/30 font-mono leading-[1.7] focus-visible:ring-2 focus-visible:outline-none ${
          fit
            ? "p-3 text-[clamp(10px,2.7vw,12.5px)] sm:p-4"
            : "p-4 text-[12.5px]"
        }`}
      >
        <pre className="whitespace-pre">
          <code>{highlightCSharp(code)}</code>
        </pre>
      </div>
    </div>
  );
}
