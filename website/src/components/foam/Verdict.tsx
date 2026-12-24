import type { ReactNode } from "react";

interface VerdictProps {
  readonly title: ReactNode;
  readonly color: string;
  readonly children: ReactNode;
}

/** What the code pane above it means. */
export function Verdict({ title, color, children }: VerdictProps) {
  return (
    <div className="mt-auto px-4 pt-3 pb-6 sm:px-6">
      <p className="font-heading text-h6" style={{ color }}>
        {title}
      </p>
      <p className="text-cc-ink text-body mt-1.5 max-w-md text-pretty">
        {children}
      </p>
    </div>
  );
}
