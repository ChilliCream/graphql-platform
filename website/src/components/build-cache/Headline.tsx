import type { ReactNode } from "react";

interface HeadlineProps {
  readonly children: ReactNode;
}

/** The one sentence a figure is there to say. */
export function Headline({ children }: HeadlineProps) {
  return (
    <p className="font-heading text-h5 text-cc-heading mb-6 text-balance">
      {children}
    </p>
  );
}
